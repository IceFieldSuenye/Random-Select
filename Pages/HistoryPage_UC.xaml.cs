using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using RandomDrawer.Messaging;

namespace RandomDrawer
{
    public partial class HistoryPage_UC : UserControl, IPageAnimation
    {
        private class PoolEntry
        {
            public string DisplayName { get; set; }
            public string Dir { get; set; }
        }
        private List<PoolEntry> _allPoolEntries = new List<PoolEntry>();

        private bool _showAll;
        private int _currentPage = 1;

        public void PlayEnterAsReverseAnimation(Action onComplete)
        {
            PlayEnterAnimation(onComplete);
        }
        private int _totalPages = 1;
        /// <summary>每页条数（分页查看）：一页 10 条本来就不会卡，低性能模式不再缩减它。</summary>
        private const int PageSize = 10;
        /// <summary>3.77.0-snapshot-19：大批量显示每页 1 万条（仍然分页，不会整份载入内存）。</summary>
        private const int BulkPageSize = 10000;

        // ---- 3.60：全部显示 + 低性能模式 → 分批渲染，滚到底自动加载下一批 ----
        /// <summary>每批渲染的行数（只有低性能模式才分批）。</summary>
        private const int ShowAllBatchSize = 300;
        /// <summary>全部显示时的原始行（逆序），用于分批追加；null 表示不是全部显示。</summary>
        private List<string> _showAllLines;
        /// <summary>已经渲染到第几行（只在全部显示 + 低性能模式下使用）。</summary>
        private int _showAllRenderedCount;
        private bool _showAllAppending;

        private bool CanAppendShowAll =>
            _showAll && App.LowEndMode && _showAllLines != null
            && _showAllRenderedCount < _showAllLines.Count;
        private string _currentPoolDir = "";
        private List<string> _poolHeaders = new List<string>();
        private int _probIndex = -1;
        private int _catIndex = -1;
        private DataView _historyView;
        private DataTable _historyTable;
        private string _historySearchText = "";
        // 点击表头排序后，关键词只在这一列里搜索；空表示搜索全部列
        private string _searchColumn = null;
        /// <summary>搜索框上的提示气泡（与选项页窗口标题共用 <see cref="HintBubble"/>）。</summary>
        private HintBubble _searchHint;

        private bool _enableStarColor = false;
        private HighlightConfig _highlight = null;

        private const string CategoryColumnName = "_Category";

        private double _lastEnterFromX = 0;
        private double _lastEnterFromY = 0;

        private Action<AppMessages.PageActivated> _onPageActivated;
        private Action<AppMessages.PoolListChanged> _onPoolListChanged;

        public HistoryPage_UC()
        {
            InitializeComponent();

            try { _showAll = IniHelper.ReadBool("UI", "HistoryShowAll", false, App.SettingsFile); } catch { }
            Loaded += (s, e) =>
            {
                UpdateViewModeButton();
                UpdateReportButtonVisibility();
            };

            HistoryGrid.AutoGeneratingColumn += HistoryGrid_AutoGeneratingColumn;

            // 行虚拟化后布局仍会变化，靠 LayoutUpdated 保证滚动条状态与范围始终最新
            HistoryGrid.LayoutUpdated += (s, e) =>
            {
                try
                {
                    if (_gridScroll == null) AttachGridScrollBar();
                    else UpdateGridScrollBar();
                }
                catch { }
            };

            _onPageActivated = OnPageActivated;
            _onPoolListChanged = OnPoolListChanged;
            MessageBus.Subscribe(_onPageActivated);
            MessageBus.Subscribe(_onPoolListChanged);

            Loaded += OnLoaded;
            Unloaded += OnUnloaded;

            // 搜索框里按 Esc：取消「仅搜索某一列」，恢复搜索全部列
            SearchHistory.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape && _searchColumn != null)
                {
                    ClearSearchColumnScope();
                    e.Handled = true;
                }
            };
        }

        // 进场动画期间先不做渲染，等动画播完再填数据（优先保证动画流畅）
        private bool _enterAnimating;
        private (List<Tuple<string, string, List<string>, string>> Rows, int MaxCols, bool Heavy)? _pendingRender;
        private string _historyColumnSignature;

        public void PlayEnterAnimation(Action onComplete)
        {
            double fromX = 0, fromY = 0;
            var src = NavigationContext.CurrentSource;

            if (src == PageEnterSource.Main) fromY = 60;
            else fromX = 80;

            var duration = src == PageEnterSource.Main
                ? TimeSpan.FromMilliseconds(420)
                : TimeSpan.FromMilliseconds(280);

            _lastEnterFromX = fromX;
            _lastEnterFromY = fromY;

            _enterAnimating = true;
            UpdateHistoryDisabledHint(animate: false);

            // 状态栏与页面同一时刻开始、同一时长：页面位移 fromY→0，
            // 状态栏自身从 -fromY-30→0，合成后视觉上从顶部向下 30px 落到 0。
            if (DisabledHistoryBanner != null
                && DisabledHistoryBanner.Visibility == Visibility.Visible)
            {
                var t = EnsureHistoryBannerTransform();
                t.BeginAnimation(TranslateTransform.YProperty, null);
                if (App.IsAnimationDisabled)
                {
                    t.Y = 0;
                }
                else
                {
                    t.Y = -fromY - HistoryBannerHeight;
                    var slide = new DoubleAnimation(-fromY - HistoryBannerHeight, 0, duration)
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                    };
                    t.BeginAnimation(TranslateTransform.YProperty, slide);
                }
            }

            Action done = () =>
            {
                _enterAnimating = false;
                var pending = _pendingRender;
                _pendingRender = null;
                if (pending.HasValue) RenderHistoryPage(pending.Value.Rows, pending.Value.MaxCols, pending.Value.Heavy);
                UpdateHistoryDisabledHint(animate: false);
                onComplete?.Invoke();
            };

            try
            {
                SlideInAnimationHelper.PlaySlideIn(this, fromX, fromY, duration, done);
            }
            catch
            {
                _enterAnimating = false;
                try { onComplete?.Invoke(); } catch { }
            }
        }

        public void PlayExitAnimation(Action onComplete)
        {
            // 页面向下 60px 退场；状态栏自身向上 90px，合成后视觉上向上 30px 离开。
            if (DisabledHistoryBanner != null
                && DisabledHistoryBanner.Visibility == Visibility.Visible
                && !App.IsAnimationDisabled)
            {
                var t = EnsureHistoryBannerTransform();
                t.BeginAnimation(TranslateTransform.YProperty, null);
                t.Y = 0;
                var dur = TimeSpan.FromMilliseconds(150);
                var slide = new DoubleAnimation(0, -60 - HistoryBannerHeight, dur)
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
                };
                t.BeginAnimation(TranslateTransform.YProperty, slide);
            }

            SlideInAnimationHelper.PlaySlideOut(this, 0, 60, onComplete);
        }

        private TranslateTransform EnsureHistoryBannerTransform()
        {
            var transform = DisabledHistoryBanner.RenderTransform as TranslateTransform;
            if (transform == null)
            {
                transform = new TranslateTransform();
                DisabledHistoryBanner.RenderTransform = transform;
            }
            return transform;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            LoadPoolComboBox();
            UpdateNoPoolState();
            RestoreLastSelection();
            UpdateHistoryDisabledHint();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            MessageBus.Unsubscribe(_onPageActivated);
            MessageBus.Unsubscribe(_onPoolListChanged);
            HideSearchHint();

            // 3.67：离开时把滚动位置一起复位，下次进来不会先闪出上一次的位置
            ResetHistoryScroll();

            // 页面缓存会长期保留实例：离开时释放大表格，避免历史记录多时占用持续增长
            try
            {
                if (HistoryGrid != null) HistoryGrid.ItemsSource = null;
                _historyTable?.Clear();
                _historyTable = null;
                _historyView = null;
                _showAllLines = null;
                _showAllRenderedCount = 0;
                _showAllAppending = false;
            }
            catch { }
        }

        /// <summary>3.67：把表格与右侧滚动条一起复位到顶部。
        /// 页面实例会被缓存，换了卡池 / 翻了页 / 重新进入时必须先复位，
        /// 否则新数据到达前滚动条还停在上一次的位置，看起来就像「位置错乱」。</summary>
        private void ResetHistoryScroll()
        {
            try
            {
                if (HistoryScrollBar != null)
                {
                    HistoryScrollBar.Value = 0;
                    HistoryScrollBar.Maximum = 0;
                    HistoryScrollBar.ViewportSize = 1;
                    HistoryScrollBar.Visibility = Visibility.Collapsed;
                }
                if (_gridScroll != null)
                {
                    _gridScroll.ScrollToVerticalOffset(0);
                    _gridScroll.ScrollToHorizontalOffset(0);
                }
            }
            catch { }
        }

        private void OnPageActivated(AppMessages.PageActivated msg)
        {
            if (msg == null || msg.PageKey != "History") return;
            LoadPoolComboBox();
            UpdateNoPoolState();
            RestoreLastSelection();
            UpdateHistoryDisabledHint();
        }

        private void OnPoolListChanged(AppMessages.PoolListChanged msg)
        {
            Dispatcher.Invoke(new Action(() =>
            {
                LoadPoolComboBox();
                UpdateNoPoolState();
                RestoreLastSelection();
            }));
        }

        // 重建卡池下拉框时屏蔽选择事件，避免反复触发整页解析
        private bool _suppressPoolSelection;

        private void RestoreLastSelection()
        {
            int idx = -1;
            if (!string.IsNullOrEmpty(App.LastSelectedPoolDir))
                idx = _allPoolEntries.FindIndex(p => p.Dir == App.LastSelectedPoolDir);
            if (idx < 0 && !string.IsNullOrEmpty(App.LastSelectedPoolName))
                idx = _allPoolEntries.FindIndex(p => p.DisplayName == App.LastSelectedPoolName
                                                  || Path.GetFileName(p.Dir) == App.LastSelectedPoolName
                                                  || PoolProtection.GetDisplayName(p.Dir) == App.LastSelectedPoolName);

            if (idx >= 0)
            {
                // 已经停在这个卡池且表格还在，就不必再解析一次（进入页面时会被多个入口重复调用）
                if (ComboPools.SelectedIndex == idx && _historyTable != null
                    && string.Equals(_currentPoolDir, _allPoolEntries[idx].Dir, StringComparison.OrdinalIgnoreCase))
                    return;

                ComboPools.SelectedIndex = idx;
            }
            else if (ComboPools.Items.Count > 0)
            {
                if (ComboPools.SelectedIndex == 0 && _historyTable != null) return;
                ComboPools.SelectedIndex = 0;
            }
        }

        private void HistoryGrid_AutoGeneratingColumn(object sender, DataGridAutoGeneratingColumnEventArgs e)
        {
            if (e.PropertyName == CategoryColumnName) e.Cancel = true;
        }

        private void LoadPoolComboBox()
        {
            bool restore = _suppressPoolSelection;
            _suppressPoolSelection = true;
            try
            {
            ComboPools.Items.Clear();
            _allPoolEntries.Clear();
            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var baseDir in App.SearchDirectories)
            {
                if (!Directory.Exists(baseDir)) continue;
                foreach (var subDir in Directory.GetDirectories(baseDir).OrderBy(d => d))
                {
                    string poolName = PoolProtection.GetDisplayName(subDir);
                    if (string.IsNullOrWhiteSpace(poolName)) poolName = Path.GetFileName(subDir);
                    string uniqueName = poolName;
                    int suffix = 2;
                    while (usedNames.Contains(uniqueName))
                    {
                        uniqueName = $"{poolName} [{suffix}]";
                        suffix++;
                    }
                    usedNames.Add(uniqueName);

                    _allPoolEntries.Add(new PoolEntry { DisplayName = uniqueName, Dir = subDir });
                    ComboPools.Items.Add(uniqueName);
                }
            }
            }
            finally
            {
                _suppressPoolSelection = restore;
            }
        }

        /// <summary>没有任何卡池时，整页显示居中的空状态。</summary>
        private void UpdateNoPoolState()
        {
            if (NoPoolPanel == null) return;
            bool hasPools = _allPoolEntries != null && _allPoolEntries.Count > 0;
            NoPoolPanel.Visibility = hasPools ? Visibility.Collapsed : Visibility.Visible;
        }

        private void ComboPools_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressPoolSelection) return;
            if (ComboPools.SelectedIndex < 0 || ComboPools.SelectedIndex >= _allPoolEntries.Count) return;

            string nextDir = _allPoolEntries[ComboPools.SelectedIndex].Dir;
            PoolWriteAccessResult readAccess = PoolProtectionService.TryUnlockForRead(
                nextDir, LocalizationService.Get("Main.Locked.ActionRead"), Window.GetWindow(this));
            if (!readAccess.Allowed)
            {
                int previousIndex = string.IsNullOrEmpty(_currentPoolDir)
                    ? -1
                    : _allPoolEntries.FindIndex(p => string.Equals(
                        p.Dir, _currentPoolDir, StringComparison.OrdinalIgnoreCase));
                _suppressPoolSelection = true;
                try { ComboPools.SelectedIndex = previousIndex; }
                finally { _suppressPoolSelection = false; }
                return;
            }

            _currentPoolDir = nextDir;

            MessageBus.Publish(new AppMessages.CurrentPoolChanged(_currentPoolDir));

            // 3.76.10：实验性功能开启时，历史页切卡池也跟着换封面音频
            if (App.ExperimentalCoverAudio && App.CoverVideoAudio)
            {
                try { CoverAudioRelay.PlayForPool(_currentPoolDir); } catch { }
            }

            _highlight = null;
            _enableStarColor = false;

            try
            {
                string gachaFile = Path.Combine(_currentPoolDir, "gacha_settings.ini");
                if (File.Exists(gachaFile))
                {
                    var gs = GachaSettings.LoadSettingsFromFile(gachaFile);
                    if (gs != null)
                    {
                        _enableStarColor = gs.EnableStarColor;
                        _highlight = HighlightConfig.FromSettings(gs);
                    }
                }
            }
            catch
            {
                _highlight = null;
                _enableStarColor = false;
            }

            _currentPage = 1;
            LoadPage();
        }

        private void LoadRealHeaders()
        {
            _poolHeaders.Clear();
            _probIndex = -1;
            _catIndex = -1;

            string content = "";

            try
            {
                content = PoolArchive.ReadDataTxtFromArchive(_currentPoolDir);

                if (!string.IsNullOrEmpty(content))
                {
                    var firstLine = content.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                    if (firstLine != null)
                    {
                        _poolHeaders = firstLine.Split(new[] { ' ', '\t', '\u3000' }, StringSplitOptions.RemoveEmptyEntries).ToList();
                        _probIndex = PoolTextRules.IndexOfProbability(_poolHeaders);
                        _catIndex = PoolTextRules.IndexOfCategory(_poolHeaders);
                    }
                }
            }
            catch { }

            if (_poolHeaders.Count == 0)
            {
                _poolHeaders.Add("字段1");
                _poolHeaders.Add("字段2");
            }
        }

        private void SetEmptyStateVisible(bool visible)
        {
            if (EmptyHistoryPanel == null || HistoryGridContainer == null) return;
            EmptyHistoryPanel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            HistoryGridContainer.Visibility = visible ? Visibility.Collapsed : Visibility.Visible;
            UpdateHistoryDisabledHint();
        }

        private const double HistoryBannerHeight = 30;
        private static readonly Thickness HistoryBannerMargin = new Thickness(-15, -15, -15, 10);
        private static readonly Thickness HistoryBannerCollapsedMargin = new Thickness(-15, -15, -15, 0);
        private int _bannerAnimVersion;

        private void UpdateHistoryDisabledHint(bool animate = true)
        {
            bool disabled = App.IsHistoryDisabled;
            bool noRecords = !_hasHistoryRows;

            if (TxtEmptyHistoryIcon != null)
                TxtEmptyHistoryIcon.Text = disabled && noRecords ? "\uEA39" : "\uE8FF";
            if (TxtEmptyHistoryText != null)
                TxtEmptyHistoryText.Visibility = disabled && noRecords ? Visibility.Collapsed : Visibility.Visible;
            if (TxtEmptyHistoryDisabledText != null)
                TxtEmptyHistoryDisabledText.Visibility = disabled && noRecords ? Visibility.Visible : Visibility.Collapsed;

            bool showBanner = disabled && !noRecords;
            if (showBanner) ShowHistoryBanner(animate);
            else HideHistoryBanner(animate);
        }

        private void SetHistoryBannerImmediate(bool visible)
        {
            _bannerAnimVersion++;
            var banner = DisabledHistoryBanner;
            if (banner == null) return;

            banner.BeginAnimation(OpacityProperty, null);
            banner.BeginAnimation(HeightProperty, null);
            banner.BeginAnimation(MarginProperty, null);
            banner.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            banner.Opacity = visible ? 1 : 0;
            banner.Height = HistoryBannerHeight;
            banner.Margin = HistoryBannerMargin;
        }

        private void ShowHistoryBanner(bool animate)
        {
            var banner = DisabledHistoryBanner;
            if (banner == null) return;
            if (banner.Visibility == Visibility.Visible && banner.Height >= HistoryBannerHeight - 0.5)
                return;

            int version = ++_bannerAnimVersion;
            banner.BeginAnimation(OpacityProperty, null);
            banner.BeginAnimation(HeightProperty, null);
            banner.BeginAnimation(MarginProperty, null);
            banner.Visibility = Visibility.Visible;

            if (!animate || App.IsAnimationDisabled)
            {
                banner.Opacity = 1;
                banner.Height = HistoryBannerHeight;
                banner.Margin = HistoryBannerMargin;
                return;
            }

            banner.Opacity = 0;
            banner.Height = 0;
            banner.Margin = HistoryBannerCollapsedMargin;

            var dur = TimeSpan.FromMilliseconds(180);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var fade = new DoubleAnimation(0, 1, dur) { EasingFunction = ease };
            var grow = new DoubleAnimation(0, HistoryBannerHeight, dur) { EasingFunction = ease };
            var margin = new ThicknessAnimation(HistoryBannerCollapsedMargin, HistoryBannerMargin, dur)
            {
                EasingFunction = ease
            };
            fade.Completed += (s, e) =>
            {
                if (version != _bannerAnimVersion) return;
                banner.BeginAnimation(OpacityProperty, null);
                banner.BeginAnimation(HeightProperty, null);
                banner.BeginAnimation(MarginProperty, null);
                banner.Opacity = 1;
                banner.Height = HistoryBannerHeight;
                banner.Margin = HistoryBannerMargin;
            };
            banner.BeginAnimation(OpacityProperty, fade);
            banner.BeginAnimation(HeightProperty, grow);
            banner.BeginAnimation(MarginProperty, margin);
        }

        private void HideHistoryBanner(bool animate)
        {
            var banner = DisabledHistoryBanner;
            if (banner == null) return;
            if (banner.Visibility != Visibility.Visible)
            {
                SetHistoryBannerImmediate(false);
                return;
            }

            if (!animate || App.IsAnimationDisabled)
            {
                SetHistoryBannerImmediate(false);
                return;
            }

            int version = ++_bannerAnimVersion;
            banner.BeginAnimation(OpacityProperty, null);
            banner.BeginAnimation(HeightProperty, null);
            banner.BeginAnimation(MarginProperty, null);

            double fromHeight = banner.ActualHeight > 0 ? banner.ActualHeight : HistoryBannerHeight;
            var dur = TimeSpan.FromMilliseconds(180);
            var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
            var fade = new DoubleAnimation(banner.Opacity, 0, dur) { EasingFunction = ease };
            var shrink = new DoubleAnimation(fromHeight, 0, dur) { EasingFunction = ease };
            var margin = new ThicknessAnimation(HistoryBannerMargin, HistoryBannerCollapsedMargin, dur)
            {
                EasingFunction = ease
            };
            fade.Completed += (s, e) =>
            {
                if (version != _bannerAnimVersion) return;
                banner.BeginAnimation(OpacityProperty, null);
                banner.BeginAnimation(HeightProperty, null);
                banner.BeginAnimation(MarginProperty, null);
                banner.Visibility = Visibility.Collapsed;
                banner.Opacity = 0;
                banner.Height = HistoryBannerHeight;
                banner.Margin = HistoryBannerMargin;
            };
            banner.BeginAnimation(OpacityProperty, fade);
            banner.BeginAnimation(HeightProperty, shrink);
            banner.BeginAnimation(MarginProperty, margin);
        }

        private void ShowHistoryBannerFromTop()
        {
            var banner = DisabledHistoryBanner;
            if (banner == null || banner.Visibility != Visibility.Visible) return;

            var transform = banner.RenderTransform as TranslateTransform;
            if (transform == null)
            {
                transform = new TranslateTransform();
                banner.RenderTransform = transform;
            }

            transform.BeginAnimation(TranslateTransform.YProperty, null);
            transform.Y = -HistoryBannerHeight;
            banner.Opacity = 1;

            if (App.IsAnimationDisabled)
            {
                transform.Y = 0;
                return;
            }

            var slide = new DoubleAnimation(-HistoryBannerHeight, 0, TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            transform.BeginAnimation(TranslateTransform.YProperty, slide);
        }

        private void HideHistoryBannerToTop(Action done)
        {
            var banner = DisabledHistoryBanner;
            if (banner == null || banner.Visibility != Visibility.Visible)
            {
                done?.Invoke();
                return;
            }

            var transform = banner.RenderTransform as TranslateTransform;
            if (transform == null)
            {
                transform = new TranslateTransform();
                banner.RenderTransform = transform;
            }

            transform.BeginAnimation(TranslateTransform.YProperty, null);
            banner.BeginAnimation(HeightProperty, null);
            banner.BeginAnimation(MarginProperty, null);
            banner.Height = HistoryBannerHeight;
            banner.Margin = HistoryBannerMargin;
            transform.Y = 0;

            if (App.IsAnimationDisabled)
            {
                banner.Visibility = Visibility.Collapsed;
                done?.Invoke();
                return;
            }

            var dur = TimeSpan.FromMilliseconds(150);
            var slide = new DoubleAnimation(0, -HistoryBannerHeight, dur)
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
            };
            var fade = new DoubleAnimation(1, 0, dur);
            slide.Completed += (s, e) =>
            {
                banner.Visibility = Visibility.Collapsed;
                banner.Opacity = 1;
                transform.Y = 0;
                done?.Invoke();
            };
            transform.BeginAnimation(TranslateTransform.YProperty, slide);
            banner.BeginAnimation(OpacityProperty, fade);
        }

        private bool _hasHistoryRows;

        private void ShowEmptyPage()
        {
            _hasHistoryRows = false;
            HistoryGrid.ItemsSource = null;
            _historyTable = null;
            _historyView = null;
            _showAllLines = null;
            _showAllRenderedCount = 0;
            _showAllAppending = false;
            ResetHistoryScroll();
            if (SearchEmptyPanel != null) SearchEmptyPanel.Visibility = Visibility.Collapsed;
            _totalPages = 1;
            _currentPage = 1;
            UpdateHistoryPager();
            SetEmptyStateVisible(true);

            // ★ 禁用重置按钮
            if (BtnReset != null) BtnReset.IsEnabled = false;
        }

        private static readonly Brush FiveStarRowBrush =
            new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FFF3B0"));

        private static readonly Brush FourStarRowBrush =
            new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E8D5F5"));

        private void LoadPage()
        {
            // 3.67：换池 / 翻页 / 搜索都会重新读数据，先把上一次的滚动位置清掉
            ResetHistoryScroll();

            LoadRealHeaders();

            if (!HistoryFiles.AnyExists(_currentPoolDir)) { ShowEmptyPage(); return; }

            int pageSize = _showAll ? BulkPageSize : PageSize;

            long total;
            try { total = HistoryFiles.CountTotalLines(_currentPoolDir); }
            catch { ShowEmptyPage(); return; }

            if (total <= 0) { ShowEmptyPage(); return; }

            _hasHistoryRows = true;
            SetEmptyStateVisible(false);

            // ★ 启用重置按钮
            if (BtnReset != null) BtnReset.IsEnabled = true;

            _totalPages = (int)Math.Max(1, (total + pageSize - 1) / pageSize);
            if (_currentPage > _totalPages) _currentPage = _totalPages;
            if (_currentPage < 1) _currentPage = 1;

            // 3.77.0-snapshot-19：一次只读取当前页相交的分片，不再把整份历史读进内存；
            // 其余分片按「非最后一个必定写满 10 000 行」估算，老版本的根目录文件仍精确计数。
            _showAllLines = null;
            _showAllRenderedCount = 0;
            _showAllAppending = false;

            // 数据量大、或当前页本身就很大（大批量显示每页 1 万条）时挂加载遮罩
            bool heavy = total > 2000 || pageSize > 500;
            if (heavy) ShowLoadingOverlay(true);

            int page = _currentPage;
            System.Threading.Tasks.Task.Run(() => HistoryFiles.ReadPageLines(_currentPoolDir, page, pageSize))
                .ContinueWith(task =>
                {
                    var pageLines = task.IsFaulted || task.IsCanceled
                        ? new List<string>()
                        : task.Result;

                    var parsed = ParseRows(pageLines);
                    try
                    {
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            try { RenderHistoryPage(parsed.Rows, parsed.MaxCols, heavy); }
                            catch { if (heavy) ShowLoadingOverlay(false); }
                        }));
                    }
                    catch { }
                });
        }

        /// <summary>把后台解析好的行渲染成表格（必须在 UI 线程执行）。</summary>
        private void RenderHistoryPage(List<Tuple<string, string, List<string>, string>> parsedRows, int maxDataCols, bool heavy)
        {
            // 进场动画还没播完：先缓存结果（遮罩保持显示），动画结束后再一次性填表
            if (_enterAnimating)
            {
                _pendingRender = (parsedRows, maxDataCols, heavy);
                return;
            }

            try
            {
                RenderHistoryPageCore(parsedRows, maxDataCols);
            }
            finally
            {
                if (heavy) ShowLoadingOverlay(false);
            }
        }

        private void RenderHistoryPageCore(List<Tuple<string, string, List<string>, string>> parsedRows, int maxDataCols)
        {
            DataTable dt = new DataTable();
            dt.Columns.Add(LocalizationService.Get("History.Table.Time"), typeof(string));
            dt.Columns.Add(LocalizationService.Get("History.Table.Type"), typeof(string));

            for (int i = 0; i < _poolHeaders.Count; i++)
            {
                if (i == _probIndex) continue;
                string colName = _poolHeaders[i];
                if (dt.Columns.Contains(colName)) colName = $"{colName}_{i}";
                dt.Columns.Add(colName, typeof(string));
            }

            int displayedHeaderCount = _poolHeaders.Count - (_probIndex >= 0 ? 1 : 0);
            for (int i = displayedHeaderCount; i < maxDataCols; i++)
                dt.Columns.Add(LocalizationService.Format("History.Table.ColumnFormat", i + 1), typeof(string));

            dt.Columns.Add(CategoryColumnName, typeof(string));

            foreach (var t in parsedRows)
            {
                DataRow dr = dt.NewRow();
                dr[0] = t.Item1;
                dr[1] = t.Item2;

                var fields = t.Item3;
                for (int i = 0; i < fields.Count; i++)
                {
                    int colIndex = 2 + i;
                    if (colIndex < dt.Columns.Count - 1)
                        dr[colIndex] = fields[i];
                }

                dr[CategoryColumnName] = t.Item4 ?? "";
                dt.Rows.Add(dr);
            }

            BuildHistoryColumns(dt);
            HistoryGrid.ItemsSource = dt.DefaultView;
            _historyTable = dt;
            _historyView = dt.DefaultView;
            // 重新建表后排序状态会丢失，搜索范围也回到「全部列」
            _searchColumn = null;
            ApplyHistorySearch();
            UpdateHistoryPager();

            // 3.67：新数据排好版后再摆一次滚动条 —— 先滚回顶部，再按真实高度重算，
            // 避免沿用上一次的偏移 / 比例（进入页面时表现为滚动条位置不对）。
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    if (_gridScroll == null) AttachGridScrollBar();
                    if (_gridScroll != null) _gridScroll.ScrollToVerticalOffset(0);
                    if (HistoryScrollBar != null) HistoryScrollBar.Value = 0;
                    UpdateGridScrollBar();
                }
                catch { }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        /// <summary>显示/隐藏 Win10 转圈加载层。</summary>
        private void ShowLoadingOverlay(bool show)
        {
            try
            {
                if (LoadingOverlay != null)
                    LoadingOverlay.Visibility = show ? Visibility.Visible : Visibility.Collapsed;

                if (HistorySpinner == null) return;
                if (show)
                {
                    // 圆点按控件尺寸放大（原来是 1px 半径，放在 64px 框里几乎看不见）

                    // 颜色跟主题走，不再固定蓝色

                    HistorySpinner.Start();
                }
                else
                {
                    HistorySpinner.Stop();
                }
            }
            catch { }
        }

        /// <summary>把历史文本行解析成表格行（纯计算，可安全放到后台线程）。</summary>
        private (List<Tuple<string, string, List<string>, string>> Rows, int MaxCols) ParseRows(List<string> lines)
        {
            var rows = new List<Tuple<string, string, List<string>, string>>();
            int maxCols = 0;

            foreach (var line in lines)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;

                string time = "";
                string type = "";
                var fieldParts = new List<string>();

                if (line.Contains("|"))
                {
                    var pipeParts = line.Split('|').ToList();

                    if (pipeParts.Count > 0 && DateTime.TryParse(pipeParts[0], out _))
                    {
                        time = pipeParts[0];
                        pipeParts.RemoveAt(0);
                    }

                    if (pipeParts.Count > 0 && pipeParts[0].Contains("抽取"))
                    {
                        type = pipeParts[0];
                        pipeParts.RemoveAt(0);
                    }

                    foreach (var p in pipeParts)
                        fieldParts.AddRange(p.Split(new[] { '\t' }, StringSplitOptions.RemoveEmptyEntries));
                }
                else
                {
                    fieldParts.AddRange(line.Split(new[] { '\t' }, StringSplitOptions.RemoveEmptyEntries));
                }

                string category = "";
                if (_catIndex >= 0 && _catIndex < fieldParts.Count)
                    category = (fieldParts[_catIndex] ?? "").Trim();

                if (_probIndex >= 0 && _probIndex < fieldParts.Count)
                    fieldParts.RemoveAt(_probIndex);

                maxCols = Math.Max(maxCols, fieldParts.Count);
                rows.Add(Tuple.Create(time, type, fieldParts, category));
            }

            return (rows, maxCols);
        }

        private void BuildHistoryColumns(DataTable dt)
        {
            try
            {
                // 列名集合没变时直接复用现有列，翻页就不会因重建列而闪一下
                string signature = string.Join("|", dt.Columns.Cast<DataColumn>().Select(c => c.ColumnName));
                if (signature == _historyColumnSignature && HistoryGrid.Columns.Count > 0) return;
                _historyColumnSignature = signature;

                HistoryGrid.Columns.Clear();
                foreach (DataColumn col in dt.Columns)
                {
                    // 内部用于高亮/搜索的分类列不单独显示
                    if (string.Equals(col.ColumnName, CategoryColumnName, StringComparison.Ordinal)) continue;

                    HistoryGrid.Columns.Add(new DataGridTextColumn
                    {
                        Header = col.ColumnName,
                        Binding = new System.Windows.Data.Binding("[" + col.ColumnName + "]"),
                        IsReadOnly = true,
                        SortMemberPath = col.ColumnName
                    });
                }
            }
            catch { }
        }

        private void SearchHistory_SearchChanged(string text)
        {
            _historySearchText = text ?? "";
            ApplyHistorySearch();
        }

        /// <summary>
        /// 点击表头排序：记录当前列，关键词只在这一列里搜索（再次点击同一列表头仍保持该列）。
        /// </summary>
        private void HistoryGrid_Sorting(object sender, DataGridSortingEventArgs e)
        {
            try
            {
                string column = e.Column?.SortMemberPath;
                if (string.IsNullOrWhiteSpace(column) && e.Column?.Header is string header) column = header;
                if (string.IsNullOrWhiteSpace(column)) return;

                _searchColumn = column;
                // 排序由 DataGrid 默认处理，等它排序完再按新范围过滤
                Dispatcher.BeginInvoke(new Action(ApplyHistorySearch),
                    System.Windows.Threading.DispatcherPriority.Background);
            }
            catch { }
        }

        /// <summary>取消「仅搜索某一列」并清掉排序箭头。</summary>
        private void ClearSearchColumnScope()
        {
            _searchColumn = null;

            // DataView 的排序是字符串 Sort，置空即取消排序
            try { if (_historyView != null) _historyView.Sort = ""; } catch { }
            try
            {
                if (HistoryGrid?.Columns != null)
                {
                    foreach (var column in HistoryGrid.Columns) column.SortDirection = null;
                }
            }
            catch { }

            ApplyHistorySearch();
        }

        private void SearchHistory_MouseEnter(object sender, MouseEventArgs e) => ShowSearchHint(e.GetPosition(this));

        private void SearchHistory_MouseMove(object sender, MouseEventArgs e) => ShowSearchHint(e.GetPosition(this));

        private void SearchHistory_MouseLeave(object sender, MouseEventArgs e) => HideSearchHint();

        private void EnsureSearchHint()
        {
            if (_searchHint != null) return;
            _searchHint = new HintBubble(this, LocalizationService.Get("History.SearchHint"));
        }

        /// <summary>提示气泡始终跟随鼠标，并保证不越出页面边界。</summary>
        private void ShowSearchHint(Point pos)
        {
            try
            {
                if (IsVisible == false) return;
                EnsureSearchHint();
                _searchHint?.Show(pos);
            }
            catch { }
        }

        private void HideSearchHint()
        {
            try { _searchHint?.Hide(); } catch { }
        }

        private void ApplyHistorySearch()
        {
            if (SearchEmptyPanel == null) return;
            if (_historyView == null)
            {
                SearchEmptyPanel.Visibility = Visibility.Collapsed;
                return;
            }

            string query = (_historySearchText ?? "").Trim();
            if (query.Length == 0)
            {
                try { _historyView.RowFilter = ""; } catch { }
                SearchEmptyPanel.Visibility = Visibility.Collapsed;
                return;
            }

            string escaped = query.Replace("'", "''")
                                  .Replace("[", "[[]")
                                  .Replace("%", "[%]")
                                  .Replace("_", "[_]");
            var stringColumns = _historyTable == null
                ? new List<DataColumn>()
                : _historyTable.Columns.Cast<DataColumn>()
                    .Where(c => c.DataType == typeof(string)).ToList();

            if (stringColumns.Count == 0)
            {
                SearchEmptyPanel.Visibility = Visibility.Collapsed;
                return;
            }

            // 点击过表头后只在该列搜索；该列不存在时退回搜索全部列
            List<DataColumn> targetColumns = stringColumns;
            if (!string.IsNullOrEmpty(_searchColumn))
            {
                var only = stringColumns.FirstOrDefault(c =>
                    string.Equals(c.ColumnName, _searchColumn, StringComparison.Ordinal));
                if (only != null) targetColumns = new List<DataColumn> { only };
            }

            string filter = string.Join(" OR ", targetColumns.Select(c =>
            {
                string name = c.ColumnName.Replace("]", "]]");
                return $"[{name}] LIKE '%{escaped}%'";
            }));

            try
            {
                _historyView.RowFilter = filter;
                SearchEmptyPanel.Visibility = _historyView.Count == 0
                    ? Visibility.Visible : Visibility.Collapsed;
            }
            catch
            {
                try { _historyView.RowFilter = ""; } catch { }
                SearchEmptyPanel.Visibility = Visibility.Collapsed;
            }
        }

        private void HistoryGrid_LoadingRow(object sender, DataGridRowEventArgs e)
        {
            try
            {
                var rowView = e.Row.Item as DataRowView;
                string category = "";
                if (rowView != null && rowView.DataView.Table.Columns.Contains(CategoryColumnName))
                    category = rowView[CategoryColumnName]?.ToString() ?? "";

                if (_highlight != null && _highlight.Enabled)
                {
                    var brush = _highlight.GetBrushByCategory(category);
                    if (brush != null) e.Row.Foreground = brush;
                    else try { e.Row.ClearValue(DataGridRow.ForegroundProperty); } catch { }
                }
                else
                {
                    try { e.Row.ClearValue(DataGridRow.ForegroundProperty); } catch { }
                }

                if (_enableStarColor && !string.IsNullOrEmpty(category))
                {
                    int starCount = 0;
                    foreach (char c in category) if (c == '★' || c == '⭐') starCount++;

                    if (starCount == 5)
                        e.Row.Background = FiveStarRowBrush;
                    else if (starCount == 4)
                        e.Row.Background = FourStarRowBrush;
                    else
                        e.Row.Background = null;
                }
                else
                {
                    e.Row.Background = null;
                }
            }
            catch
            {
                e.Row.Background = null;
                try { e.Row.ClearValue(DataGridRow.ForegroundProperty); } catch { }
            }
        }

        private void UpdateHistoryPager()
        {
            try
            {
                if (TxtPageInput != null)
                {
                    TxtPageInput.Text = _currentPage.ToString();
                    int digits = Math.Max(1, _totalPages.ToString("N0").Length);
                    TxtPageInput.Width = Math.Max(52, 14 + digits * 9);
                    TxtPageInput.IsEnabled = _totalPages > 1;
                }
                if (TxtPageTotal != null)
                    TxtPageTotal.Text = LocalizationService.Format("DrawResult.PageTotalFormat", _totalPages);
                if (BtnPrevPage != null) BtnPrevPage.IsEnabled = _currentPage > 1;
                if (BtnNextPage != null) BtnNextPage.IsEnabled = _currentPage < _totalPages;
            }
            catch { }
        }

        private void TxtPageInput_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;

            int page;
            if (!PagerInput.TryParse(TxtPageInput.Text, _totalPages, out page))
            {
                ShowInvalidPageWarning();
                TxtPageInput.Text = _currentPage.ToString();
                return;
            }

            if (page == _currentPage)
            {
                TxtPageInput.Text = _currentPage.ToString();
                return;
            }

            _currentPage = page;
            LoadPage();
        }

        private void ShowInvalidPageWarning()
        {
            try
            {
                ToastNotification.ShowWarning(Window.GetWindow(this),
                    LocalizationService.Format("Pager.InvalidPageFormat", _totalPages));
            }
            catch { }
        }

        private void TxtPageInput_GotFocus(object sender, RoutedEventArgs e)
        {
            try { TxtPageInput?.SelectAll(); } catch { }
        }

        private void TxtPageInput_LostFocus(object sender, RoutedEventArgs e)
        {
            try { if (TxtPageInput != null) TxtPageInput.Text = _currentPage.ToString(); } catch { }
        }

        public void GoToNextPage()
        {
            if (_currentPage < _totalPages) { _currentPage++; LoadPage(); }
        }

        public void GoToPrevPage()
        {
            if (_currentPage > 1) { _currentPage--; LoadPage(); }
        }

        private void PrevPage_Click(object sender, RoutedEventArgs e)
        {
            if (_currentPage > 1) { _currentPage--; LoadPage(); }
        }

        private void NextPage_Click(object sender, RoutedEventArgs e)
        {
            if (_currentPage < _totalPages) { _currentPage++; LoadPage(); }
        }

        private bool HasActiveGachaStrategy()
        {
            try
            {
                if (string.IsNullOrEmpty(_currentPoolDir)) return false;
                string file = Path.Combine(_currentPoolDir, "gacha_settings.ini");
                if (!File.Exists(file)) return false;
                var s = GachaSettings.LoadSettingsFromFile(file);
                return s != null && s.Enabled;
            }
            catch { return false; }
        }

        /// <summary>按页查看 / 全部显示 切换（状态保存在 settings.ini）。</summary>
        private void BtnViewMode_Click(object sender, RoutedEventArgs e)
        {
            _showAll = !_showAll;
            try { IniHelper.WriteBool("UI", "HistoryShowAll", _showAll, App.SettingsFile); } catch { }
            UpdateViewModeButton();
            _currentPage = 1;
            LoadPage();
        }

        private void UpdateReportButtonVisibility()
        {
            try
            {
                if (BtnHistoryReport != null)
                    BtnHistoryReport.Visibility = App.IsGachaReportVisible ? Visibility.Visible : Visibility.Collapsed;
            }
            catch { }
        }
        private void UpdateViewModeButton()
        {
            try
            {
                // 按钮显示的是「点一下会切换到的模式」，而不是当前模式
                if (TxtViewMode != null) TxtViewMode.Text = _showAll ? LocalizationService.Get("History.ViewMode.Page") : LocalizationService.Get("History.ViewMode.Bulk");
                if (TxtViewModeIcon != null) TxtViewModeIcon.Text = _showAll ? "\uE7C3" : "\uE8FD";

                // 3.77.0-snapshot-19：两种模式都是分页显示，翻页条常驻
                if (PagerPanel != null) PagerPanel.Visibility = Visibility.Visible;
            }
            catch { }
        }

        private void BtnHistoryReport_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (string.IsNullOrEmpty(_currentPoolDir)) return;

                App.LastSelectedPoolDir = _currentPoolDir;
                App.GachaReportReturnPage = "History";
                App.SaveSettings();

                MessageBus.Publish(new AppMessages.NavigateTo("GachaReport"));
            }
            catch { }
        }
        private ScrollViewer _gridScroll;
        private bool _syncingScrollBar;

        private static void CollectScrollViewers(DependencyObject root, List<ScrollViewer> list)
        {
            if (root == null) return;
            if (root is ScrollViewer sv) list.Add(sv);

            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
                CollectScrollViewers(VisualTreeHelper.GetChild(root, i), list);
        }

        private static DataGridColumnHeadersPresenter FindHeadersPresenter(DependencyObject root)
        {
            if (root == null) return null;
            if (root is DataGridColumnHeadersPresenter p) return p;

            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var found = FindHeadersPresenter(VisualTreeHelper.GetChild(root, i));
                if (found != null) return found;
            }
            return null;
        }
        /// <summary>把外层滚动条与 DataGrid 内部滚动区同步（轨道贯穿表头）。</summary>
        private void AttachGridScrollBar()
        {
            try
            {
                var all = new List<ScrollViewer>();
                CollectScrollViewers(HistoryGrid, all);

                var sv = all.OrderByDescending(x => x.ExtentHeight).FirstOrDefault();
                if (sv == null && all.Count > 0) sv = all[0];
                if (ReferenceEquals(sv, _gridScroll)) { UpdateGridScrollBar(); return; }

                if (_gridScroll != null) _gridScroll.ScrollChanged -= GridScroll_ScrollChanged;

                _gridScroll = sv;
                if (_gridScroll != null) _gridScroll.ScrollChanged += GridScroll_ScrollChanged;

                UpdateGridScrollBar();
            }
            catch { }
        }

        private void GridScroll_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            UpdateGridScrollBar();

            // 3.60：全部显示 + 低性能模式，滚到接近底部时自动补下一批
            if (e.VerticalChange != 0 || e.ExtentHeightChange != 0) TryAppendShowAllBatch();
        }

        /// <summary>全部显示 + 低性能模式：把下一批原始行解析后追加到当前表格。</summary>
        private void TryAppendShowAllBatch()
        {
            try
            {
                if (_showAllAppending || !CanAppendShowAll || _gridScroll == null) return;
                if (_historyTable == null) return;

                // 还没滚动（刚渲染完、或数据不足一屏）时不加载，避免首屏就把下一批也补齐
                if (_gridScroll.VerticalOffset <= 1 || _gridScroll.ViewportHeight <= 1) return;

                // 离底部还有一屏多就不加载，避免边滚边解析
                double remaining = _gridScroll.ExtentHeight
                                   - (_gridScroll.VerticalOffset + _gridScroll.ViewportHeight);
                if (remaining > Math.Max(400, _gridScroll.ViewportHeight * 1.5)) return;

                int take = Math.Min(ShowAllBatchSize, _showAllLines.Count - _showAllRenderedCount);
                if (take <= 0) return;

                _showAllAppending = true;
                var batch = _showAllLines.Skip(_showAllRenderedCount).Take(take).ToList();
                _showAllRenderedCount += take;

                System.Threading.Tasks.Task.Run(() => ParseRows(batch))
                    .ContinueWith(task =>
                    {
                        try
                        {
                            var parsed = task.IsFaulted
                                ? (Rows: new List<Tuple<string, string, List<string>, string>>(), MaxCols: 0)
                                : task.Result;

                            Dispatcher.BeginInvoke(new Action(() =>
                            {
                                try { AppendHistoryRows(parsed.Rows); }
                                finally { _showAllAppending = false; }
                            }));
                        }
                        catch { _showAllAppending = false; }
                    });
            }
            catch { _showAllAppending = false; }
        }

        /// <summary>把一批解析结果追加到已有表格（列沿用第一次建好的）。</summary>
        private void AppendHistoryRows(List<Tuple<string, string, List<string>, string>> parsedRows)
        {
            try
            {
                if (_historyTable == null || parsedRows == null || parsedRows.Count == 0) return;

                int lastColumn = _historyTable.Columns.Count - 1;   // 分类列
                foreach (var t in parsedRows)
                {
                    DataRow dr = _historyTable.NewRow();
                    if (_historyTable.Columns.Count > 0) dr[0] = t.Item1;
                    if (_historyTable.Columns.Count > 1) dr[1] = t.Item2;

                    var fields = t.Item3;
                    for (int i = 0; i < fields.Count; i++)
                    {
                        int colIndex = 2 + i;
                        if (colIndex < lastColumn) dr[colIndex] = fields[i];
                    }

                    if (_historyTable.Columns.Contains(CategoryColumnName))
                        dr[CategoryColumnName] = t.Item4 ?? "";
                    _historyTable.Rows.Add(dr);
                }

                // 追加后重新套用搜索条件（RowFilter 会作用到新行）
                ApplyHistorySearch();
            }
            catch (Exception ex)
            {
                RuntimeLog.Error(ex, "追加历史记录行失败");
            }
        }

        private void UpdateGridScrollBar()
        {
            try
            {
                if (HistoryScrollBar == null) return;

                if (_gridScroll == null)
                {
                    HistoryScrollBar.Visibility = Visibility.Collapsed;
                    return;
                }

                double max = Math.Max(0, _gridScroll.ScrollableHeight);
                if (max <= 0) max = Math.Max(0, _gridScroll.ExtentHeight - _gridScroll.ViewportHeight);
                HistoryScrollBar.Minimum = 0;
                HistoryScrollBar.Maximum = max;
                HistoryScrollBar.ViewportSize = Math.Max(1, _gridScroll.ViewportHeight);
                HistoryScrollBar.LargeChange = Math.Max(1, _gridScroll.ViewportHeight * 0.9);
                HistoryScrollBar.SmallChange = 32;

                if (Math.Abs(HistoryScrollBar.Value - _gridScroll.VerticalOffset) > 0.5)
                    HistoryScrollBar.Value = _gridScroll.VerticalOffset;

                HistoryScrollBar.Visibility = max > 1 ? Visibility.Visible : Visibility.Collapsed;
            }
            catch { }
        }

        private void HistoryScrollBar_Scroll(object sender, System.Windows.Controls.Primitives.ScrollEventArgs e)
        {
            try
            {
                if (_gridScroll == null || _syncingScrollBar) return;
                _syncingScrollBar = true;
                _gridScroll.ScrollToVerticalOffset(HistoryScrollBar.Value);
            }
            catch { }
            finally { _syncingScrollBar = false; }
        }
        private void BtnReset_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_currentPoolDir)) return;

            bool isAdvanced = HasActiveGachaStrategy();

            string message = isAdvanced
                ? LocalizationService.Get("History.ClearConfirmAdvanced")
                : LocalizationService.Get("History.ClearConfirm");

            if (CustomMessageBox.Show(Window.GetWindow(this), message,
                    LocalizationService.Get("History.ClearTitle"), MessageBoxButton.YesNo, MessageBoxImage.Question, yesText: LocalizationService.Get("History.ClearYes"), yesIcon: "\uE74D", noIcon: "\uE711") != MessageBoxResult.Yes)
                return;

            // 3.77.0-snapshot-17：清空时删除全部分片（History\history1.txt / history2.txt …）
            foreach (string shard in HistoryFiles.EnumerateShards(_currentPoolDir))
            {
                try { if (File.Exists(shard)) File.Delete(shard); } catch { }
            }
            HistoryFiles.InvalidateCache();

            if (isAdvanced)
            {
                string gachaStateFile = Path.Combine(_currentPoolDir, "gacha_state.ini");
                if (File.Exists(gachaStateFile)) File.Delete(gachaStateFile);
            }

            RuntimeLog.Info($"已清空历史记录：卡池={_currentPoolDir}，高级规则={isAdvanced}");
            _currentPage = 1;
            LoadPage();
        }
    }
}
