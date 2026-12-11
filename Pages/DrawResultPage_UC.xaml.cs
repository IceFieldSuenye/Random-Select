using RandomDrawer.Messaging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Input;
using System.Threading.Tasks;

namespace RandomDrawer
{
    public partial class DrawResultPage_UC : UserControl, IPageAnimation, IHandleEscape, IPageLeaveAware, IDrawButtonsHost
    {
        private List<DrawResultData> _items = new List<DrawResultData>();
        private string _poolDir = "";
        private int _lastDrawCount = 1;
        private DrawResultDisplayMode _displayMode = DrawResultDisplayMode.CardGrid;
        private HighlightConfig _highlight;
        private PersonalizationSettings _settings = new PersonalizationSettings();

        // ★ 3.77.0-snapshot-17：大量结果按页渲染（每页最多 10 000 条，底部居中翻页）
        private const int ResultPageSize = 10000;
        private int _pageIndex = 1;
        private int _pageCount = 1;
        private long _totalDrawn;
        private bool _isPaging;

        // ★ 3.81.2-Snapshot-1：离开页面时释放百万级明细与视觉树，避免随页面缓存长期驻留
        private bool _released;
        private int _releasedItemCount;
        private bool _historyDisabled;

        private readonly MediaPlayer _soundPlayer = new MediaPlayer();

        private Action<AppMessages.OpenDrawResultPage> _onOpen;

        private bool _drawButtonsVisible = true;

        private static readonly TimeSpan ShowYDuration = TimeSpan.FromMilliseconds(280);
        private static readonly TimeSpan ShowOpacityDuration = TimeSpan.FromMilliseconds(220);
        private static readonly TimeSpan HideDuration = TimeSpan.FromMilliseconds(200);
        private const double HiddenY = 40;

        public DrawResultPage_UC()
        {
            InitializeComponent();
            _onOpen = OnOpen;
            MessageBus.Subscribe(_onOpen);

            // 窗口尺寸变化时重新生成毛玻璃（按钮位置会变）
            Loaded += (s, e) =>
            {
                try
                {
                    ResultRoot.SizeChanged += ResultRoot_SizeChanged;
                    ResultRoot.PreviewMouseWheel += ResultRoot_PreviewMouseWheel;
                    ResizeRightActionButtons();
                }
                catch { }
            };

            if (PageScrollBar != null) PageScrollBar.ValueChanged += PageScrollBar_ValueChanged;

            // 网格模式靠这个事件同步右侧整高滚动条
            if (ResultScrollViewer != null) ResultScrollViewer.ScrollChanged += ListScroll_ScrollChanged;

            // 跟随主题切换刷新按钮样式
            ThemeManager.ThemeChanged += (s, e) =>
            {
                try { if (IsVisible) ApplyBackground(); } catch { }
            };
        }

        public void SetDrawButtonsVisible(bool visible)
        {
            if (_drawButtonsVisible == visible) return;
            _drawButtonsVisible = visible;

            if (ButtonBar == null) return;

            var t = ButtonBar.RenderTransform as TranslateTransform;
            if (t == null)
            {
                t = new TranslateTransform();
                ButtonBar.RenderTransform = t;
            }

            ButtonBar.BeginAnimation(UIElement.OpacityProperty, null);
            t.BeginAnimation(TranslateTransform.YProperty, null);

            if (App.IsAnimationDisabled)
            {
                t.Y = 0;
                ButtonBar.Opacity = 1;
                ButtonBar.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
                return;
            }

            var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };
            var easeIn = new CubicEase { EasingMode = EasingMode.EaseIn };

            if (visible)
            {
                ButtonBar.Visibility = Visibility.Visible;

                ButtonBar.Opacity = 0;
                t.Y = HiddenY;

                var yAnim = new DoubleAnimation(HiddenY, 0, ShowYDuration)
                { EasingFunction = easeOut, FillBehavior = FillBehavior.HoldEnd };
                var opAnim = new DoubleAnimation(0, 1, ShowOpacityDuration)
                { EasingFunction = easeOut, FillBehavior = FillBehavior.HoldEnd };

                t.BeginAnimation(TranslateTransform.YProperty, yAnim);
                ButtonBar.BeginAnimation(UIElement.OpacityProperty, opAnim);
            }
            else
            {
                double startY = t.Y;
                double startOpacity = ButtonBar.Opacity;
                if (startOpacity <= 0) startOpacity = 1;

                var yAnim = new DoubleAnimation(startY, HiddenY, HideDuration)
                { EasingFunction = easeIn, FillBehavior = FillBehavior.HoldEnd };
                var opAnim = new DoubleAnimation(startOpacity, 0, HideDuration)
                { EasingFunction = easeIn, FillBehavior = FillBehavior.HoldEnd };

                bool fired = false;
                Action finish = () =>
                {
                    if (fired) return;
                    fired = true;
                    try
                    {
                        ButtonBar.BeginAnimation(UIElement.OpacityProperty, null);
                        t.BeginAnimation(TranslateTransform.YProperty, null);
                        ButtonBar.Opacity = 1;
                        t.Y = 0;
                        ButtonBar.Visibility = Visibility.Collapsed;
                    }
                    catch { }
                };

                opAnim.Completed += (s, e) => finish();

                t.BeginAnimation(TranslateTransform.YProperty, yAnim);
                ButtonBar.BeginAnimation(UIElement.OpacityProperty, opAnim);
            }
        }

        public void SetDrawButtonsVisibleInstant(bool visible) => SetDrawButtonsVisible(visible);

        public void PlayEnterAnimation(Action onComplete)
        {
            this.BeginAnimation(UIElement.OpacityProperty, null);
            this.Opacity = 1;

            CardsScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            CardsScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            // 禁用动画时直接到位，避免结果页残留缩放/淡入动画
            if (App.IsAnimationDisabled)
            {
                CardsScale.ScaleX = 1;
                CardsScale.ScaleY = 1;
                onComplete?.Invoke();
                return;
            }

            CardsScale.ScaleX = 0.94;
            CardsScale.ScaleY = 0.94;

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

            var sx = new DoubleAnimation(0.94, 1, TimeSpan.FromMilliseconds(260))
            {
                EasingFunction = ease,
                FillBehavior = FillBehavior.HoldEnd
            };
            sx.Completed += (s, e) => onComplete?.Invoke();

            var sy = new DoubleAnimation(0.94, 1, TimeSpan.FromMilliseconds(260))
            {
                EasingFunction = ease,
                FillBehavior = FillBehavior.HoldEnd
            };
            CardsScale.BeginAnimation(ScaleTransform.ScaleXProperty, sx);
            CardsScale.BeginAnimation(ScaleTransform.ScaleYProperty, sy);
        }

        public void PlayExitAnimation(Action onComplete)
        {
            // 用户可能在大结果生成过程中就离开：让后台的逐行生成尽快停下
            _renderCancelled = true;
            try { DrawResultRenderer.StopAllAnimations(); } catch { }
            try { _soundPlayer.Stop(); } catch { }

            var fade = new DoubleAnimation(this.Opacity, 0, TimeSpan.FromMilliseconds(180))
            {
                FillBehavior = FillBehavior.HoldEnd
            };
            fade.Completed += (s, e) =>
            {
                try
                {
                    this.BeginAnimation(UIElement.OpacityProperty, null);
                    this.Opacity = 1;
                }
                catch { }
                ReleaseResultVisuals();
                onComplete?.Invoke();
            };
            this.BeginAnimation(UIElement.OpacityProperty, fade);
        }

        /// <summary>
        /// 3.81.2-Snapshot-1：页面被移出导航宿主时调用。
        /// 动画禁用、切换看门狗兜底等路径不会走 PlayExitAnimation，必须由这里释放。
        /// </summary>
        public void OnPageLeave()
        {
            _renderCancelled = true;
            HideRenderLoading();
            ReleaseResultVisuals();
        }

        private void ReleaseResultVisuals()
        {
            // 3.81.2-Snapshot-1：释放可能被“动画完成”和“页面离开”重复调用，必须幂等
            if (_released) return;
            _released = true;
            _releasedItemCount = _items?.Count ?? 0;

            _renderCancelled = true;
            try { DrawResultRenderer.StopAllAnimations(); } catch { }
            try { _soundPlayer.Stop(); } catch { }

            // 断开列表滚动事件与字段，避免旧滚动区随页面缓存驻留
            try
            {
                if (_listScroll != null)
                {
                    _listScroll.ScrollChanged -= ListScroll_ScrollChanged;
                    _listScroll = null;
                }
            }
            catch { }

            try
            {
                if (CardsHost != null)
                {
                    CardsHost.Children.Clear();
                    CardsHost.ColumnDefinitions.Clear();
                    CardsHost.RowDefinitions.Clear();
                    CardsHost.ClearValue(FrameworkElement.MaxHeightProperty);
                    CardsHost.Tag = null;
                }
            }
            catch { }

            // 背景图片画刷、加载遮罩背景也持有位图引用；下次 OnOpen 会重新 ApplyBackground
            _glassBackdrop = null;
            _loadingBrush = null;
            try { if (RenderLoadingPanel != null) RenderLoadingPanel.Background = null; } catch { }
            try { if (ResultRoot != null) ResultRoot.Background = null; } catch { }

            // 断开对百万级 DrawResultData 的引用；消息发布后没有其它长期持有者
            try
            {
                if (_items != null)
                {
                    _items.Clear();
                    _items.TrimExcess();
                }
            }
            catch { }
            _items = new List<DrawResultData>();

            _pageIndex = 1;
            _pageCount = 1;
            _totalDrawn = 0;
            _isPaging = false;

            try { if (TxtCountHint != null) TxtCountHint.Text = ""; } catch { }
            try { if (TxtHistoryNotice != null) TxtHistoryNotice.Visibility = Visibility.Collapsed; } catch { }
            try { if (PagerPanel != null) PagerPanel.Visibility = Visibility.Collapsed; } catch { }

            // 渲染器的静态缓存也持有当前页数据与整棵视觉树
            try { DrawResultRenderer.ReleaseResultCache(CardsHost); } catch { }

            // 大结果离开后做一次 LOH 压缩，避免工作集长期停在峰值
            if (_releasedItemCount >= 100_000)
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    long before = GC.GetTotalMemory(false) / (1024 * 1024);
                    try { System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce; } catch { }
                    GC.Collect(2, GCCollectionMode.Forced, true, true);
                    GC.WaitForPendingFinalizers();
                    GC.Collect(2, GCCollectionMode.Forced, true, true);
                    RuntimeLog.Info($"结果页释放完成：条目={_releasedItemCount}，托管 {before}MB -> {GC.GetTotalMemory(false) / (1024 * 1024)}MB，工作集={Environment.WorkingSet / (1024 * 1024)}MB");
                }), DispatcherPriority.ApplicationIdle);
            }
        }

        public void PlayEnterAsReverseAnimation(Action onComplete) => PlayEnterAnimation(onComplete);

        public bool TryHandleEscape()
        {
            BtnOk_Click(this, new RoutedEventArgs());
            return true;
        }

        private async void OnOpen(AppMessages.OpenDrawResultPage msg)
        {
            if (msg == null) return;
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => OnOpen(msg)));
                return;
            }

            // 先释放上一轮结果，避免大量抽取时新旧两套视觉树同时驻留
            ReleaseResultVisuals();
            _released = false;

            _items = msg.Items ?? new List<DrawResultData>();
            _poolDir = msg.PoolDir ?? "";
            _lastDrawCount = msg.LastDrawCount <= 0 ? 1 : msg.LastDrawCount;
            _displayMode = msg.DisplayMode;
            _highlight = msg.Highlight;
            _settings = msg.Settings ?? new PersonalizationSettings();
            _historyDisabled = msg.HistoryDisabled;

            // ★ 3.77.0-snapshot-17：分页状态复位（普通抽取只有 1 页，分页条隐藏）
            _totalDrawn = msg.TotalDrawn > 0 ? msg.TotalDrawn : _items.Count;
            _pageIndex = 1;
            _pageCount = Math.Max(1, (int)((_items.Count + ResultPageSize - 1L) / ResultPageSize));
            UpdatePager();

            // ★ 页面实例是复用的：上次的滚动位置会留在原处，这里先复位到顶部
            try
            {
                if (ResultScrollViewer != null) ResultScrollViewer.ScrollToVerticalOffset(0);
                if (PageScrollBar != null) PageScrollBar.Value = 0;
                if (_listScroll != null) _listScroll.ScrollToVerticalOffset(0);
            }
            catch { }

            var renderTimer = System.Diagnostics.Stopwatch.StartNew();
            RuntimeLog.Info($"开始渲染抽取结果：条目={_items.Count}，模式={_displayMode}，卡池目录={_poolDir}，上次次数={_lastDrawCount}");
            ApplyBackground(); // ★ 调用背景应用

            // ★ 先显示加载遮罩，再分批生成结果，避免大量结果时界面未响应。
            //   但结果很少（<500 条）时渲染几乎瞬间完成，显示遮罩只会闪一下，所以不显示。
            _renderCancelled = false;
            bool showRenderLoading = CurrentPageItemCount >= UiThresholds.LoadingOverlayMinCount;
            if (showRenderLoading)
            {
                ShowRenderLoading();
            }
            else
            {
                // 不显示遮罩，但渲染期间仍先收起底部按钮，渲染完再显示
                if (RenderLoadingPanel != null) RenderLoadingPanel.Visibility = Visibility.Collapsed;
                if (ButtonBar != null) ButtonBar.Visibility = Visibility.Collapsed;
            }
            try
            {
                await Dispatcher.Yield(DispatcherPriority.Background);
                await PopulateResultsAsync();
                RuntimeLog.Info($"抽取结果渲染完成：条目={_items.Count}，耗时={renderTimer.ElapsedMilliseconds}ms，工作集={System.Diagnostics.Process.GetCurrentProcess().WorkingSet64 / 1024 / 1024}MB");
            }
            catch (Exception ex)
            {
                RuntimeLog.Error(ex, $"抽取结果渲染失败：条目={_items.Count}，模式={_displayMode}");
                HideRenderLoading();
                _drawButtonsVisible = false;
                SetDrawButtonsVisible(true);
            }

            // 布局完成后再应用一次：确保按钮样式与背景/主题完全一致
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try { ApplyBackground(); } catch { }
            }), System.Windows.Threading.DispatcherPriority.Background);
        }

        // 渲染过程中用户离开页面时置为 true，后台的逐行生成会尽快停下
        private bool _renderCancelled;

        private void UpdateRenderProgress(int built, int total)
        {
            try
            {
                double percent = total > 0 ? Math.Min(100, built * 100.0 / total) : 0;
                if (RenderProgressBar != null) RenderProgressBar.Value = percent;
                if (RenderProgressText != null) RenderProgressText.Text = $"{percent:0}%";
            }
            catch { }
        }

        private void ShowRenderLoading()
        {
            try
            {
                AppBusy.Enter("render");
                if (RenderLoadingPanel != null) RenderLoadingPanel.Visibility = Visibility.Visible;
                if (RenderSpinner != null)
                {

                    // 状态类动画：禁用动画时也照常旋转
                    RenderSpinner.Start();
                }
                if (RenderProgressBar != null) RenderProgressBar.Value = 0;
                if (RenderProgressText != null) RenderProgressText.Text = "0%";
                if (ButtonBar != null) ButtonBar.Visibility = Visibility.Collapsed;
            }
            catch { }
        }

        private void HideRenderLoading()
        {
            try
            {
                AppBusy.Exit("render");
                if (RenderSpinner != null) RenderSpinner.Stop();
                if (RenderLoadingPanel != null) RenderLoadingPanel.Visibility = Visibility.Collapsed;
            }
            catch { }
        }

        /// <summary>整页滚轮：无论指针在哪，都滚动结果内容；同时支持触摸上下滑动。</summary>
        private void ResultRoot_PreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
        {
            try
            {
                if (CardsHost?.Tag is ScrollViewer listScroll)
                {
                    if (listScroll.ScrollableHeight > 1)
                    {
                        listScroll.ScrollToVerticalOffset(listScroll.VerticalOffset - e.Delta);
                        e.Handled = true;
                    }
                    return;
                }

                if (ResultScrollViewer != null && ResultScrollViewer.ScrollableHeight > 1)
                {
                    ResultScrollViewer.ScrollToVerticalOffset(ResultScrollViewer.VerticalOffset - e.Delta);
                    e.Handled = true;
                }
            }
            catch { }
        }
        private ScrollViewer _listScroll;

        /// <summary>当前起作用的滚动区：列表模式用列表自己的 ScrollViewer，网格模式用页面主体。</summary>
        private ScrollViewer ActiveScroller => _listScroll ?? ResultScrollViewer;

        /// <summary>把页面右侧整高滚动条与列表滚动区绑定。</summary>
        private void SyncPageScrollBar()
        {
            try
            {
                if (PageScrollBar == null) return;

                var listScroll = CardsHost?.Tag as ScrollViewer;

                if (!ReferenceEquals(_listScroll, listScroll))
                {
                    if (_listScroll != null)
                    {
                        _listScroll.ScrollChanged -= ListScroll_ScrollChanged;
                    }

                    _listScroll = listScroll;

                    if (_listScroll != null)
                    {
                        _listScroll.ScrollChanged += ListScroll_ScrollChanged;
                    }
                }

                UpdatePageScrollBar();
            }
            catch { }
        }

        private void ListScroll_ScrollChanged(object sender, ScrollChangedEventArgs e) => UpdatePageScrollBar();

        private void UpdatePageScrollBar()
        {
            try
            {
                if (PageScrollBar == null) return;

                var scroller = ActiveScroller;
                if (scroller == null)
                {
                    PageScrollBar.Visibility = Visibility.Collapsed;
                    return;
                }

                double max = Math.Max(0, scroller.ExtentHeight - scroller.ViewportHeight);
                PageScrollBar.Maximum = max;
                PageScrollBar.ViewportSize = Math.Max(1, scroller.ViewportHeight);
                PageScrollBar.LargeChange = Math.Max(1, scroller.ViewportHeight);
                PageScrollBar.SmallChange = 32;

                if (Math.Abs(PageScrollBar.Value - scroller.VerticalOffset) > 0.5)
                    PageScrollBar.Value = scroller.VerticalOffset;

                PageScrollBar.Visibility = max > 1 ? Visibility.Visible : Visibility.Collapsed;
            }
            catch { }
        }

        private void PageScrollBar_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            try
            {
                var scroller = ActiveScroller;
                if (scroller == null) return;
                if (Math.Abs(scroller.VerticalOffset - PageScrollBar.Value) > 0.5)
                    scroller.ScrollToVerticalOffset(PageScrollBar.Value);
            }
            catch { }
        }
        private void ResultRoot_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            try
            {
                if (_settings?.EffectiveBackgroundMode != BackgroundMode.Image) return;
                if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) < 1
                    && Math.Abs(e.NewSize.Height - e.PreviousSize.Height) < 1) return;

                Dispatcher.BeginInvoke(new Action(() =>
                {
                    try { ApplyBackground(); } catch { }
                }), System.Windows.Threading.DispatcherPriority.Background);
            }
            catch { }
        }

        private ImageSource _glassBackdrop;
        private Brush _loadingBrush;
        private const double GlassPad = 24;
        private bool _pendingBgApply;

        /// <summary>把整页背景图渲染成一张模糊位图，供按钮做「毛玻璃」底。</summary>
        private void BuildGlassBackdrop()
        {
            try
            {
                _glassBackdrop = null;
                if (ResultRoot == null || _settings == null) return;

                ResultRoot.UpdateLayout();

                double w = ResultRoot.ActualWidth;
                double h = ResultRoot.ActualHeight;
                if (w < 8 || h < 8) return;

                string bgPath = ResolvePath(_settings.BackgroundImage);
                if (!File.Exists(bgPath)) return;

                var bmp = LoadBitmapSafe(bgPath);
                if (bmp == null) return;

                int pw = (int)Math.Ceiling(w + GlassPad * 2);
                int ph = (int)Math.Ceiling(h + GlassPad * 2);
                if (pw <= 0 || ph <= 0) return;

                var rect = new System.Windows.Shapes.Rectangle
                {
                    Width = pw,
                    Height = ph,
                    Fill = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill },
                    Effect = new BlurEffect { Radius = 18, KernelType = KernelType.Gaussian }
                };

                var canvas = new Grid { Width = pw, Height = ph };
                canvas.Children.Add(rect);
                canvas.Children.Add(new System.Windows.Shapes.Rectangle
                {
                    Width = pw,
                    Height = ph,
                    Fill = new SolidColorBrush(Color.FromArgb(0x3A, 0x00, 0x00, 0x00))
                });
                canvas.Measure(new Size(pw, ph));
                canvas.Arrange(new Rect(0, 0, pw, ph));
                canvas.UpdateLayout();

                var rtb = new RenderTargetBitmap(pw, ph, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(canvas);
                rtb.Freeze();
                _glassBackdrop = rtb;
            }
            catch { _glassBackdrop = null; }
        }
        // ★ 解析并应用个性化背景（默认 / 纯色 / 图片），并让按钮自动适配
        private void ApplyBackground()
        {
            if (ResultRoot == null) return;

            // 图片背景的毛玻璃需要先完成布局，拿不到尺寸时延后一帧再处理
            if (_settings?.EffectiveBackgroundMode == BackgroundMode.Image
                && (ResultRoot.ActualWidth < 8 || ResultRoot.ActualHeight < 8))
            {
                if (!_pendingBgApply)
                {
                    _pendingBgApply = true;
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        _pendingBgApply = false;
                        try { ApplyBackground(); } catch { }
                    }), System.Windows.Threading.DispatcherPriority.Background);
                }
                return;
            }

            var mode = _settings?.EffectiveBackgroundMode ?? BackgroundMode.Default;
            bool hasImage = false;

            if (mode == BackgroundMode.Image)
            {
                string bgPath = ResolvePath(_settings.BackgroundImage);
                if (File.Exists(bgPath))
                {
                    var bmp = ImageBlurUtil.LoadSource(bgPath) ?? LoadBitmapSafe(bgPath);
                    if (bmp != null)
                    {
                        // ★ 背景图模糊：结果页 / 加载界面分别按「模糊效果」弹窗里的开关决定
                        double blur = _settings?.BackgroundBlur ?? 0;
                        System.Windows.Media.Imaging.BitmapSource shown =
                            (blur > 0.5 && _settings?.BlurOnResult == true)
                                ? ImageBlurUtil.MakeBlurred(bmp, blur)
                                : (System.Windows.Media.Imaging.BitmapSource)bmp;

                        ResultRoot.Background = new ImageBrush(shown) { Stretch = Stretch.UniformToFill };

                        System.Windows.Media.Imaging.BitmapSource loading = shown;
                        if (blur > 0.5 && _settings?.BlurOnResult == true && _settings?.BlurOnLoading == false)
                        {
                            // 结果页模糊、加载界面不模糊：加载遮罩单独用原图
                            loading = (System.Windows.Media.Imaging.BitmapSource)bmp;
                        }
                        else if (blur > 0.5 && _settings?.BlurOnResult == false && _settings?.BlurOnLoading == true)
                        {
                            loading = ImageBlurUtil.MakeBlurred(bmp, blur);
                        }
                        _loadingBrush = new ImageBrush(loading) { Stretch = Stretch.UniformToFill };

                        hasImage = true;
                        BuildGlassBackdrop();
                    }
                }
            }

            Color solid = Color.FromRgb(0xF0, 0xF0, 0xF0);
            if (!hasImage)
            {
                if (mode == BackgroundMode.Color)
                {
                    try { solid = (Color)ColorConverter.ConvertFromString(_settings.BackgroundColor); } catch { }
                }
                else
                {
                    // 默认：浅色灰色 / 深色深色，跟随主题
                    if (ThemeManager.GetBrush("Bg_F0F0F0") is SolidColorBrush themeBrush)
                        solid = themeBrush.Color;
                }
                ResultRoot.Background = new SolidColorBrush(solid);
                _loadingBrush = null;
            }

            ApplyResultButtons(mode, hasImage, solid);

            // ★ 「正在生成抽取结果」遮罩也要跟页面背景一致（纯色 / 图片）
            try
            {
                if (RenderLoadingPanel != null) RenderLoadingPanel.Background = _loadingBrush ?? ResultRoot.Background;
            }
            catch { }
        }

        /// <summary>
        /// 3.79.2-Snapshot-2：右侧两个操作按钮恢复横向排列，各自宽度随文字自适应（120/100~240），
        /// 长语言时按钮内文字单行省略（XAML 的 TextTrimming）。
        /// </summary>
        private void ResizeRightActionButtons()
        {
            if (ButtonBar == null || BtnContinueDraw == null || BtnOk == null) return;

            var buttons = new[] { (BtnContinueDraw, 120.0), (BtnOk, 100.0) };
            foreach (var (btn, minWidth) in buttons)
            {
                try
                {
                    btn.Width = double.NaN;
                    btn.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    double width = Math.Min(240.0, Math.Max(minWidth, btn.DesiredSize.Width));
                    btn.Width = width;
                }
                catch { }
            }
        }

        /// <summary>
        /// 图片背景 → 半透明「毛玻璃」按钮；纯色/默认背景 → 高对比强调按钮。
        /// </summary>
        private void ApplyResultButtons(BackgroundMode mode, bool hasImage, Color background)
        {
            if (BtnContinueDraw == null || BtnOk == null) return;

            // 默认背景：保持原版按钮样式
            if (mode == BackgroundMode.Default)
            {
                foreach (var btn in new[] { BtnContinueDraw, BtnOk })
                {
                    btn.ClearValue(Control.BackgroundProperty);
                    btn.ClearValue(Control.BorderBrushProperty);
                    btn.ClearValue(Control.ForegroundProperty);
                }
                if (TxtCountHint != null) TxtCountHint.ClearValue(TextBlock.ForegroundProperty);
                return;
            }

            if (hasImage)
            {
                var glassBorder = new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF));
                var fallback = new SolidColorBrush(Color.FromArgb(0x42, 0xFF, 0xFF, 0xFF));

                if (_glassBackdrop == null) BuildGlassBackdrop();

                foreach (var btn in new[] { BtnContinueDraw, BtnOk })
                {
                    bool applied = false;

                    if (_glassBackdrop is BitmapSource backdrop)
                    {
                        try
                        {
                            btn.UpdateLayout();
                            Point pt = btn.TransformToVisual(ResultRoot).Transform(new Point(0, 0));
                            double bw = btn.ActualWidth > 2 ? btn.ActualWidth : btn.Width;
                            double bh = btn.ActualHeight > 2 ? btn.ActualHeight : btn.Height;

                            if (bw > 2 && bh > 2)
                            {
                                btn.Background = new ImageBrush(backdrop)
                                {
                                    Stretch = Stretch.Fill,
                                    ViewboxUnits = BrushMappingMode.Absolute,
                                    Viewbox = new Rect(pt.X + GlassPad, pt.Y + GlassPad, bw, bh)
                                };
                                applied = true;
                            }
                        }
                        catch { }
                    }

                    if (!applied) btn.Background = fallback;

                    btn.BorderBrush = glassBorder;
                    btn.Foreground = Brushes.White;
                }
                // 标题颜色跟随主题
                if (TxtCountHint != null) TxtCountHint.ClearValue(TextBlock.ForegroundProperty);
                return;
            }

            bool lightBackground = IsLightColor(background);

            // 纯色背景：按钮使用同色系「更亮」的颜色，并按对比度自动选择深/浅文字
            Color buttonColor = ScaleColor(background, lightBackground ? 1.22 : 1.60);
            Color borderColor = ScaleColor(background, lightBackground ? 0.60 : 0.80);
            Brush fill = new SolidColorBrush(buttonColor);
            Brush text = IsLightColor(buttonColor)
                ? new SolidColorBrush(Color.FromRgb(0x1A, 0x1A, 0x1A))
                : Brushes.White;

            foreach (var btn in new[] { BtnContinueDraw, BtnOk })
            {
                btn.Background = fill;
                btn.BorderBrush = new SolidColorBrush(borderColor);
                btn.Foreground = text;
            }

            // 标题颜色跟随主题
            if (TxtCountHint != null) TxtCountHint.ClearValue(TextBlock.ForegroundProperty);
        }

        /// <summary>按比例调整颜色明度（大于 1 变亮，小于 1 变暗）。</summary>
        private static Color ScaleColor(Color c, double factor)
        {
            return Color.FromRgb(
                (byte)Math.Min(255, Math.Round(c.R * factor)),
                (byte)Math.Min(255, Math.Round(c.G * factor)),
                (byte)Math.Min(255, Math.Round(c.B * factor)));
        }

        private static bool IsLightColor(Color c)
        {
            double luminance = (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0;
            return luminance >= 0.55;
        }

        private string ResolvePath(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            try
            {
                if (Path.IsPathRooted(path)) return path;
                if (!string.IsNullOrEmpty(_poolDir))
                {
                    string combined = Path.Combine(_poolDir, path);
                    if (File.Exists(combined)) return combined;
                }
                return path;
            }
            catch { return path; }
        }

        private static BitmapImage LoadBitmapSafe(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(path, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch { }

            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    bmp.StreamSource = fs;
                    bmp.EndInit();
                }
                bmp.Freeze();
                return bmp;
            }
            catch { }
            return null;
        }

        private async Task PopulateResultsAsync()
        {
            // ★ 3.77.0-snapshot-17：只渲染当前页，避免 100 万条结果一次性建视觉树
            int start = Math.Max(0, (_pageIndex - 1) * ResultPageSize);
            int take = Math.Min(ResultPageSize, Math.Max(0, _items.Count - start));
            List<DrawResultData> pageItems = take > 0
                ? _items.GetRange(start, take)
                : new List<DrawResultData>();

            long total = _totalDrawn > 0 ? _totalDrawn : _items.Count;
            if (_lastDrawCount == 1)
                TxtCountHint.Text = LocalizationService.Get("DrawResult.SingleTitle");
            else
                TxtCountHint.Text = total > 0 ? LocalizationService.Format("DrawResult.CountFormat", total) : "";

            // 超出 100 万条的部分只计数、不逐条保留
            if (total > _items.Count)
                TxtCountHint.Text += LocalizationService.Format("DrawResult.CountTruncated", _items.Count);

            // 3.81.2-Snapshot-1：历史记录禁用时，离开结果页后明细无法恢复
            if (TxtHistoryNotice != null)
            {
                if (_historyDisabled && total > _items.Count)
                {
                    TxtHistoryNotice.Text = LocalizationService.Format("DrawResult.HistoryDisabledTruncated", _items.Count);
                    TxtHistoryNotice.Visibility = Visibility.Visible;
                }
                else
                {
                    TxtHistoryNotice.Visibility = Visibility.Collapsed;
                }
            }

            if (_displayMode == DrawResultDisplayMode.List)
            {
                // 列表模式：垂直滚动条由页面右侧单独提供，滚动区贴到窗口边缘
                // 3.80.1-Snapshot-2：底部不再预留 140；表格只到固定底栏（56）上方
                ResultScrollViewer.Margin = new Thickness(20, 20, 20, 8);
                CardsHost.Margin = new Thickness(0);
                ResultScrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
                ResultScrollViewer.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;

                var binding = new Binding("ViewportHeight")
                {
                    Source = ResultScrollViewer,
                    Mode = BindingMode.OneWay
                };
                CardsHost.SetBinding(FrameworkElement.MaxHeightProperty, binding);
            }
            else
            {
                // ★ 网格模式：内置滚动条不显示，改用页面右侧整高的 PageScrollBar
                //   （贴住窗口右边、占满高度、跟随主题，不会因为自定义背景而显出一条浅色槽）
                // 3.80.1-Snapshot-2：底部不再预留 140；表格只到固定底栏（56）上方
                ResultScrollViewer.Margin = new Thickness(20, 20, 20, 8);
                CardsHost.Margin = new Thickness(0);
                ResultScrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
                ResultScrollViewer.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
                CardsHost.ClearValue(FrameworkElement.MaxHeightProperty);
            }

            // ★ 传入 _settings 和 _poolDir，以便根据背景设置处理局部毛玻璃效果
            await DrawResultRenderer.RenderAsync(CardsHost, pageItems, _displayMode, _highlight, _settings, _poolDir,
                _glassBackdrop as BitmapSource, ResultRoot,
                (built, total) => UpdateRenderProgress(built, total),
                () => _renderCancelled);

            // 页面已离开（用户在大结果渲染中返回主界面）时，不再更新 UI 或播放音效
            if (_renderCancelled) return;

            // 等一次布局完成后再收起遮罩，避免大结果集的首帧布局期间露出空白
            await Dispatcher.Yield(DispatcherPriority.Loaded);

            // 渲染完成后再复位一次（内容高度变化后滚动范围也会变），保证一进来就在顶部
            try
            {
                if (ResultScrollViewer != null) ResultScrollViewer.ScrollToVerticalOffset(0);
                if (_listScroll != null) _listScroll.ScrollToVerticalOffset(0);
                if (PageScrollBar != null) PageScrollBar.Value = 0;
            }
            catch { }

            // 刷新页面级滚动条：网格模式用主体滚动区，列表模式用列表滚动区
            UpdatePageScrollBar();

            // ★ 结果生成完毕后再显示按钮，避免加载过程中被点击
            HideRenderLoading();
            _drawButtonsVisible = false;
            SetDrawButtonsVisible(true);
            PlayResultSounds();
        }

        // ============================================================
        // 3.77.0-snapshot-17：大量结果分页
        // ============================================================

        /// <summary>当前页包含的条目数（用于判断是否显示加载遮罩）。</summary>
        private int CurrentPageItemCount
        {
            get
            {
                if (_items == null || _items.Count == 0) return 0;
                int start = Math.Max(0, (_pageIndex - 1) * ResultPageSize);
                return Math.Max(0, Math.Min(ResultPageSize, _items.Count - start));
            }
        }

        private void UpdatePager()
        {
            try
            {
                if (PagerPanel == null) return;

                if (_pageCount <= 1)
                {
                    PagerPanel.Visibility = Visibility.Collapsed;
                    return;
                }

                PagerPanel.Visibility = Visibility.Visible;
                // 3.77.0-snapshot-19：页码是可输入的文本框，回车跳转；不回车时仍显示当前页
                if (TxtPageInput != null)
                {
                    TxtPageInput.Text = _pageIndex.ToString();
                    // 3.77.0-snapshot-20：按总页数的位数放宽，避免「100」这种页码被裁掉
                    int digits = _pageCount.ToString("N0").Length;
                    TxtPageInput.Width = Math.Max(52, 14 + digits * 9);
                }
                if (TxtPageTotal != null) TxtPageTotal.Text = LocalizationService.Format("DrawResult.PageTotalFormat", _pageCount);
                if (BtnPrevPage != null) BtnPrevPage.IsEnabled = _pageIndex > 1;
                if (BtnNextPage != null) BtnNextPage.IsEnabled = _pageIndex < _pageCount;
            }
            catch { }
        }

        private async void PrevPage_Click(object sender, RoutedEventArgs e)
        {
            await GoToPageAsync(_pageIndex - 1);
        }

        private async void NextPage_Click(object sender, RoutedEventArgs e)
        {
            await GoToPageAsync(_pageIndex + 1);
        }

        private async void TxtPageInput_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;

            int page;
            if (!PagerInput.TryParse(TxtPageInput.Text, _pageCount, out page))
            {
                ShowInvalidPageWarning();
                TxtPageInput.Text = _pageIndex.ToString();
                return;
            }

            if (page == _pageIndex)
            {
                TxtPageInput.Text = _pageIndex.ToString();
                return;
            }

            await GoToPageAsync(page);
        }

        private void ShowInvalidPageWarning()
        {
            try
            {
                ToastNotification.ShowWarning(Window.GetWindow(this),
                    LocalizationService.Format("Pager.InvalidPageFormat", _pageCount));
            }
            catch { }
        }

        private void TxtPageInput_GotFocus(object sender, RoutedEventArgs e)
        {
            try { TxtPageInput?.SelectAll(); } catch { }
        }

        private void TxtPageInput_LostFocus(object sender, RoutedEventArgs e)
        {
            // 失焦时把非法输入/旧输入还原成当前页
            try { if (TxtPageInput != null) TxtPageInput.Text = _pageIndex.ToString(); } catch { }
        }

        private async Task GoToPageAsync(int page)
        {
            if (_isPaging || _pageCount <= 1) return;

            page = Math.Max(1, Math.Min(_pageCount, page));
            if (page == _pageIndex) return;

            _isPaging = true;
            try
            {
                if (BtnPrevPage != null) BtnPrevPage.IsEnabled = false;
                if (BtnNextPage != null) BtnNextPage.IsEnabled = false;

                _pageIndex = page;
                _renderCancelled = false;

                // 每页对象 ≥500 时才显示加载遮罩（与整页渲染的约定一致）
                bool showLoading = CurrentPageItemCount >= UiThresholds.LoadingOverlayMinCount;
                if (showLoading)
                {
                    ShowRenderLoading();
                }
                else
                {
                    if (RenderLoadingPanel != null) RenderLoadingPanel.Visibility = Visibility.Collapsed;
                    if (ButtonBar != null) ButtonBar.Visibility = Visibility.Collapsed;
                }

                await Dispatcher.Yield(DispatcherPriority.Background);
                await PopulateResultsAsync();
            }
            catch (Exception ex)
            {
                RuntimeLog.Error(ex, $"结果页翻页失败：页码={page}");
                HideRenderLoading();
                _drawButtonsVisible = false;
                SetDrawButtonsVisible(true);
            }
            finally
            {
                _isPaging = false;
                UpdatePager();
            }
        }

        private void PlayResultSounds()
        {
            try
            {
                if (App.IsSoundEffectMuted || _settings == null || _settings.SoundMode == SoundMode.None) return;

                // ★ 仅在单抽时（_items.Count == 1）播放音效，多抽不播
                if (_items.Count != 1) return;

                if (_settings.SoundMode == SoundMode.Global)
                {
                    PlaySoundFile(_settings.GlobalSoundFile);
                }
                else if (_settings.SoundMode == SoundMode.PerItem)
                {
                    var item = _items[0];
                    var pi = _settings.Items?.FirstOrDefault(x => x.ObjectName == item.ObjectName);
                    if (pi != null) PlaySoundFile(pi.SoundFile);
                }
            }
            catch { }
        }

        private void PlaySoundFile(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path)) return;
                string fullPath = path;
                if (!Path.IsPathRooted(fullPath) && !string.IsNullOrEmpty(_poolDir))
                {
                    fullPath = Path.Combine(_poolDir, path);
                }
                if (!File.Exists(fullPath))
                {
                    RuntimeLog.Warn("抽卡音效文件不存在：" + path);
                    return;
                }

                _soundPlayer.Open(new Uri(fullPath, UriKind.Absolute));
                _soundPlayer.Volume = Math.Max(0, Math.Min(1, App.SoundEffectVolume));
                _soundPlayer.Play();
            }
            catch { }
        }

        private async void BtnContinueDraw_Click(object sender, RoutedEventArgs e)
        {
            var win = Window.GetWindow(this) as MainWindow;
            if (win == null) return;

            var session = DrawSession.Current;
            if (session == null || session.Pool == null || session.Pool.Items.Count == 0)
                return;

            int count;

            if (_lastDrawCount <= 1)
            {
                count = 1;
            }
            else
            {
                // 3.81.2-Snapshot-3：次数面板上限按开关与历史记录状态决定
                int panelMax = DrawFlowHelper.GetDrawCountLimit();
                int? picked = await win.ShowDrawCountPanelAsync(_lastDrawCount, panelMax);
                if (picked == null)
                {
                    // ★ 修复：输入面板取消时，平滑恢复按钮
                    SetDrawButtonsVisible(true);
                    return;
                }
                count = picked.Value;
            }

            int? adjusted = DrawFlowHelper.CheckAndAdjustCount(
                win, session.Pool, session.Engine, session.NoRepeat, count);
            if (adjusted == null)
            {
                // ★ 修复：数量超出/抽完提示框取消时，平滑恢复按钮
                SetDrawButtonsVisible(true);
                return;
            }

            // 3.81.2-Snapshot-1：历史禁用且超过 100 万次时，先确认明细无法恢复
            if (!DrawFlowHelper.ConfirmHistoryDisabledOverflow(win, adjusted.Value))
            {
                SetDrawButtonsVisible(true);
                return;
            }

            MessageBus.Publish(new AppMessages.DrawResultPageContinueDraw(adjusted.Value));
        }

        private void BtnOk_Click(object sender, RoutedEventArgs e)
        {
            try { _soundPlayer.Stop(); } catch { }
            MessageBus.Publish(new AppMessages.DrawResultPageClosed());
            MessageBus.Publish(new AppMessages.NavigateBack());
        }
    }
}
