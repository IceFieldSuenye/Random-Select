using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace RandomDrawer
{
    /// <summary>
    /// 可展开搜索框：直接显示输入框，输入停止后触发 SearchChanged。
    /// 3.81：宽度 / 对齐方式 / 占位文案 / 防抖时间参数化，主界面卡池列表用它做常驻搜索行
    /// （历史记录页继续用默认值：220 宽、右对齐、500ms）。
    /// </summary>
    public partial class SearchBox : UserControl
    {
        private readonly DispatcherTimer _debounce;
        private const double CollapsedWidth = 0;
        private const double DefaultPanelWidth = 220;
        private bool _isCollapsing;

        public event Action<string> SearchChanged;

        public string SearchText => TxtSearch?.Text ?? "";

        /// <summary>展开面板宽度（主界面不设，用 Stretch 撑满左栏）。</summary>
        public double PanelWidth { get; set; } = DefaultPanelWidth;

        /// <summary>面板对齐方式；Stretch 时宽度跟随父容器（主界面用这个）。</summary>
        public HorizontalAlignment PanelAlignment { get; set; } = HorizontalAlignment.Right;

        /// <summary>占位文案的资源键。</summary>
        public string PlaceholderKey { get; set; } = "Main.Search.Placeholder";

        /// <summary>输入防抖毫秒数（主界面 300，历史记录页保持 500）。</summary>
        public int DebounceMilliseconds { get; set; } = 500;

        /// <summary>3.81：主页开启「主界面背景模糊」时，搜索框改用亚克力（半透明填充 + 轮廓），与列表卡片一致。</summary>
        private bool _acrylic;
        public bool AcrylicBackground => _acrylic;

        public bool IsInputFocused => TxtSearch != null && TxtSearch.IsKeyboardFocusWithin;

        /// <summary>主页背景模糊开关切换时调用。</summary>
        public void SetAcrylic(bool on)
        {
            _acrylic = on;
            ApplyAcrylic();
        }

        private void ApplyAcrylic()
        {
            try
            {
                if (ExpandedPanel == null) return;
                if (_acrylic)
                {
                    ExpandedPanel.SetResourceReference(Border.BackgroundProperty, "Ui.AcrylicFill");
                    ExpandedPanel.SetResourceReference(Border.BorderBrushProperty, "Ui.AcrylicBorder");
                }
                else
                {
                    ExpandedPanel.SetResourceReference(Border.BackgroundProperty, "Bg_FFFFFF");
                    ExpandedPanel.SetResourceReference(Border.BorderBrushProperty, "Bd_D0D0D0");
                }
            }
            catch { }
        }

        public SearchBox()
        {
            _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _debounce.Tick += (s, e) =>
            {
                _debounce.Stop();
                SearchChanged?.Invoke(SearchText.Trim());
            };

            InitializeComponent();

            BtnCollapsed.Visibility = Visibility.Collapsed;
            ExpandedPanel.Visibility = Visibility.Visible;

            // XAML 里的属性是在构造函数之后才赋值的，所以这里先按默认值摆一次，
            // Loaded 时再按真实属性值应用一遍（否则 PanelAlignment="Stretch" 不生效）。
            ApplyPanelOptions();
            Loaded += (s, e) => ApplyPanelOptions();
        }

        /// <summary>把参数化属性应用到控件树（XAML 里的值只是默认值）。</summary>
        private void ApplyPanelOptions()
        {
            try
            {
                if (PanelAlignment == HorizontalAlignment.Stretch)
                {
                    Root.HorizontalAlignment = HorizontalAlignment.Stretch;
                    ExpandedPanel.HorizontalAlignment = HorizontalAlignment.Stretch;
                    ExpandedPanel.Width = double.NaN;
                }
                else
                {
                    Root.HorizontalAlignment = PanelAlignment;
                    ExpandedPanel.HorizontalAlignment = PanelAlignment;
                    ExpandedPanel.Width = PanelWidth > 0 ? PanelWidth : DefaultPanelWidth;
                }

                if (!string.IsNullOrEmpty(PlaceholderKey) && TxtPlaceholder != null)
                    TxtPlaceholder.SetResourceReference(TextBlock.TextProperty, PlaceholderKey);

                int ms = DebounceMilliseconds;
                if (ms < 50) ms = 50;
                _debounce.Interval = TimeSpan.FromMilliseconds(ms);

                ApplyAcrylic();
            }
            catch { }
        }

        /// <summary>聚焦输入框并全选已有文字（Ctrl+F）。</summary>
        public void FocusInput(bool selectAll = true)
        {
            try
            {
                Keyboard.Focus(TxtSearch);
                TxtSearch.Focus();
                if (selectAll) TxtSearch.SelectAll();
                else TxtSearch.CaretIndex = TxtSearch.Text.Length;
            }
            catch { }
        }

        /// <summary>清空搜索词并立即通知（不等防抖）。</summary>
        public void ClearSearch()
        {
            try
            {
                _debounce.Stop();
                TxtSearch.Text = "";
                SearchChanged?.Invoke("");
            }
            catch { }
        }

        private void Expand_Click(object sender, RoutedEventArgs e)
        {
            _isCollapsing = false;
            ExpandedPanel.BeginAnimation(FrameworkElement.WidthProperty, null);
            BtnCollapsed.Visibility = Visibility.Collapsed;
            ExpandedPanel.Visibility = Visibility.Visible;

            double target = PanelAlignment == HorizontalAlignment.Stretch
                ? Math.Max(120, ActualWidth)
                : (PanelWidth > 0 ? PanelWidth : DefaultPanelWidth);

            ExpandedPanel.Width = CollapsedWidth;
            var anim = new DoubleAnimation(CollapsedWidth, target, TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.HoldEnd
            };
            ExpandedPanel.BeginAnimation(FrameworkElement.WidthProperty, anim);

            Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    TxtSearch.Focus();
                    TxtSearch.CaretIndex = TxtSearch.Text.Length;
                }
                catch { }
            }), DispatcherPriority.Input);
        }

        private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (TxtPlaceholder != null)
                TxtPlaceholder.Visibility = (string.IsNullOrEmpty(TxtSearch.Text) && !IsKeyboardFocusWithin)
                    ? Visibility.Visible : Visibility.Collapsed;
            if (BtnClear != null)
                BtnClear.Visibility = string.IsNullOrEmpty(TxtSearch.Text)
                    ? Visibility.Collapsed : Visibility.Visible;

            _debounce.Stop();
            _debounce.Start();
        }

        private void TxtSearch_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (TxtPlaceholder != null && !IsKeyboardFocusWithin && string.IsNullOrEmpty(TxtSearch.Text))
                TxtPlaceholder.Visibility = Visibility.Visible;

            // 3.81：失焦恢复常规边框（白底或亚克力）
            ApplyFocusBorder(false);
        }

        private void TxtSearch_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (TxtPlaceholder != null) TxtPlaceholder.Visibility = Visibility.Collapsed;

            // 3.81：聚焦时边框变主题蓝
            ApplyFocusBorder(true);
        }

        /// <summary>3.81：输入框聚焦时边框改为主题蓝，失焦时恢复。</summary>
        private void ApplyFocusBorder(bool focused)
        {
            try
            {
                if (ExpandedPanel == null) return;
                if (focused) ExpandedPanel.SetResourceReference(Border.BorderBrushProperty, "Fl_0078D7");
                else ApplyAcrylic();
            }
            catch { }
        }

        private void TxtSearch_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            _debounce.Stop();
            SearchChanged?.Invoke(SearchText.Trim());
        }

        private void CollapseSearch(bool animate)
        {
            if (_isCollapsing || BtnCollapsed.Visibility == Visibility.Visible) return;

            _debounce.Stop();
            _isCollapsing = true;

            if (!animate)
            {
                FinishCollapse();
                return;
            }

            double from = ExpandedPanel.ActualWidth > 0
                ? ExpandedPanel.ActualWidth
                : (PanelWidth > 0 ? PanelWidth : DefaultPanelWidth);

            var anim = new DoubleAnimation(from, 0, TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
                FillBehavior = FillBehavior.Stop
            };
            anim.Completed += (s, e) => FinishCollapse();
            ExpandedPanel.BeginAnimation(FrameworkElement.WidthProperty, anim);
        }

        private void FinishCollapse()
        {
            try
            {
                ExpandedPanel.BeginAnimation(FrameworkElement.WidthProperty, null);
                ExpandedPanel.Width = 0;
                ExpandedPanel.Visibility = Visibility.Collapsed;
                BtnCollapsed.Visibility = Visibility.Visible;
            }
            catch { }
            _isCollapsing = false;
        }

        private void Clear_Click(object sender, RoutedEventArgs e)
        {
            ClearSearch();
            try { TxtSearch.Focus(); } catch { }
        }

        /// <summary>外部设置搜索词（不会触发防抖，直接更新显示）。</summary>
        public void SetTextWithoutSearch(string text)
        {
            if (TxtSearch == null) return;
            _debounce.Stop();
            TxtSearch.Text = text ?? "";
        }
    }
}
