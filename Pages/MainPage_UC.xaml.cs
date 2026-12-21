using Microsoft.Win32;
using RandomDrawer.Messaging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace RandomDrawer
{
    public partial class MainPage_UC : UserControl, IPageAnimation, IHandleEscape, IDrawButtonsHost
    {
        public static readonly DependencyProperty IsSelectedProperty = DependencyProperty.RegisterAttached(
            "IsSelected", typeof(bool), typeof(MainPage_UC),
            new PropertyMetadata(false, OnIsSelectedChanged));

        private static void OnIsSelectedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is Button btn && e.NewValue is bool selected) ApplyCardSelection(btn, selected);
        }

        public static void SetIsSelected(UIElement element, bool value) => element.SetValue(IsSelectedProperty, value);
        public static bool GetIsSelected(UIElement element) => (bool)element.GetValue(IsSelectedProperty);

        private static readonly HashSet<string> VideoExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".avi", ".mkv", ".mov", ".wmv", ".m4v", ".webm", ".flv", ".mpg", ".mpeg" };

        private static readonly HashSet<string> ImageExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".tiff", ".tif", ".ico", ".jfif" };

        private DrawEngine Engine
        {
            get
            {
                if (DrawSession.Current == null) DrawSession.Current = new DrawSession();
                return DrawSession.Current.Engine;
            }
        }

        private List<PoolInfo> _allPools = new List<PoolInfo>();
        private int _currentPoolIndex = -1;
        private bool _showReportButton;
        private bool _initialized = false;
        /// <summary>3.82.1-Snapshot-2：切池保存防抖（连续切换只写一次配置文件）。</summary>
        private DispatcherTimer _saveSettingsTimer;

        // ---- 3.82.1-Snapshot-4：启动遮罩就绪信号（主界面聚合后通知 MainWindow）----
        private bool _startupScanApplied;
        private bool _startupCoverReady;
        private bool _startupReadyNotified;

        private DispatcherTimer _gifTimer;
        private GifBitmapDecoder _gifDecoder;
        private int _gifFrameIndex;
        /// <summary>3.37：当前 GIF 的路径与离开时的帧号 —— 返回主界面时从原帧继续，不跳回第 0 帧。</summary>
        private string _gifCurrentPath = "";
        private int _gifResumeIndex;

        private Storyboard _syncStoryboard;
        private Storyboard _videoLoadingStoryboard;
        private DispatcherTimer _videoLoadTimeoutTimer;
        private static readonly TimeSpan VideoLoadTimeout = TimeSpan.FromSeconds(8);

        private bool _firstVideoLoaded = false;
        // 3.82.1-Snapshot-3（阶段 D / B2）：封面视频层抽象。
        // GPU 模式用 MediaPlayer + VideoDrawing（背景复用同一个 Player，画面绝对同步）；兜底模式仍是 MediaElement。
        private CoverVideoLayer _layerA;
        private CoverVideoLayer _layerB;
        private CoverVideoLayer _activeVideo;
        private CoverVideoLayer _bufferVideo;
        private MediaPlayer _videoPreloader;

        /// <summary>3.59：当前封面视频是否带声音（只在状态变化时通知主窗口）。</summary>
        private bool _coverAudioState = false;


        private string _lastLoadedCoverPath = "";

        // 批注层缓存（路径 + 修改时间），避免每次切卡池都重新解码
        private string _lastOverlayPath = "";
        private long _lastOverlayTicks = -1;

        // 主界面「调整封面」→ 封面编辑页：记住是哪个卡池发起的
        private string _coverEditorPoolDir = "";
        private PoolWriteAccess? _coverEditorAccess = null;

        // 视频 / GIF 封面的实时模糊背景（3.32：GPU BlurEffect + 每帧更新画面）
        private DispatcherTimer _bgBlurTimer;
        private GifBitmapDecoder _bgBlurGif;
        private int _bgBlurGifIndex;
        /// <summary>3.36：背景 GIF 是否直接共用封面的解码器（共用帧号 → 画面完全同步）。</summary>
        private bool _bgBlurSharesCoverGif;
        private MediaPlayer _bgBlurPlayer;
        private bool _bgBlurApplied;
        /// <summary>3.40.1：背景播放器刚打开时过滤黑帧，避免切换卡池的一瞬间背景变黑。</summary>
        private DateTime _bgBlurPlayerOpenedUtc = DateTime.MinValue;
        private BlurEffect _bgBlurEffect;
        private bool _bgBlurRenderingHooked;
        /// <summary>当前实时模糊背景的封面路径：同一封面只改模糊强度时不要重启播放器。</summary>
        private string _bgBlurSourcePath = "";

        // ---- 3.82.1：视频背景从「每帧抓帧」改为 GPU 合成（VideoDrawing + DrawingImage）----
        /// <summary>背景 DrawingImage：内部 VideoDrawing 指向背景 MediaPlayer，逐帧由 GPU 合成。</summary>
        private DrawingImage _bgBlurDrawingImage;
        private VideoDrawing _bgBlurVideoDrawing;
        /// <summary>当前背景是否走 GPU 合成；false 表示 30fps 抓帧兜底（低配 / 远程桌面 / 回退开关）。</summary>
        private bool _bgBlurGpuComposite;
        private DispatcherTimer _bgBlurSyncTimer;
        private DateTime _lastBlurSyncUtc = DateTime.MinValue;
        private DateTime _lastCpuBlurFrameUtc = DateTime.MinValue;
        private const double BlurSyncToleranceMs = 120;
        private const double BlurSyncIntervalMs = 2000;

        /// <summary>3.82.1：视频封面还没出画面时先挂起背景，等画面就绪再启动（错峰，避免两条解码管线同时初始化）。</summary>
        private string _pendingRealtimeBlurCover = "";
        private DispatcherTimer _pendingBlurFallbackTimer;

        /// <summary>3.82.1：当前封面视频已经出过画面的文件路径（用于判断「视频已经在播」）。</summary>
        private string _videoOpenedPath = "";

        private bool _isAnimating = false;
        private bool _uiHidden = false;

        private bool _drawButtonsVisible = true;
        private bool _shouldShowAnimationCheckbox = false;
        private bool _statsAdvancedActive;
        /// <summary>3.76：当前高级卡池是否为「蔚蓝档案（新）」——简洁面板要显示五行统计。</summary>
        private bool _statsBANew;
        /// <summary>3.76：蔚蓝档案（新）在「抽取详情」面板里的五行文字。</summary>
        private string[] _statsBANewLines;

        private static readonly TimeSpan BtnShowYDuration = TimeSpan.FromMilliseconds(280);
        private static readonly TimeSpan BtnShowOpacityDuration = TimeSpan.FromMilliseconds(220);
        private static readonly TimeSpan BtnHideDuration = TimeSpan.FromMilliseconds(200);
        private const double BtnHiddenY = 40;

        /// <summary>封面图解码宽度：显示区远小于 1600 px，按这个尺寸解码可以少占一个数量级的内存。</summary>
        /// <remarks>低性能模式再降到 1200 px，切卡池时的解码耗时和内存都更低。</remarks>
        private static int CoverDecodePixelWidth => App.LowEndMode ? 1200 : 1600;

        private Action<AppMessages.PageActivated> _onPageActivated;
        private Action<AppMessages.PoolListChanged> _onPoolListChanged;
        private Action<AppMessages.PersonalizationFinished> _onPersonalizationFinished;
        private Action<AppMessages.UiOptionsChanged> _onUiOptionsChanged;
        private Action<AppMessages.CoverEditorFinished> _onCoverEditorFinished;
        private Action<AppMessages.LolChanged> _onLolChanged;

        private LolController _lolController;
        private HintBubble _surrenderHint;
        private bool _subscribed = false;
        private bool _themeHooked;

        /// <summary>3.82.1-Snapshot-6：高级池（蔚蓝档案）历史统计缓存。历史分片可达上百 MB，
        /// 每次切池全量扫描要近 1 秒，表现为「点一下卡住」。</summary>
        private sealed class DrawStatsCache
        {
            public string Sig;
            public int Total;
            public int Three;
            public int Up;
        }

        private readonly Dictionary<string, DrawStatsCache> _drawStatsCache =
            new Dictionary<string, DrawStatsCache>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _drawStatsScanning =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>3.61：主题切换后底部底衬颜色要立刻跟着变（浅色半透明白 / 深色灰）。</summary>
        private void HookThemeChanged()
        {
            if (_themeHooked) return;
            _themeHooked = true;
            try { ThemeManager.ThemeChanged += OnThemeChanged; } catch { }
        }

        private void UnhookThemeChanged()
        {
            if (!_themeHooked) return;
            _themeHooked = false;
            try { ThemeManager.ThemeChanged -= OnThemeChanged; } catch { }
        }

        private void OnThemeChanged(object sender, EventArgs e)
        {
            try { UpdateStatusTextContrast(); } catch { }
        }

        private PersonalizationSettings _currentPersonalization = new PersonalizationSettings();

        /// <summary>
        /// 3.82.1-Snapshot-3（阶段 D / B2）：封面视频层。
        /// GPU 模式：MediaPlayer + VideoDrawing + DrawingImage 渲染到 Image，背景直接复用同一个 Player（画面绝对同步）；
        /// 兜底模式：原来的 MediaElement（低配 / 远程桌面 / 显卡等级不足）。
        /// </summary>
        private sealed class CoverVideoLayer
        {
            private readonly MainPage_UC _owner;
            private readonly MediaElement _legacy;
            private readonly Image _host;
            private Uri _currentUri;

            public CoverVideoLayer(MainPage_UC owner, MediaElement legacy, Image host, bool useGpu)
            {
                _owner = owner;
                _legacy = legacy;
                _host = host;
                IsGpu = useGpu && legacy != null && host != null;

                if (!IsGpu) return;

                Player = new MediaPlayer { Volume = 1, IsMuted = true };
                Player.MediaOpened += (s, e) =>
                {
                    try { ApplyNaturalSize(); _owner.OnCoverVideoOpened(this); } catch { }
                };
                Player.MediaEnded += (s, e) => { try { _owner.OnCoverVideoEnded(this); } catch { } };
                Player.MediaFailed += (s, e) => { try { _owner.OnCoverVideoFailed(this); } catch { } };

                Drawing = new VideoDrawing { Player = Player, Rect = new Rect(0, 0, 1, 1) };
                var group = new DrawingGroup();
                group.Children.Add(Drawing);
                DrawingImage = new DrawingImage(group);
                // 不要 Freeze：DrawingImage / VideoDrawing 必须保持可变，MediaPlayer 才能逐帧刷新
                _host.Source = DrawingImage;
            }

            public bool IsGpu { get; }
            public MediaPlayer Player { get; }
            public VideoDrawing Drawing { get; }
            public DrawingImage DrawingImage { get; }

            /// <summary>圆角裁剪 / 诊断日志用的承载元素。</summary>
            public FrameworkElement ContentElement => IsGpu ? (FrameworkElement)_host : _legacy;

            public Uri Source
            {
                get => IsGpu ? _currentUri : _legacy?.Source;
                set => SetSource(value);
            }

            public Visibility Visibility
            {
                get => IsGpu ? _host.Visibility : (_legacy?.Visibility ?? Visibility.Collapsed);
                set
                {
                    if (IsGpu) _host.Visibility = value;
                    else if (_legacy != null) _legacy.Visibility = value;
                }
            }

            public double Opacity
            {
                get => IsGpu ? _host.Opacity : (_legacy?.Opacity ?? 0);
                set
                {
                    if (IsGpu) _host.Opacity = value;
                    else if (_legacy != null) _legacy.Opacity = value;
                }
            }

            public Geometry Clip
            {
                get => IsGpu ? _host.Clip : _legacy?.Clip;
                set
                {
                    if (IsGpu) _host.Clip = value;
                    else if (_legacy != null) _legacy.Clip = value;
                }
            }

            public TimeSpan Position
            {
                get => IsGpu ? (Player?.Position ?? TimeSpan.Zero) : (_legacy?.Position ?? TimeSpan.Zero);
                set
                {
                    if (IsGpu) { try { if (Player != null) Player.Position = value; } catch { } }
                    else if (_legacy != null) _legacy.Position = value;
                }
            }

            public bool IsMuted
            {
                get => IsGpu ? (Player?.IsMuted ?? true) : (_legacy?.IsMuted ?? true);
                set
                {
                    if (IsGpu) { if (Player != null) Player.IsMuted = value; }
                    else if (_legacy != null) _legacy.IsMuted = value;
                }
            }

            public int NaturalVideoWidth => IsGpu ? (Player?.NaturalVideoWidth ?? 0) : (_legacy?.NaturalVideoWidth ?? 0);
            public int NaturalVideoHeight => IsGpu ? (Player?.NaturalVideoHeight ?? 0) : (_legacy?.NaturalVideoHeight ?? 0);
            public bool HasAudio => IsGpu ? (Player?.HasAudio ?? false) : (_legacy?.HasAudio ?? false);

            public void Play()
            {
                if (IsGpu) { try { Player?.Play(); } catch { } }
                else { try { _legacy?.Play(); } catch { } }
            }

            public void Pause()
            {
                if (IsGpu) { try { Player?.Pause(); } catch { } }
                else { try { _legacy?.Pause(); } catch { } }
            }

            public void Stop()
            {
                if (IsGpu) { try { Player?.Stop(); } catch { } }
                else { try { _legacy?.Stop(); } catch { } }
            }

            private void SetSource(Uri uri)
            {
                _currentUri = uri;

                if (!IsGpu)
                {
                    if (_legacy != null) _legacy.Source = uri;
                    return;
                }

                try { Player.Stop(); } catch { }

                if (uri == null)
                {
                    try { Player.Close(); } catch { }
                    Drawing.Rect = new Rect(0, 0, 1, 1);
                    return;
                }

                Drawing.Rect = new Rect(0, 0, 1, 1);
                try { Player.Open(uri); }
                catch { try { _owner.OnCoverVideoFailed(this); } catch { } }
            }

            private void ApplyNaturalSize()
            {
                int w = Player.NaturalVideoWidth, h = Player.NaturalVideoHeight;
                if (w > 0 && h > 0)
                    Drawing.Rect = new Rect(0, 0, w, h);
            }
        }

        public MainPage_UC()
        {
            InitializeComponent();
            // 3.82.1-Snapshot-3：GPU 可用时封面也改用 MediaPlayer + VideoDrawing（背景可直接复用同一 Player）
            bool gpuCover = CanUseGpuBlurComposite();
            _layerA = new CoverVideoLayer(this, DisplayVideoA, DisplayVideoAGpu, gpuCover);
            _layerB = new CoverVideoLayer(this, DisplayVideoB, DisplayVideoBGpu, gpuCover);
            _activeVideo = _layerA;
            _bufferVideo = _layerB;

            _onPageActivated = OnPageActivated;
            _onPoolListChanged = OnPoolListChanged;
            _onPersonalizationFinished = OnPersonalizationFinished;
            _onUiOptionsChanged = OnUiOptionsChanged;
            _onCoverEditorFinished = OnCoverEditorFinished;
            _onLolChanged = OnLolChanged;

            Loaded += MainPage_UC_Loaded;
            Unloaded += MainPage_UC_Unloaded;

            // 窗口大小变化时封面显示矩形也会变，圆角裁剪与默认封面名称字号要跟着重算
            try
            {
                CoverVisualHost.SizeChanged += (s, e) =>
                {
                    ApplyCoverRounding();
                    UpdateDefaultCoverNameStyle();
                };
            }
            catch { }
        }

        /// <summary>3.64：当前是「简洁」布局还是「详细」布局。</summary>
        private bool IsCompactLayout => App.MainPageLayout == App.MainPageLayoutKind.Compact;

        /// <summary>3.64：两套底部布局的可见性（布局切换 / 卡池变化 / 入场动画时调用）。
        /// 3.65：抽取过程中按钮收起时用 Hidden（保留占位），避免底部布局高度变化导致跳动；
        /// 只有「这套布局本身不用 / 这块内容本来就没有」才用 Collapsed。
        /// 3.68：简洁布局下「查看抽取报告」收进面板，原位换成「不重复抽取」开关。</summary>
        private void ApplyBottomChromeVisibility()
        {
            try
            {
                ApplyBottomPanelMetrics();

                bool compact = IsCompactLayout;
                bool show = _drawButtonsVisible;
                bool hasPool = _currentPoolIndex >= 0 && _currentPoolIndex < _allPools.Count;

                if (StatusHost != null)
                    StatusHost.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
                if (CompactStatsHost != null)
                    CompactStatsHost.Visibility = compact
                        ? (show ? Visibility.Visible : Visibility.Hidden)
                        : Visibility.Collapsed;

                if (AnimRow != null)
                    AnimRow.Visibility = _shouldShowAnimationCheckbox
                        ? (show ? Visibility.Visible : Visibility.Hidden)
                        : Visibility.Collapsed;

                if (BtnViewReport != null)
                    BtnViewReport.Visibility = (!compact && _showReportButton)
                        ? (show ? Visibility.Visible : Visibility.Hidden)
                        : Visibility.Collapsed;

                if (NoRepeatRow != null)
                    NoRepeatRow.Visibility = (compact && hasPool && !_statsAdvancedActive)
                        ? (show ? Visibility.Visible : Visibility.Hidden)
                        : Visibility.Collapsed;

                if (ChkDrawAnimationShell != null)
                {
                    bool any = _shouldShowAnimationCheckbox
                               || (!compact && _showReportButton)
                               || (compact && hasPool && !_statsAdvancedActive);
                    ChkDrawAnimationShell.Visibility = any
                        ? (show ? Visibility.Visible : Visibility.Hidden)
                        : Visibility.Collapsed;
                }

                UpdatePopupActions();
                ApplyToggleVisualScale();
            }
            catch { }
        }

        /// <summary>
        /// 3.76.1：底部行高统一 —— 详细布局固定成 44 的底行，按钮与窗口底边的距离
        /// 不再随状态文字行数（1 行 / 3 行 / 4 行）变化，切卡池时按钮不会上下跳。
        /// 3.76.2：底行改回「按内容收高 + 按钮底对齐」：状态文字完整放进面板里，
        /// 不再向上溢出被裁；面板高的变化只让封面行变高变矮，按钮底边始终不动。
        /// 详细布局按钮离窗口底边 20，和「简洁」保持一致的下边距。
        /// </summary>
        private void ApplyBottomPanelMetrics()
        {
            try
            {
                if (BottomPanelRoot == null) return;
                bool compact = IsCompactLayout;

                BottomPanelRoot.Margin = compact
                    ? new Thickness(0, 8, 0, 8)
                    : new Thickness(0, 8, 0, 18);
                // 高度跟随内容（状态文字完整容纳），面板整体贴底
                BottomPanelRoot.Height = double.NaN;
                BottomPanelRoot.MinHeight = 44;
                BottomPanelRoot.VerticalAlignment = VerticalAlignment.Bottom;
                // 3.76.2：底部整块（含状态文字）压在封面之上，任何情况下文字都完整显示、不被裁
                Panel.SetZIndex(BottomPanelRoot, 10);

                if (StatusHost != null)
                {
                    // 状态区高度跟随内容，居中放；不会被 44 的底行裁掉
                    StatusHost.Height = double.NaN;
                    StatusHost.MinHeight = 44;
                    StatusHost.VerticalAlignment = VerticalAlignment.Center;
                    StatusHost.Margin = new Thickness(15, 0, 15, 0);
                }

                // 面板高度变了也不动按钮：按钮统一底对齐（底边贴着面板底边往上 2）
                if (BtnOptions != null)
                {
                    BtnOptions.VerticalAlignment = VerticalAlignment.Bottom;
                    BtnOptions.Margin = new Thickness(0, 0, 10, 2);
                }
                if (BtnHistory != null)
                {
                    BtnHistory.VerticalAlignment = VerticalAlignment.Bottom;
                    BtnHistory.Margin = new Thickness(0, 0, 10, 2);
                }
                if (RightGrid != null) RightGrid.VerticalAlignment = VerticalAlignment.Bottom;
                if (AnimColumn != null)
                {
                    // 3.80.0-Snapshot-8：开关底衬与右侧抽取按钮同底边（按钮底部留 2，这里也留 2）
                    AnimColumn.VerticalAlignment = VerticalAlignment.Bottom;
                    AnimColumn.Margin = new Thickness(0, 0, 8, 2);
                }
                // 3.76.11：1 次抽取也改成底对齐（和「多次抽取」同一条底边）——
                // 之前是 Center，详细布局底衬只有 40 高时会被抬高 4px，两个按钮看着不齐
                if (BtnDraw1 != null)
                {
                    BtnDraw1.VerticalAlignment = VerticalAlignment.Bottom;
                    BtnDraw1.Margin = new Thickness(0, 0, 0, 2);
                }
                if (BtnDrawMulti != null)
                {
                    BtnDrawMulti.VerticalAlignment = VerticalAlignment.Bottom;
                    BtnDrawMulti.Margin = new Thickness(0, 0, 0, 2);
                }
                if (CompactStatsHost != null) CompactStatsHost.VerticalAlignment = VerticalAlignment.Center;
            }
            catch { }
        }

        /// <summary>
        /// 3.76：简洁布局里「抽取动画」和「不重复抽取」必须一样大、行高一致，
        /// 否则底衬会比底部按钮高、把布局顶上去。这里每次刷新可见性时都重新对齐一次。
        /// 3.80.0-Snapshot-8：简洁布局的底衬高度改为与右侧按钮一致（40），
        /// 两行开关统一 20 行高（20 + 20 = 40），单行时也能在 40 内居中，不再比按钮高 4px；
        /// 开关缩到 0.55，保证图标在两行 20 的高度里完整显示（不被上下裁掉）。
        /// </summary>
        private void ApplyToggleVisualScale()
        {
            try
            {
                bool compact = IsCompactLayout;
                // 详细布局底行 20，两个开关统一缩到 0.5 才能完整显示；简洁布局 0.55
                double scale = compact ? 0.55 : 0.5;

                if (ChkDrawAnimation != null)
                    ChkDrawAnimation.LayoutTransform = new ScaleTransform(scale, scale);
                if (ChkNoRepeat != null)
                    ChkNoRepeat.LayoutTransform = new ScaleTransform(scale, scale);
                if (ChkNoRepeatCompact != null)
                    ChkNoRepeatCompact.LayoutTransform = new ScaleTransform(0.55, 0.55);

                // 3.80.0-Snapshot-8：简洁 / 详细统一 20 行高（两行正好 40，与按钮同高）
                if (AnimRow != null)
                {
                    AnimRow.Height = 20;
                    AnimRow.HorizontalAlignment = HorizontalAlignment.Left;
                    AnimRow.Margin = new Thickness(0);
                }
                if (NoRepeatRow != null) NoRepeatRow.Height = 20;

                if (BtnViewReport != null)
                {
                    BtnViewReport.Height = 20;
                    BtnViewReport.Padding = compact
                        ? new Thickness(8, 3, 8, 3)
                        : new Thickness(8, 1, 8, 1);
                }

                if (ChkDrawAnimationShell != null)
                {
                    // 3.80.0-Snapshot-8：底衬统一 40，与「1 次抽取 / 多次抽取」按钮同高
                    ChkDrawAnimationShell.Height = 40;
                    ChkDrawAnimationShell.Padding = new Thickness(8, 0, 8, 0);
                }
            }
            catch { }
        }

        /// <summary>3.68：「抽取详情」面板里的三个操作跟随当前状态显示。
        /// 3.68.1：高级抽卡规则卡池没有「不重复抽取 / 重置 / 本次抽取详情」，这几个按钮一起收起。</summary>
        private void UpdatePopupActions()
        {
            try
            {
                bool noRepeat = !_statsAdvancedActive
                                && (ChkNoRepeat?.IsChecked == true || ChkNoRepeatCompact?.IsChecked == true);
                var actionsVis = noRepeat ? Visibility.Visible : Visibility.Collapsed;
                if (BtnPopupReset != null) BtnPopupReset.Visibility = actionsVis;
                if (BtnPopupDetail != null) BtnPopupDetail.Visibility = actionsVis;
                if (RowPopupDetail != null) RowPopupDetail.Visibility = actionsVis;
                if (BtnPopupReport != null)
                    BtnPopupReport.Visibility = _showReportButton ? Visibility.Visible : Visibility.Collapsed;
            }
            catch { }
        }

        /// <summary>3.64：按「选项 → 常规 → 外观 → 主页布局」切换底部（简洁 / 详细）。
        /// 3.76：详细布局的底部按钮行与简洁布局完全一致（固定 44、贴底），
        /// 只有状态文字继续向上延伸；开关块两行 22 也不会再改变底部高度。</summary>
        private void ApplyLayoutMode()
        {
            try
            {
                ApplyBottomPanelMetrics();
                ApplyToggleVisualScale();

                ApplyBottomChromeVisibility();
                ApplyAcrylicButtons(App.MainBackgroundBlur);
                UpdateStatusTextContrast();
                try { UpdateLayout(); } catch { }
            }
            catch { }
        }

        /// <summary>3.64：入场动画作用在「整块」上——简洁是左区两块，详细是状态区和右侧开关块。</summary>
        private List<FrameworkElement> DrawButtonAnimationTargets()
        {
            var targets = new List<FrameworkElement>();
            if (BtnDraw1 != null) targets.Add(BtnDraw1);
            if (BtnDrawMulti != null) targets.Add(BtnDrawMulti);

            if (IsCompactLayout)
            {
                if (CompactStatsHost != null) targets.Add(CompactStatsHost);
                if (ChkDrawAnimationShell != null) targets.Add(ChkDrawAnimationShell);
            }
            else
            {
                if (ChkDrawAnimationShell != null && (_shouldShowAnimationCheckbox || _showReportButton))
                    targets.Add(ChkDrawAnimationShell);
                if (PanelStatsNormal != null && !_statsAdvancedActive) targets.Add(PanelStatsNormal);
                if (PanelStatsAdvanced != null && _statsAdvancedActive) targets.Add(PanelStatsAdvanced);
            }
            return targets;
        }

        public void SetDrawButtonsVisible(bool visible)
        {
            if (_drawButtonsVisible == visible) return;
            _drawButtonsVisible = visible;
            AnimateDrawButtons(visible);
        }

        public void SetDrawButtonsVisibleInstant(bool visible)
        {
            _drawButtonsVisible = visible;
            ApplyBottomChromeVisibility();

            foreach (var el in DrawButtonAnimationTargets())
            {
                StopDrawButtonAnimation(el);
                var t = GetDrawButtonTranslate(el);
                if (t != null) t.Y = 0;
                el.Opacity = 1;
                // 3.82.2-Snapshot-8：ApplyBottomChromeVisibility 已判定为 Collapsed 的块
                // （例如简洁布局 + 高级规则卡池 + 无「抽取动画」内容时的外壳）不能强制改回
                // Visible，否则会凭空出现一块空的半透明底衬，随后又被刷新收起。
                if (el.Visibility == Visibility.Collapsed) continue;
                el.Visibility = visible ? Visibility.Visible : Visibility.Hidden;
            }

            // 3.64：必须在可见性摆好之后再刷新底衬 —— 否则「收起」时状态区已经 Hidden，
            // 底衬却还按旧的可见状态算，会残留一条边。
            try { UpdateStatusTextContrast(); } catch { }
        }
        private void AnimateDrawButtons(bool visible)
        {
            var targets = DrawButtonAnimationTargets();
            if (targets.Count == 0) return;

            // 3.64：布局切换后重新摆一次可见性（开关行 / 查看报告按钮可能刚被切进来）
            ApplyBottomChromeVisibility();
            // 3.82.2-Snapshot-8：本布局 / 本卡池状态不适用的块已被收成 Collapsed，
            // 不再参与显示动画，避免把空外壳强行显示出来（背景模糊时会看到空白色卡片一闪）。
            targets = targets.Where(el => el.Visibility != Visibility.Collapsed).ToList();
            if (targets.Count == 0) return;
            if (visible)
            {
                foreach (var el in targets) el.Visibility = Visibility.Visible;
            }
            try { UpdateStatusTextContrast(); } catch { }

            if (App.IsAnimationDisabled)
            {
                foreach (var el in targets)
                {
                    StopDrawButtonAnimation(el);
                    // ★ 关键：把位移与透明度复位，避免上一次动画残留导致按钮错位。
                    var resetT = GetDrawButtonTranslate(el);
                    if (resetT != null) resetT.Y = 0;
                    el.Visibility = visible ? Visibility.Visible : Visibility.Hidden;
                    el.Opacity = 1;
                }
                return;
            }

            if (visible)
            {
                // 先让按钮进入布局并完成一次排版，再启动动画，避免首帧跳变/卡顿
                foreach (var el in targets)
                {
                    el.Visibility = Visibility.Visible;
                    el.Opacity = 0;
                }
                UpdateLayout();
            }

            foreach (var el in targets)
                AnimateSingleDrawButton(el, visible);
        }

        private static void StopDrawButtonAnimation(FrameworkElement el)
        {
            try
            {
                el.BeginAnimation(UIElement.OpacityProperty, null);
                var t = GetDrawButtonTranslate(el);
                if (t != null)
                    t.BeginAnimation(TranslateTransform.YProperty, null);
            }
            catch { }
        }

        private static void AnimateSingleDrawButton(FrameworkElement el, bool visible)
        {
            var t = GetDrawButtonTranslate(el);

            el.BeginAnimation(UIElement.OpacityProperty, null);
            t.BeginAnimation(TranslateTransform.YProperty, null);

            var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };
            var easeIn = new CubicEase { EasingMode = EasingMode.EaseIn };

            if (visible)
            {
                el.Visibility = Visibility.Visible;
                el.Opacity = 0;
                t.Y = BtnHiddenY;

                var yAnim = new DoubleAnimation(BtnHiddenY, 0, BtnShowYDuration)
                { EasingFunction = easeOut, FillBehavior = FillBehavior.HoldEnd };
                var opAnim = new DoubleAnimation(0, 1, BtnShowOpacityDuration)
                { EasingFunction = easeOut, FillBehavior = FillBehavior.HoldEnd };

                t.BeginAnimation(TranslateTransform.YProperty, yAnim);
                el.BeginAnimation(UIElement.OpacityProperty, opAnim);
            }
            else
            {
                double startY = t.Y;
                double startOpacity = el.Opacity;
                if (startOpacity <= 0) startOpacity = 1;

                var yAnim = new DoubleAnimation(startY, BtnHiddenY, BtnHideDuration)
                { EasingFunction = easeIn, FillBehavior = FillBehavior.HoldEnd };
                var opAnim = new DoubleAnimation(startOpacity, 0, BtnHideDuration)
                { EasingFunction = easeIn, FillBehavior = FillBehavior.HoldEnd };

                bool fired = false;
                Action finish = () =>
                {
                    if (fired) return;
                    fired = true;
                    try
                    {
                        el.BeginAnimation(UIElement.OpacityProperty, null);
                        t.BeginAnimation(TranslateTransform.YProperty, null);
                        el.Opacity = 1;
                        t.Y = 0;
                        // 3.65：用 Hidden 而不是 Collapsed —— 收起时保留占位，
                        // 否则底行高度会变、按钮整体往下跳（点「多次抽取」时最明显）。
                        el.Visibility = Visibility.Hidden;
                    }
                    catch { }
                };

                opAnim.Completed += (s, e) => finish();

                t.BeginAnimation(TranslateTransform.YProperty, yAnim);
                el.BeginAnimation(UIElement.OpacityProperty, opAnim);
            }
        }

        /// <summary>
        /// 按钮的 RenderTransform 可能是旧的单个 TranslateTransform，也可能是
        /// Scale + Translate 的 TransformGroup；统一取出位移，显隐动画和特殊挑战共用。
        /// </summary>
        private static TranslateTransform GetDrawButtonTranslate(FrameworkElement el)
        {
            if (el == null) return null;

            if (el.RenderTransform is TransformGroup group)
            {
                foreach (Transform child in group.Children)
                {
                    if (child is TranslateTransform translate) return translate;
                }

                var created = new TranslateTransform();
                group.Children.Add(created);
                el.RenderTransformOrigin = new Point(0.5, 0.5);
                return created;
            }

            if (el.RenderTransform is TranslateTransform single) return single;

            var newGroup = new TransformGroup();
            newGroup.Children.Add(new ScaleTransform(1.0, 1.0));
            var newTranslate = new TranslateTransform();
            newGroup.Children.Add(newTranslate);
            el.RenderTransform = newGroup;
            el.RenderTransformOrigin = new Point(0.5, 0.5);
            return newTranslate;
        }

        private void OnLolChanged(AppMessages.LolChanged msg)
        {
            UpdateLolChallenge();
        }

        /// <summary>开关/完成状态变化时启停；只在主界面真正可见时启动，避免在选项页空跑。</summary>
        private void UpdateLolChallenge()
        {
            try
            {
                if (LolChallenge.IsActive && IsVisible && IsLoaded) StartLolChallenge();
                else StopLolChallenge();
            }
            catch (Exception ex)
            {
                RuntimeLog.Error(ex, "更新特殊挑战失败");
            }
        }

        private void StartLolChallenge()
        {
            if (_lolController != null) return;
            if (BtnDraw1 == null || BtnDrawMulti == null || BtnChallengeSurrender == null) return;

            if (!_drawButtonsVisible) SetDrawButtonsVisibleInstant(true);
            BtnChallengeSurrender.Visibility = Visibility.Visible;
            BtnChallengeSurrender.SetResourceReference(Control.BackgroundProperty, "Bg_FFFFFF");
            _surrenderHint ??= new HintBubble(BtnChallengeSurrender, LocalizationService.Get("Main.Surrender.Hint"));

            _lolController = new LolController(this, BtnDraw1, BtnDrawMulti);
            _lolController.Start();
        }

        private void StopLolChallenge()
        {
            if (_lolController != null)
            {
                try { _lolController.Stop(); } catch { }
                try { _lolController.Dispose(); } catch { }
                _lolController = null;
            }

            if (BtnChallengeSurrender != null)
            {
                BtnChallengeSurrender.Visibility = Visibility.Collapsed;
                BtnChallengeSurrender.SetResourceReference(Control.BackgroundProperty, "Bg_FFFFFF");
                try { _surrenderHint?.Hide(); } catch { }
            }
        }

        /// <summary>点中逃跑按钮：记为挑战成功，本次运行不再触发，然后继续正常抽取。</summary>
        private bool TryCompleteLolChallenge()
        {
            if (!LolChallenge.IsActive) return false;
            LolChallenge.CompleteThisRun();
            StopLolChallenge();
            MessageBus.Publish(new AppMessages.LolChanged());

            var win = Window.GetWindow(this);
            if (win != null) ToastNotification.ShowSuccess(win, LocalizationService.Get("Main.Toast.ChallengeSuccess"), 2600);
            return true;
        }

        private void BtnChallengeSurrender_Click(object sender, RoutedEventArgs e)
        {
            if (!LolChallenge.IsActive) return;

            LolChallenge.CompleteThisRun();
            StopLolChallenge();
            MessageBus.Publish(new AppMessages.LolChanged());

            var win = Window.GetWindow(this);
            if (win != null) ToastNotification.ShowWarning(win, LolChallenge.SurrenderText, 2400);
        }

        private void BtnChallengeSurrender_MouseEnter(object sender, MouseEventArgs e)
        {
            SetSurrenderHover(true);
            try
            {
                _surrenderHint ??= new HintBubble(BtnChallengeSurrender, LocalizationService.Get("Main.Surrender.Hint"));
                // 与选项页「？」说明气泡一致：先显示在按钮底部中点，鼠标移动后跟随光标
                _surrenderHint.Show(new Point(BtnChallengeSurrender.ActualWidth / 2,
                    BtnChallengeSurrender.ActualHeight));
            }
            catch { }
        }

        private void BtnChallengeSurrender_MouseMove(object sender, MouseEventArgs e)
        {
            try
            {
                _surrenderHint ??= new HintBubble(BtnChallengeSurrender, LocalizationService.Get("Main.Surrender.Hint"));
                _surrenderHint.Show(e.GetPosition(BtnChallengeSurrender));
            }
            catch { }
        }

        private void BtnChallengeSurrender_MouseLeave(object sender, MouseEventArgs e)
        {
            SetSurrenderHover(false);
            try { _surrenderHint?.Hide(); } catch { }
        }

        /// <summary>
        /// 3.78.0-Snapshot-3：图标始终是白色填充 + 黑色轮廓的小白旗，
        /// 悬浮只让背景颜色做 200ms 平滑过渡，不再切换图标。
        /// </summary>
        private void SetSurrenderHover(bool hover)
        {
            AnimateSurrenderBackground(hover);
        }

        private void AnimateSurrenderBackground(bool hover)
        {
            if (BtnChallengeSurrender == null) return;
            try
            {
                Color from = (BtnChallengeSurrender.Background as SolidColorBrush)?.Color
                             ?? ((SolidColorBrush)ThemeManager.GetBrush("Bg_FFFFFF")).Color;
                Color to = ((SolidColorBrush)ThemeManager.GetBrush(
                    hover ? "Ui.AccentFill" : "Bg_FFFFFF")).Color;

                var brush = new SolidColorBrush(from);
                BtnChallengeSurrender.Background = brush;

                var anim = new ColorAnimation(from, to, TimeSpan.FromMilliseconds(200))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                anim.Completed += (s, e) =>
                {
                    try
                    {
                        // 动画结束后回到动态资源，主题切换时颜色仍能跟随
                        if (hover == BtnChallengeSurrender.IsMouseOver)
                        {
                            BtnChallengeSurrender.SetResourceReference(
                                Control.BackgroundProperty,
                                hover ? "Ui.AccentFill" : "Bg_FFFFFF");
                        }
                    }
                    catch { }
                };
                brush.BeginAnimation(SolidColorBrush.ColorProperty, anim);
            }
            catch { }
        }

        private void Subscribe()
        {
            {
            };
            if (_subscribed) return;
            _subscribed = true;
            MessageBus.Subscribe(_onPageActivated);
            MessageBus.Subscribe(_onPoolListChanged);
            MessageBus.Subscribe(_onPersonalizationFinished);
            MessageBus.Subscribe(_onUiOptionsChanged);
            MessageBus.Subscribe(_onCoverEditorFinished);
            MessageBus.Subscribe(_onLolChanged);
            MessageBus.Subscribe<AppMessages.PoolAudioSettingsChanged>(OnPoolAudioSettingsChanged);        }

        private void Unsubscribe()
        {
            if (!_subscribed) return;
            _subscribed = false;
            MessageBus.Unsubscribe(_onPageActivated);
            // 3.77.0-snapshot-4：PoolListChanged 与 CoverEditorFinished 一样要保留订阅——
            // 封面编辑页保存后会在「主页已经 Unloaded、还没重新 Loaded」的空档里发通知，
            // 这里如果退订，缩略图改了样式回到主页也不刷新（表现为「保存后卡片没同步」）。
            MessageBus.Unsubscribe(_onPersonalizationFinished);
            MessageBus.Unsubscribe(_onUiOptionsChanged);
            MessageBus.Unsubscribe(_onLolChanged);
            MessageBus.Unsubscribe<AppMessages.PoolAudioSettingsChanged>(OnPoolAudioSettingsChanged);

            // ★ 关键：从主界面进入封面编辑页时，MainPage 会先从 PageHost 移除并触发 Unloaded；
            //   编辑页「保存封面」发的 CoverEditorFinished 正好在这个空档里。如果这里也退订，
            //   主界面就永远收不到保存结果（表现为「右键调整封面 → 保存」没有生效）。
            //   MainPage 与窗口同生命周期，保留这一个订阅不会泄漏。
            //   （回到主界面时 Loaded 会重新 Subscribe，MessageBus 内部按 handler 去重。）
        }

        // ================================================================
        // 3.82.1-Snapshot-4：启动遮罩 —— 主界面就绪 = 扫描套用 + 封面首帧
        //   MainWindow 收到通知后按「最短停留 / 超时」规则淡出遮罩。
        // ================================================================

        /// <summary>扫描结果套用完成（选中恢复、列表重排都已完成）。</summary>
        private void MarkStartupScanApplied()
        {
            if (_startupScanApplied) return;
            _startupScanApplied = true;
            if (App.EnableStartupProbe)
                RuntimeLog.Info($"[Startup] ScanApplied={RuntimeLog.Elapsed.TotalMilliseconds:0}ms");
            TryNotifyStartupReady();
        }

        /// <summary>封面首帧已出（视频 MediaOpened / 静态图 / GIF 首帧 / 默认封面兜底）。</summary>
        private void MarkStartupCoverReady()
        {
            if (_startupCoverReady) return;
            _startupCoverReady = true;
            if (App.EnableStartupProbe)
                RuntimeLog.Info($"[Startup] CoverReady={RuntimeLog.Elapsed.TotalMilliseconds:0}ms");
            TryNotifyStartupReady();
        }

        /// <summary>两项都完成后通知一次主窗口；重复调用无副作用。</summary>
        private void TryNotifyStartupReady()
        {
            if (_startupReadyNotified) return;
            if (!_startupScanApplied || !_startupCoverReady) return;
            if (Window.GetWindow(this) is not MainWindow host) return;

            _startupReadyNotified = true;
            if (App.EnableStartupProbe)
                RuntimeLog.Info($"[Startup] MainReady={RuntimeLog.Elapsed.TotalMilliseconds:0}ms（扫描 + 封面首帧）");
            try { host.NotifyStartupMainReady(); } catch { }
        }

        private async void MainPage_UC_Loaded(object sender, RoutedEventArgs e)
        {
            Subscribe();
            HookThemeChanged();
            HookStatsWindow();   // 3.65：固定「抽取详情」面板后，点别处要能关掉

            StartPoolWatcher();
            UpdateLolChallenge();

            var hostWindow = Window.GetWindow(this);
            if (hostWindow != null && _reportRowHooked == false)
            {
                _reportRowHooked = true;
            }
            if (hostWindow != null && !_windowMuteHooked)
            {
                _windowMuteHooked = true;
                hostWindow.Activated += (s, e) => ApplyCoverVideoMute();
                hostWindow.Deactivated += (s, e) => ApplyCoverVideoMute();
            }

            if (_initialized)
            {
                if (UseCoverAudioRelay)
                {
                    // 实验性：视频源还在就按常驻播放器的进度继续；不在才重新加载
                    try
                    {
                        string poolDir = CurrentCoverAudioPool();
                        if (!string.IsNullOrEmpty(poolDir))
                        {
                            var audioPos = CoverAudioRelay.PlayForPool(poolDir);
                            if (_activeVideo != null && _activeVideo.Source != null
                                && _activeVideo.Visibility == Visibility.Visible)
                            {
                                if (audioPos > TimeSpan.Zero) _activeVideo.Position = audioPos;
                                _activeVideo.Play();
                                try { SyncRealtimeBlurToCover(); } catch { }
                                ScheduleBlurResync();
                            }
                            else if (_currentPoolIndex >= 0 && _currentPoolIndex < _allPools.Count)
                            {
                                LoadCoverForPool(_allPools[_currentPoolIndex]);
                            }
                        }
                    }
                    catch { }
                }
                else
                {
                    // 未开启实验性功能：离开主页销毁了视频，回来重新加载
                    try
                    {
                        if (_currentPoolIndex >= 0 && _currentPoolIndex < _allPools.Count)
                            LoadCoverForPool(_allPools[_currentPoolIndex]);
                    }
                    catch { }
                }
                return;
            }
            _initialized = true;

            App.LoadSettings();
            LoadPoolListSettings();
            UpdateLolChallenge();

            // 3.64：先按「主页布局」摆好底部（简洁 / 详细）
            ApplyLayoutMode();

            // 3.82.1-Snapshot-4：先把首帧让出来 —— 启动遮罩要先渲染，再做快速加载与扫描。
            // 否则窗口 Show 后 UI 线程被这里的同步加载占满，首帧要等近 1 秒，用户先看到的是白底空白窗口。
            await Dispatcher.Yield(DispatcherPriority.Background);

            bool quickLoaded = false;
            try { quickLoaded = TryQuickLoadLastPool(); }
            catch { quickLoaded = false; }
            if (!quickLoaded) UpdateUIState();

            ShowSyncingIndicator(true);
            PoolScanResult scan = null;
            string scanError = null;
            var scanErrors = new List<string>();
            try { scan = await Task.Run(() => ScanAllPoolsData(scanErrors)); }
            catch (Exception ex) { scan = null; scanError = ex.Message; }

            if (scan != null && scan.Pools != null && scan.Pools.Count > 0)
            {
                var applyWatch = System.Diagnostics.Stopwatch.StartNew();
                ApplyPoolMeta(scan.Meta);
                _allPools = scan.Pools;
                UpdateUIState();
                if (!RestoreLastSelection())
                {
                    var order = NavigationOrder();
                    for (int k = 0; k < order.Count; k++)
                        if (_allPools[order[k]].ItemCount > 0) { SelectPool(order[k]); break; }
                }
                applyWatch.Stop();
                if (App.EnableStartupProbe)
                    RuntimeLog.Info($"[Startup] ApplyScan={applyWatch.ElapsedMilliseconds}ms");
            }
            else if (!quickLoaded) { _allPools.Clear(); UpdateUIState(); }

            ShowSyncingIndicator(false);
            // 3.82.1-Snapshot-4：扫描与套用结束即为「主界面就绪」的第一项；
            // 空列表没有任何封面可等，直接视为封面已就绪，避免遮罩一直挂到超时。
            MarkStartupScanApplied();
            if (_allPools.Count == 0) MarkStartupCoverReady();
            if (!string.IsNullOrEmpty(scanError)) scanErrors.Insert(0, LocalizationService.Format("Main.Pool.ScanFailedBody", scanError));
            foreach (var err in scanErrors) RuntimeLog.Error(err);
            if (scanErrors.Count > 0)
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        CustomMessageBox.Show(Window.GetWindow(this),
                            string.Join("\n\n", scanErrors) + "\n\n" + LocalizationService.Get("Main.Pool.ScanFailedHint"),
                            LocalizationService.Get("Main.Pool.ScanFailedTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                    catch { }
                }), DispatcherPriority.Background);
            }
            UpdateDrawCountDisplay();
            ApplyPoolUiState();
            TxtResetHyperlink.Visibility = ChkNoRepeat.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            if (TxtDrawDetailLink != null)
                TxtDrawDetailLink.Visibility = ChkNoRepeat.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        }

        private void MainPage_UC_Unloaded(object sender, RoutedEventArgs e)
        {
            StopLolChallenge();
            Unsubscribe();
            UnhookThemeChanged();
            UnhookStatsWindow();
            try { if (DrawStatsPopup != null) DrawStatsPopup.IsOpen = false; } catch { }

            StopPoolWatcher();
            // 3.82.1：离开主页时撤掉「等封面出画面再启动背景」的挂起，避免兜底定时器在不可见时启动背景
            try { CancelPendingRealtimeBlur(); } catch { }
            // 3.34：离开主界面时保留最后一帧模糊画面（视频 / GIF 也保持糊的），
            // 返回时不会先闪出一张放大的原始帧。
            if (UseCoverAudioRelay)
            {
                // 实验性：视频 / 背景只暂停，音频交给常驻播放器继续跨页面播放
                try { PauseRealtimeBlur(); } catch { }
                try { StopGifPlayback(); } catch { }
                try { ShowVideoLoading(false); } catch { }
                try { PauseVideos(); } catch { }
                try { DisposeVideoPreloader(); } catch { }
            }
            else
            {
                try { StopRealtimeBlur(keepVisual: true); } catch { }
                try { StopGifPlayback(); } catch { }
                try { ShowVideoLoading(false); } catch { }
                // 3.59：离开主界面后封面视频不再出声，恢复背景音乐（否则选项页等会一直静音）
                PublishCoverAudioState(false);
                try { DisposeVideoPreloader(); } catch { }
                // 3.76.10：未开启实验性功能时，离开主页就停掉视频
                try { StopAllVideos(); } catch { }
            }
        }

        private void DisposeVideoPreloader()
        {
            if (_videoPreloader != null)
            {
                try { _videoPreloader.Stop(); } catch { }
                try { _videoPreloader.Close(); } catch { }
                _videoPreloader = null;
            }
        }

        /// <summary>3.76.10：实验性模式下离开主页只暂停视频，保留媒体会话与当前画面。</summary>
        private void PauseVideos()
        {
            try { if (_activeVideo != null) _activeVideo.Pause(); } catch { }
            try { if (_bufferVideo != null) _bufferVideo.Pause(); } catch { }
        }

        private void StopAllVideos()
        {
            _videoOpenedPath = "";
            try
            {
                if (_activeVideo != null) { _activeVideo.Stop(); _activeVideo.Source = null; _activeVideo.Visibility = Visibility.Collapsed; _activeVideo.Opacity = 0; }
            }
            catch { }
            try
            {
                if (_bufferVideo != null) { _bufferVideo.Stop(); _bufferVideo.Source = null; _bufferVideo.Visibility = Visibility.Collapsed; _bufferVideo.Opacity = 0; }
            }
            catch { }
        }


        public bool TryHandleEscape()
        {
            // 3.81：排序 / 筛选面板打开时先关面板
            try
            {
                if (PoolSortPopup != null && PoolSortPopup.IsOpen) { PoolSortPopup.IsOpen = false; return true; }
                if (PoolFilterPopup != null && PoolFilterPopup.IsOpen) { PoolFilterPopup.IsOpen = false; return true; }
            }
            catch { }

            // 3.81：有搜索词时先清空（搜索框常驻，没有第二级「收起」）
            if (_poolFilter != null && !string.IsNullOrEmpty(_poolFilter.Query))
            {
                _poolFilter.Query = "";
                try { PoolSearchBox.SetTextWithoutSearch(""); } catch { }
                UpdateUIState(resetCover: false);
                return true;
            }

            // 3.65：「抽取详情」面板打开时，Esc 先把它关掉
            if (DrawStatsPopup != null && DrawStatsPopup.IsOpen)
            {
                HideDrawStatsPanel();
                return true;
            }
            return false;
        }

        public void PlayEnterAnimation(Action onComplete)
        {
            _isAnimating = false;
            _uiHidden = true;

            // 进入页面时先按即将展示的卡池刷新「抽卡动画」复选框，
            // 避免从上一页（其它卡池）残留的显示状态闪一下。
            RefreshAnimationCheckboxForSelectedPool();

            // 3.37：返回主界面时先什么都不动 —— 离开时封面与背景都保留了最后一帧，
            // 动画过程中如果重启播放器，背景会重新从第 0 帧开始（看起来「闪一下」）。
            // 封面 / 背景统一在动画结束后重载，并由 SyncRealtimeBlurToCover 对齐。

            this.BeginAnimation(UIElement.OpacityProperty, null);
            this.Opacity = 1;

            LeftPanelTransform.BeginAnimation(TranslateTransform.XProperty, null);
            LeftPanelRoot.BeginAnimation(UIElement.OpacityProperty, null);
            CenterPanelRoot.BeginAnimation(UIElement.OpacityProperty, null);
            BottomPanelTransform.BeginAnimation(TranslateTransform.YProperty, null);
            BottomPanelRoot.BeginAnimation(UIElement.OpacityProperty, null);

            LeftPanelTransform.X = -300;
            LeftPanelRoot.Opacity = 0;
            CenterPanelRoot.Opacity = 0;
            BottomPanelTransform.Y = 400;
            SetDrawButtonsVisibleInstant(true);   // 底部面板整体滑入，内部按钮不再单独播放动画。
            BottomPanelRoot.Opacity = 0;

            Action afterAnim = () =>
            {
                onComplete?.Invoke();

                // ★ 从其它页面回来时强制重新加载当前卡池封面：
                //   离开主界面时视频 / GIF 都被停掉了，原来靠「DisplayImage 还可见」来判断要不要重启，
                //   一旦控件状态被清空就再也不恢复（切换卡池才能好）。现在直接按当前卡池重新加载。
                // 3.37：封面先重载（GIF 解码器就绪），背景随后启动，两者共用同一份数据。
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        if (_currentPoolIndex < 0 || _currentPoolIndex >= _allPools.Count) return;
                        ReloadCurrentCover(force: true);
                        UpdatePoolBackground(_allPools[_currentPoolIndex]);
                    }
                    catch { }
                }), DispatcherPriority.Background);
            };

            AnimateUI(false, afterAnim);
        }

        public void PlayExitAnimation(Action onComplete)
        {
            this.BeginAnimation(UIElement.OpacityProperty, null);
            this.Opacity = 1;

            var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(200))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
                FillBehavior = FillBehavior.HoldEnd
            };
            fade.Completed += (s, e) =>
            {
                try
                {
                    LeftPanelTransform.BeginAnimation(TranslateTransform.XProperty, null);
                    LeftPanelRoot.BeginAnimation(UIElement.OpacityProperty, null);
                    CenterPanelRoot.BeginAnimation(UIElement.OpacityProperty, null);
                    BottomPanelTransform.BeginAnimation(TranslateTransform.YProperty, null);
                    BottomPanelRoot.BeginAnimation(UIElement.OpacityProperty, null);

                    LeftPanelTransform.X = -300;
                    LeftPanelRoot.Opacity = 0;
                    CenterPanelRoot.Opacity = 0;
                    BottomPanelTransform.Y = this.ActualHeight + 120;
                    BottomPanelRoot.Opacity = 0;

                    _uiHidden = true;
                    _isAnimating = false;

                    this.BeginAnimation(UIElement.OpacityProperty, null);
                    this.Opacity = 1;
                }
                catch { }
                finally { _isAnimating = false; }
                onComplete?.Invoke();
            };
            this.BeginAnimation(UIElement.OpacityProperty, fade);
        }

        public void PlayEnterAsReverseAnimation(Action onComplete) => PlayEnterAnimation(onComplete);

        /// <summary>3.41：进入主界面时各块同时开始（中间 / 底部不再延迟入场）。</summary>
        private static readonly TimeSpan EnterCenterDelay = TimeSpan.Zero;
        private static readonly TimeSpan EnterBottomDelay = TimeSpan.Zero;

        private void AnimateUI(bool hide, Action onComplete = null)
        {
            double leftTo = hide ? -300 : 0;
            double bottomTo = hide ? this.ActualHeight + 120 : 0;
            double opacityTo = hide ? 0 : 1;

            if (App.IsAnimationDisabled || _isAnimating)
            {
                LeftPanelTransform.BeginAnimation(TranslateTransform.XProperty, null);
                LeftPanelRoot.BeginAnimation(UIElement.OpacityProperty, null);
                CenterPanelRoot.BeginAnimation(UIElement.OpacityProperty, null);
                BottomPanelTransform.BeginAnimation(TranslateTransform.YProperty, null);
                BottomPanelRoot.BeginAnimation(UIElement.OpacityProperty, null);

                LeftPanelTransform.X = leftTo;
                LeftPanelRoot.Opacity = opacityTo;
                CenterPanelRoot.Opacity = opacityTo;
                BottomPanelTransform.Y = bottomTo;
                BottomPanelRoot.Opacity = opacityTo;

                _isAnimating = false;
                _uiHidden = hide;

                // 与动画版保持一致的时序：延后一帧再回调，避免视觉布局在页面状态就绪前处理
                if (onComplete != null)
                    Dispatcher.BeginInvoke(new Action(() => onComplete()), DispatcherPriority.Background);
                return;
            }

            _isAnimating = true;
            var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
            var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };

            const int total = 5;
            int finished = 0;
            Action onDone = () =>
            {
                finished++;
                if (finished >= total)
                {
                    _isAnimating = false;
                    _uiHidden = hide;
                    onComplete?.Invoke();
                }
            };

            if (hide)
            {
                var dur = TimeSpan.FromMilliseconds(200);
                AnimateTranslate(LeftPanelTransform, TranslateTransform.XProperty, leftTo, dur, ease, onDone, TimeSpan.Zero);
                AnimateOpacity(LeftPanelRoot, opacityTo, dur, ease, onDone, TimeSpan.Zero);
                AnimateOpacity(CenterPanelRoot, opacityTo, dur, ease, onDone, TimeSpan.Zero);
                AnimateTranslate(BottomPanelTransform, TranslateTransform.YProperty, bottomTo, dur, ease, onDone, TimeSpan.Zero);
                AnimateOpacity(BottomPanelRoot, opacityTo, dur, ease, onDone, TimeSpan.Zero);
            }
            else
            {
                var durLeft = TimeSpan.FromMilliseconds(220);
                var durCenter = TimeSpan.FromMilliseconds(200);
                var durBottom = TimeSpan.FromMilliseconds(230);
                // 3.41：底部面板不再延迟入场，与左侧 / 中间控件同一时刻开始
                var delayCenter = EnterCenterDelay;
                var delayBottom = EnterBottomDelay;

                AnimateTranslate(LeftPanelTransform, TranslateTransform.XProperty, leftTo, durLeft, easeOut, onDone, TimeSpan.Zero);
                AnimateOpacity(LeftPanelRoot, opacityTo, durLeft, easeOut, onDone, TimeSpan.Zero);
                AnimateOpacity(CenterPanelRoot, opacityTo, durCenter, easeOut, onDone, delayCenter);
                AnimateTranslate(BottomPanelTransform, TranslateTransform.YProperty, bottomTo, durBottom, easeOut, onDone, delayBottom);
                AnimateOpacity(BottomPanelRoot, opacityTo, durCenter, easeOut, onDone, delayBottom);
            }
        }

        private static void AnimateTranslate(Animatable target, DependencyProperty prop, double to, TimeSpan dur, IEasingFunction ease, Action onComplete, TimeSpan beginTime)
        {
            var anim = new DoubleAnimation { To = to, Duration = dur, EasingFunction = ease, FillBehavior = FillBehavior.HoldEnd, BeginTime = beginTime };
            anim.Completed += (s, e) => onComplete?.Invoke();
            target.BeginAnimation(prop, anim);
        }

        private static void AnimateOpacity(UIElement target, double to, TimeSpan dur, IEasingFunction ease, Action onComplete, TimeSpan beginTime)
        {
            var anim = new DoubleAnimation { To = to, Duration = dur, EasingFunction = ease, FillBehavior = FillBehavior.HoldEnd, BeginTime = beginTime };
            anim.Completed += (s, e) => onComplete?.Invoke();
            target.BeginAnimation(UIElement.OpacityProperty, anim);
        }

        /// <summary>3.81：键盘导航只在「当前可见」的卡池之间循环，不会切到被筛掉的池。</summary>
        private IReadOnlyList<int> NavigationOrder()
        {
            // 已经算过可见集就严格按它走（哪怕是 0 个：筛选结果为空时不该还能切换卡池）
            if (_visibleIndicesReady) return _visibleIndices;
            return Enumerable.Range(0, _allPools.Count).ToList();
        }

        private static int IndexOfPool(IReadOnlyList<int> order, int poolIndex)
        {
            for (int i = 0; i < order.Count; i++)
                if (order[i] == poolIndex) return i;
            return -1;
        }

        public void SelectNextPool()
        {
            if (_allPools.Count == 0) return;
            var order = NavigationOrder();
            if (order.Count == 0) return;

            if (_currentPoolIndex < 0) { SelectPool(order[0]); return; }

            int pos = IndexOfPool(order, _currentPoolIndex);
            if (pos < 0) { SelectPool(order[0]); return; }

            int next = order[(pos + 1) % order.Count];
            if (next == _currentPoolIndex) return;
            SelectPool(next);
        }

        public void SelectPrevPool()
        {
            if (_allPools.Count == 0) return;
            var order = NavigationOrder();
            if (order.Count == 0) return;

            if (_currentPoolIndex < 0) { SelectPool(order[order.Count - 1]); return; }

            int pos = IndexOfPool(order, _currentPoolIndex);
            if (pos < 0) { SelectPool(order[order.Count - 1]); return; }

            int prev = order[(pos - 1 + order.Count) % order.Count];
            if (prev == _currentPoolIndex) return;
            SelectPool(prev);
        }

        private void OnPageActivated(AppMessages.PageActivated msg)
        {
            if (msg == null || msg.PageKey != "Main") return;
            UpdateDrawAnimationCheckboxVisibility();

            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_initialized) return;
                UpdateLolChallenge();
                RefreshPoolsKeepingSelection(forceRebuild: false);
                RefreshPoolContextMenus();

                // ★ 3.31：从选项页回来时，全局的「主界面背景模糊」/强度可能刚改过
                if (_currentPoolIndex >= 0 && _currentPoolIndex < _allPools.Count)
                {
                    try { UpdatePoolBackground(_allPools[_currentPoolIndex]); } catch { }
                }
            }), DispatcherPriority.Background);
        }

        /// <summary>右键菜单样式可能已在选项页修改，回到主界面时重建缓存菜单。</summary>
        private void RefreshPoolContextMenus()
        {
            try
            {
                // 3.81：按目录遍历缓存按钮（被筛掉的按钮不在可视树里，也要一起刷新）
                foreach (var kv in _poolButtons)
                {
                    if (kv.Value == null) continue;
                    if (int.TryParse(kv.Value.Tag?.ToString(), out int idx) && idx >= 0 && idx < _allPools.Count)
                        kv.Value.ContextMenu = BuildPoolContextMenu(idx);
                }
            }
            catch { }
        }

        /// <summary>3.81：收藏 / 取消收藏（写 pool_list.ini，失败时回滚界面）。</summary>
        private void TogglePoolStarred(int index)
        {
            if (index < 0 || index >= _allPools.Count) return;

            var pool = _allPools[index];
            string searchDir = Path.GetDirectoryName(pool.Dir) ?? "";
            string folder = Path.GetFileName(pool.Dir);
            if (searchDir.Length == 0 || folder.Length == 0) return;

            var meta = FindPoolMeta(pool.Dir);
            bool oldValue = meta?.Starred ?? false;
            bool newValue = !oldValue;

            if (!PoolListState.SetStarred(searchDir, folder, newValue))
            {
                RuntimeLog.Error("收藏写入失败：" + (IniHelper.LastError ?? ""));
                if (meta != null) meta.Starred = oldValue;
                CustomMessageBox.Show(Window.GetWindow(this),
                    LocalizationService.Get("Main.PoolList.StarSaveFailed"),
                    LocalizationService.Get("Main.Common.Hint"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (meta != null) meta.Starred = newValue;

            // 只切星标控件的可见性，不重建整张卡（否则点一次星标列表会闪）
            UpdateStarMark(pool.Dir, newValue);

            if (_poolButtons.TryGetValue(PoolListMeta.KeyOf(pool.Dir), out Button? btn) && btn != null)
                btn.ContextMenu = BuildPoolContextMenu(index);

            // 非自定义排序下收藏会置顶，必须重排；自定义排序顺序不变
            if (_poolFilter.SortKey != PoolSortKey.Custom) UpdateUIState(resetCover: false);
            else UpdatePoolFilterBadge();

            try
            {
                string message = LocalizationService.Format(
                    newValue ? "Main.Toast.PoolStarred" : "Main.Toast.PoolUnstarred",
                    pool.UniqueName ?? "");
                ToastNotification.ShowSuccess(Window.GetWindow(this), message);
            }
            catch { }
        }

        private void UpdateStarMark(string dir, bool starred)
        {
            try
            {
                if (!_poolStarMarks.TryGetValue(PoolListMeta.KeyOf(dir), out TextBlock? star) || star == null) return;
                star.Visibility = starred ? Visibility.Visible : Visibility.Collapsed;
            }
            catch { }
        }

        /// <summary>3.81：记录「最近使用」，同一卡池 1 分钟内最多写一次盘。</summary>
        private void MarkPoolUsed(PoolInfo pool)
        {
            try
            {
                if (pool == null || string.IsNullOrEmpty(pool.Dir)) return;

                string searchDir = Path.GetDirectoryName(pool.Dir) ?? "";
                string folder = Path.GetFileName(pool.Dir);
                if (searchDir.Length == 0 || folder.Length == 0) return;

                long now = DateTime.UtcNow.Ticks;
                var meta = FindPoolMeta(pool.Dir);
                if (meta != null) meta.LastUsedTicks = now;

                string key = PoolListMeta.KeyOf(pool.Dir);
                if (_lastUsedWritten.TryGetValue(key, out long last) && now - last < TimeSpan.TicksPerMinute)
                    return;

                _lastUsedWritten[key] = now;
                string writeDir = searchDir;
                string writeFolder = folder;
                long ticks = now;
                Task.Run(() => PoolListState.SetLastUsed(writeDir, writeFolder, ticks));
            }
            catch { }
        }

        private void OnPoolListChanged(AppMessages.PoolListChanged msg)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_initialized) return;
                RefreshPoolsKeepingSelection(forceRebuild: true);
            }), DispatcherPriority.Background);
        }

        private void OnPersonalizationFinished(AppMessages.PersonalizationFinished msg)
        {
            if (msg == null) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_initialized) return;
                string targetDir = App.LastSelectedPoolDir;
                if (string.IsNullOrEmpty(targetDir)) return;

                int idx = _allPools.FindIndex(p => string.Equals(p.Dir, targetDir, StringComparison.OrdinalIgnoreCase));
                if (idx < 0) return;
                var pool = _allPools[idx];

                try { if (PoolArchive.NeedsUnpack(pool.Dir)) PoolArchive.UnpackFromArchive(pool.Dir); }
                catch { }

                if (idx == _currentPoolIndex)
                {
                    LoadPersonalizationForPool(pool);
                    UpdatePoolBackground(pool);
                    UpdateDrawCountDisplay();
                }
            }), DispatcherPriority.Background);
        }

        /// <summary>3.76：「视频封面音频」开关改变 / 窗口焦点变化后，立刻同步到当前视频层。</summary>
        private void OnPoolAudioSettingsChanged(AppMessages.PoolAudioSettingsChanged msg)
        {
            ApplyCoverVideoMute();
        }

        private bool _windowMuteHooked;

        /// <summary>3.76.10：实验性功能开启且「视频封面音频」打开时，音频由常驻播放器负责（跨页面连续）。</summary>
        private static bool UseCoverAudioRelay => App.ExperimentalCoverAudio && App.CoverVideoAudio;

        /// <summary>3.76.10：视频封面音频跟随「视频封面音频」总开关与「失去焦点时静音」；
        /// 实验性模式下视频画面静音，声音统一由 CoverAudioRelay 出。</summary>
        private void ApplyCoverVideoMute()
        {
            try
            {
                bool mute = !App.CoverVideoAudio;
                if (UseCoverAudioRelay) mute = true;
                var win = Window.GetWindow(this);
                if (App.MuteWhenUnfocused && win != null && !win.IsActive) mute = true;
                if (_activeVideo != null) _activeVideo.IsMuted = mute;
                if (_bufferVideo != null) _bufferVideo.IsMuted = mute;
            }
            catch { }
        }

        private void OnUiOptionsChanged(AppMessages.UiOptionsChanged msg)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                // 3.64：主页布局 / 背景模糊改了要立刻重新摆底部
                ApplyLayoutMode();
                UpdateDrawCountDisplay();
                UpdateReportButton();
                RefreshPoolContextMenus();

                // ★ 主界面正显示时改了「禁用动画」等外观选项：封面（视频 / GIF）可能已经被停掉，
                //   这里重新加载一次，避免要切卡池才恢复。
                if (IsVisible) { try { ReloadCurrentCover(); } catch { } }

                // ★ 3.31：选项 → 常规 → 外观里的「主界面背景模糊」与强度，改完立刻生效
                if (_currentPoolIndex >= 0 && _currentPoolIndex < _allPools.Count)
                {
                    try { UpdatePoolBackground(_allPools[_currentPoolIndex]); } catch { }
                }
            }), DispatcherPriority.Background);
        }

        private void RefreshPoolsFromMenu()
        {
            try
            {
                RuntimeLog.Info("手动刷新卡池列表");
                RefreshPoolsKeepingSelection(true);
                ToastNotification.ShowSuccess(Window.GetWindow(this), LocalizationService.Get("Main.Pool.RefreshSuccess"));
            }
            catch (Exception ex)
            {
                CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Format("Main.Pool.RefreshFailedFormat", ex.Message),
                    LocalizationService.Get("Main.Common.Error"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BrowsePoolFolderAt(int index)
        {
            if (index < 0 || index >= _allPools.Count) return;
            try
            {
                string dir = _allPools[index].Dir;
                if (!Directory.Exists(dir))
                {
                    CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Format("Main.Pool.FolderMissingFormat", dir),
                        LocalizationService.Get("Main.Common.Hint"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                RuntimeLog.Info($"浏览卡池文件夹：{_allPools[index].UniqueName}，目录={dir}");
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = "\"" + dir + "\"",
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                RuntimeLog.Error(ex, "浏览卡池文件夹失败");
                CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Format("Main.Pool.FolderOpenFailedFormat", ex.Message),
                    LocalizationService.Get("Main.Common.Error"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private bool _refreshingPools;
        private bool _pendingPoolRefresh;
        private bool _pendingPoolRefreshForce;

        /// <summary>
        /// 刷新卡池列表：扫描放到后台线程（卡池多、或在网络盘上时不再卡住 UI），
        /// 扫描完再回 UI 线程套用结果；同一时刻只允许一次刷新。
        /// 刷新期间来的请求会被记下来，结束后补跑一次 —— 否则「解锁 / 改名 / 删除」
        /// 这类改动可能正好撞上自动刷新而被丢掉，别的页面就不同步了。
        /// </summary>
        private async void RefreshPoolsKeepingSelection(bool forceRebuild)
        {
            if (_refreshingPools)
            {
                _pendingPoolRefresh = true;
                _pendingPoolRefreshForce |= forceRebuild;
                return;
            }

            _refreshingPools = true;

            var oldPools = _allPools;
            int oldCurrentIdx = _currentPoolIndex;

            try
            {
                PoolScanResult scan;
                try { scan = await Task.Run(() => ScanAllPoolsData()); }
                catch (Exception ex)
                {
                    RuntimeLog.Error(ex, "扫描卡池目录失败");
                    return;
                }

                ApplyScannedPools(oldPools, oldCurrentIdx, scan.Pools, scan.Meta, forceRebuild);
            }
            catch (Exception ex)
            {
                RuntimeLog.Error(ex, "刷新卡池列表失败");
            }
            finally
            {
                _refreshingPools = false;

                if (_pendingPoolRefresh)
                {
                    bool force = _pendingPoolRefreshForce;
                    _pendingPoolRefresh = false;
                    _pendingPoolRefreshForce = false;

                    Dispatcher.BeginInvoke(new Action(() => RefreshPoolsKeepingSelection(force)),
                        DispatcherPriority.Background);
                }
            }
        }

        /// <summary>
        /// 判断「列表里显示的东西」有没有变（名字 / 锁状态 / 条目数 / 封面）。
        /// 变了就必须重建按钮，否则会出现「已经取消加密，但主页还显示锁图标」这类不同步。
        /// </summary>
        private static bool PoolsVisualChanged(List<PoolInfo> oldPools, List<PoolInfo> newPools)
        {
            if (oldPools.Count != newPools.Count) return true;

            for (int i = 0; i < oldPools.Count; i++)
            {
                var a = oldPools[i];
                var b = newPools[i];
                if (!string.Equals(a.UniqueName, b.UniqueName, StringComparison.Ordinal)) return true;
                if (a.IsLocked != b.IsLocked) return true;
                if (a.NeedsUnlock != b.NeedsUnlock) return true;
                if (a.ItemCount != b.ItemCount) return true;
                if (!string.Equals(a.CoverPath ?? "", b.CoverPath ?? "", StringComparison.OrdinalIgnoreCase)) return true;
            }

            return false;
        }

        /// <summary>3.81：用一次扫描的元数据替换内存缓存。</summary>
        private void ApplyPoolMeta(Dictionary<string, PoolListMeta> meta)
        {
            _poolMeta.Clear();
            if (meta == null) return;
            foreach (var kv in meta) _poolMeta[kv.Key] = kv.Value;
        }

        private void ApplyScannedPools(List<PoolInfo> oldPools, int oldCurrentIdx,
                                       List<PoolInfo> newPools, Dictionary<string, PoolListMeta> newMeta,
                                       bool forceRebuild)
        {
            ApplyPoolMeta(newMeta);

            var oldDirs = oldPools.Select(p => p.Dir).ToList();
            string lastDir = App.LastSelectedPoolDir;

            var newDirs = newPools.Select(p => p.Dir).ToList();
            bool sameDirs = oldDirs.Count == newDirs.Count
                && oldDirs.Zip(newDirs, (a, b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase)).All(x => x);

            if (sameDirs && !forceRebuild)
            {
                string curDir = (oldCurrentIdx >= 0 && oldCurrentIdx < oldPools.Count) ? oldPools[oldCurrentIdx].Dir : null;
                _allPools = newPools;

                if (!string.IsNullOrEmpty(curDir))
                {
                    int newIdx = _allPools.FindIndex(p => string.Equals(p.Dir, curDir, StringComparison.OrdinalIgnoreCase));
                    if (newIdx >= 0)
                    {
                        _currentPoolIndex = newIdx;
                        var curPool = _allPools[newIdx];

                        bool contentChanged = false;
                        if (oldCurrentIdx >= 0 && oldCurrentIdx < oldPools.Count)
                        {
                            string oldHash = oldPools[oldCurrentIdx].ContentHash ?? "";
                            string newHash = curPool.ContentHash ?? "";
                            contentChanged = !string.Equals(oldHash, newHash, StringComparison.Ordinal);
                        }
                        if (contentChanged)
                        {
                            Engine.ResetDrawnIndices();
                        }

                        try { if (PoolArchive.NeedsUnpack(curPool.Dir)) PoolArchive.UnpackFromArchive(curPool.Dir); } catch { }

                        // ★ 目录集合没变也可能「显示内容」变了（取消加密、改名、换封面…），
                        //   这时必须重建按钮，否则主页会一直显示旧的锁图标 / 旧名字。
                        if (PoolsVisualChanged(oldPools, newPools)
                            || !string.Equals(ComputeThumbSignature(), _lastThumbSignature, StringComparison.Ordinal))
                        {
                            UpdateUIState();
                            UpdatePoolUI();
                        }

                        LoadPersonalizationForPool(curPool);
                        UpdatePoolBackground(curPool);
                        ApplyPoolUiState();
                        UpdateDrawCountDisplay();
                        try { LoadCoverForPool(curPool); } catch { }
                        return;
                    }
                }

                UpdateUIState();
                var order = NavigationOrder();
                for (int k = 0; k < order.Count; k++)
                {
                    if (_allPools[order[k]].ItemCount > 0) { SelectPool(order[k]); break; }
                }
                UpdateDrawCountDisplay();
                return;
            }

            _allPools = newPools;
            UpdateUIState();

            if (!string.IsNullOrEmpty(lastDir))
            {
                int idx = _allPools.FindIndex(p => string.Equals(p.Dir, lastDir, StringComparison.OrdinalIgnoreCase));
                int oldLastIdx = oldPools.FindIndex(p => string.Equals(p.Dir, lastDir, StringComparison.OrdinalIgnoreCase));
                if (idx >= 0)
                {
                    if (idx != _currentPoolIndex || forceRebuild)
                    {
                        _currentPoolIndex = idx;

                        if (oldLastIdx >= 0 && oldLastIdx < oldPools.Count)
                        {
                            string oldHash = oldPools[oldLastIdx].ContentHash ?? "";
                            string newHash = _allPools[idx].ContentHash ?? "";
                            if (!string.Equals(oldHash, newHash, StringComparison.Ordinal))
                                Engine.ResetDrawnIndices();
                        }

                        UpdatePoolUI();
                        try { LoadCoverForPool(_allPools[idx]); } catch { }
                        LoadPersonalizationForPool(_allPools[idx]);
                        UpdatePoolBackground(_allPools[idx]);
                    }
                    else
                    {
                        UpdatePoolUI();
                        try { LoadCoverForPool(_allPools[idx]); } catch { }
                    }
                    UpdateDrawCountDisplay();
                    return;
                }
            }

            bool anySelected = false;
            if (_currentPoolIndex >= 0 && _currentPoolIndex < _allPools.Count)
            {
                if (string.Equals(_allPools[_currentPoolIndex].Dir, lastDir, StringComparison.OrdinalIgnoreCase))
                {
                    anySelected = true;
                }
            }

            if (!anySelected)
            {
                if (_allPools.Count > 0)
                {
                    int firstIdx = -1;
                    var visibleOrder = NavigationOrder();
                    for (int k = 0; k < visibleOrder.Count; k++)
                    {
                        if (_allPools[visibleOrder[k]].ItemCount > 0) { firstIdx = visibleOrder[k]; break; }
                    }
                    if (firstIdx < 0 && visibleOrder.Count > 0) firstIdx = visibleOrder[0];
                    if (firstIdx < 0) firstIdx = 0;
                    SelectPool(firstIdx);
                }
                else
                {
                    _currentPoolIndex = -1;
                    UpdatePoolUI();
                    GrayPlaceholder.Visibility = Visibility.Visible;
                    EmptyStatePanel.Visibility = Visibility.Visible;
                    DisplayImage.Visibility = Visibility.Collapsed;
                    HideDefaultCoverName();
                    App.LastSelectedPoolDir = "";
                    App.LastSelectedPoolName = "";
                    App.SaveSettings();
                }
            }
            UpdateDrawCountDisplay();
        }

        private bool TryQuickLoadLastPool()
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                string dir = App.LastSelectedPoolDir;
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return false;
                var pool = LoadSinglePoolFromDirStatic(dir, new HashSet<string>(StringComparer.OrdinalIgnoreCase), null);
                if (pool == null) return false;
                _allPools.Clear();
                _allPools.Add(pool);
                try { ApplyPoolMeta(PoolListMeta.BuildAll(_allPools)); } catch { }
                UpdateUIState();
                SelectPool(0);
                return true;
            }
            finally
            {
                watch.Stop();
                if (App.EnableStartupProbe)
                    RuntimeLog.Info($"[Startup] QuickLoadPool={watch.ElapsedMilliseconds}ms");
            }
        }

        private bool RestoreLastSelection()
        {
            if (!string.IsNullOrEmpty(App.LastSelectedPoolDir))
            {
                int idx = _allPools.FindIndex(p => p.Dir == App.LastSelectedPoolDir);
                if (idx >= 0) { SelectPool(idx); return true; }
            }
            if (!string.IsNullOrEmpty(App.LastSelectedPoolName))
            {
                int idx = _allPools.FindIndex(p => p.UniqueName == App.LastSelectedPoolName || p.Name == App.LastSelectedPoolName);
                if (idx >= 0) { SelectPool(idx); return true; }
            }
            return false;
        }

        /// <summary>卡池解析缓存：目录 → (文件戳, 解析结果)，文件没变就不重复解析。</summary>
        private static readonly Dictionary<string, (string Stamp, PoolInfo Pool)> PoolScanCache =
            new Dictionary<string, (string, PoolInfo)>(StringComparer.OrdinalIgnoreCase);

        /// <summary>3.67.1：扫描串行化。后台刷新与手动刷新（F5 / 菜单 / 测试兜底）可能同时调用，
        /// 两边一起写 <see cref="PoolScanCache"/> 会抛「集合已被修改」并让扫描结果变成空列表。</summary>
        private static readonly object PoolScanLock = new object();

        /// <summary>用数据文件 / 封面 / 个性化文件的时间戳与大小做「是否变化」的快速判断。</summary>
        private static string ComputePoolStamp(string dir)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var name in new[] { "data.txt", "data.lock", "data.zip", "personalization.json", "gacha_settings.ini" })
            {
                try
                {
                    var fi = new FileInfo(Path.Combine(dir, name));
                    sb.Append(name).Append('=')
                      .Append(fi.Exists ? fi.LastWriteTimeUtc.Ticks + ":" + fi.Length : "-")
                      .Append(';');
                }
                catch { }
            }

            try
            {
                var covers = PoolCover.GetCoverFiles(dir);
                sb.Append("covers=").Append(string.Join(",", covers));
            }
            catch { }

            // 新版受保护池：把签名清单中的文件与受保护目录的额外文件元数据纳入缓存键，
            // 外部改动封面 / 个性化等受保护文件时能触发重新扫描与验签。
            try
            {
                string protectionStamp = PoolProtection.BuildFileSystemStamp(dir);
                if (!string.IsNullOrEmpty(protectionStamp))
                    sb.Append("protect=").Append(protectionStamp);
            }
            catch { }

            return sb.ToString();
        }

        /// <summary>3.81：一次扫描的产物：卡池列表 + 列表元数据。</summary>
        private sealed class PoolScanResult
        {
            public List<PoolInfo> Pools = new List<PoolInfo>();
            public Dictionary<string, PoolListMeta> Meta =
                new Dictionary<string, PoolListMeta>(StringComparer.OrdinalIgnoreCase);
        }

        private static PoolScanResult ScanAllPoolsData(List<string> errors = null)
        {
            // 扫描会读写静态缓存，必须串行（见 PoolScanLock）
            lock (PoolScanLock)
            {
                var result = new PoolScanResult();
                result.Pools = ScanAllPoolsDataCore(errors);
                try { result.Meta = PoolListMeta.BuildAll(result.Pools); }
                catch (Exception ex) { RuntimeLog.Error(ex, "构建卡池列表元数据失败"); }
                return result;
            }
        }

        private static List<PoolInfo> ScanAllPoolsDataCore(List<string> errors)
        {
            var result = new List<PoolInfo>();
            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var baseDir in App.SearchDirectories)
            {
                if (!Directory.Exists(baseDir)) continue;
                RuntimeLog.Info($"扫描卡池目录：{baseDir}");

                IEnumerable<string> dirs;
                try { dirs = Directory.GetDirectories(baseDir); }
                catch (Exception ex)
                {
                    errors?.Add(LocalizationService.Format("Main.Pool.ReadDirFailedFormat", baseDir, ex.Message));
                    RuntimeLog.Error(ex, $"读取卡池目录失败：{baseDir}");
                    continue;
                }

                foreach (var dir in dirs.OrderBy(d => d))
                {
                    string stamp = ComputePoolStamp(dir);
                    bool fromCache = PoolScanCache.TryGetValue(dir, out var entry) && entry.Stamp == stamp;
                    PoolInfo pool;

                    if (fromCache)
                    {
                        pool = entry.Pool;
                    }
                    else
                    {
                        pool = LoadSinglePoolFromDirStatic(dir, new HashSet<string>(StringComparer.OrdinalIgnoreCase), errors);
                        if (pool != null) PoolScanCache[dir] = (stamp, pool);
                    }

                    if (pool == null) continue;

                    // 唯一名称需要按本次扫描的完整列表重新分配（其它卡池可能改名/新增）
                    string unique = pool.Name;
                    int suffix = 2;
                    while (usedNames.Contains(unique))
                    {
                        unique = pool.Name + " [" + suffix + "]";
                        suffix++;
                    }
                    usedNames.Add(unique);
                    pool.UniqueName = unique;

                    result.Add(pool);
                    if (!fromCache)
                        RuntimeLog.Info($"读取卡池：{pool.UniqueName}，目录={pool.Dir}，条目={pool.ItemCount}，锁定={pool.IsLocked}，封面={(string.IsNullOrEmpty(pool.CoverPath) ? "无" : "有")}");
                }
            }
            try
            {
                var alive = new HashSet<string>(result.Select(p => p.Dir), StringComparer.OrdinalIgnoreCase);
                foreach (var key in PoolScanCache.Keys.ToList())
                {
                    if (!alive.Contains(key)) PoolScanCache.Remove(key);
                }
            }
            catch { }

            RuntimeLog.Info($"扫描卡池完成：{result.Count} 个（搜索目录 {App.SearchDirectories.Count} 个）");
            if (errors != null)
                foreach (var error in errors) RuntimeLog.Error("卡池读取：" + error);
            return result;
        }
        private static PoolInfo LoadSinglePoolFromDirStatic(string dir, HashSet<string> usedNames, List<string> errors = null)
        {
            try
            {
                string folderName = Path.GetFileName(dir);
                string poolName = folderName;
                string content = string.Empty;
                string lockFile = Path.Combine(dir, "data.lock");
                string zipFile = Path.Combine(dir, "data.zip");
                string txtFile = Path.Combine(dir, "data.txt");
                bool hasAnyDataFile = File.Exists(txtFile) || File.Exists(lockFile) || File.Exists(zipFile);
                if (!hasAnyDataFile) return null;

                if (File.Exists(lockFile) && PoolProtection.HasNewFormatContainer(dir))
                {
                    // 新版受保护池：验签 + 保护文件清单校验。失败时绝不回退到 data.txt/data.zip。
                    PoolProtectionError err = PoolProtection.TryReadProtected(
                        dir, out PoolProtectionPayload protectedPayload, out string protectionDetail);
                    if (err != PoolProtectionError.None)
                    {
                        RuntimeLog.Warn("受保护卡池读取失败：" + dir + "，原因=" + err + "，" + protectionDetail);
                        errors?.Add(LocalizationService.Format("Main.Pool.ReadPoolEmptyFormat", dir));
                        return null;
                    }

                    err = PoolProtectedFiles.VerifyAll(dir, protectedPayload, out string fileDetail);
                    if (err != PoolProtectionError.None)
                    {
                        RuntimeLog.Warn("受保护卡池校验失败：" + dir + "，原因=" + err + "，" + fileDetail);
                        errors?.Add(LocalizationService.Format("Main.Pool.ReadPoolEmptyFormat", dir));
                        return null;
                    }

                    if (protectedPayload.Format == PoolProtection.FormatVersion)
                    {
                        PoolProtectionError readError = PoolContentStore.TryReadData(
                            protectedPayload, out string decrypted, out string readDetail);
                        if (readError == PoolProtectionError.ContentLocked)
                        {
                            string lockedName = protectedPayload.Name;
                            string lockedUnique = lockedName;
                            int lockedSuffix = 2;
                            while (usedNames.Contains(lockedUnique))
                            {
                                lockedUnique = $"{lockedName} [{lockedSuffix}]";
                                lockedSuffix++;
                            }
                            usedNames.Add(lockedUnique);
                            RuntimeLog.Info($"受保护卡池需要解锁：{dir}，名称={lockedName}");
                            return new PoolInfo
                            {
                                Name = lockedName,
                                UniqueName = lockedUnique,
                                Dir = dir,
                                IsLocked = true,
                                NeedsUnlock = true,
                                ItemCount = 0,
                                CoverPath = ""
                            };
                        }
                        if (readError != PoolProtectionError.None)
                        {
                            RuntimeLog.Warn("受保护卡池名单解密失败：" + dir + "，原因=" + readError + "，" + readDetail);
                            errors?.Add(LocalizationService.Format("Main.Pool.ReadPoolEmptyFormat", dir));
                            return null;
                        }
                        content = decrypted;
                    }
                    else
                    {
                        content = protectedPayload.Data;
                    }
                    poolName = protectedPayload.Name;
                }
                else
                {
                    try { content = PoolArchive.ReadDataTxtFromArchive(dir); }
                    catch (Exception ex) { errors?.Add(LocalizationService.Format("Main.Pool.ReadPoolFailedFormat", dir, ex.Message)); }
                }

                if (string.IsNullOrEmpty(content))
                {
                    errors?.Add(LocalizationService.Format("Main.Pool.ReadPoolEmptyFormat", dir));
                    return null;
                }
                bool isLocked = File.Exists(lockFile);

                string uniqueName = poolName;
                int suffix = 2;
                while (usedNames.Contains(uniqueName)) { uniqueName = $"{poolName} [{suffix}]"; suffix++; }
                usedNames.Add(uniqueName);

                var pool = new PoolInfo { Name = poolName, UniqueName = uniqueName, Dir = dir, IsLocked = isLocked };
                var lines = content.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.RemoveEmptyEntries).ToList();
                if (lines.Count > 0)
                {
                    pool.Headers = lines[0].Split(new[] { ' ', '\t', '\u3000' }, StringSplitOptions.RemoveEmptyEntries).ToList();
                    int probIndex = PoolTextRules.IndexOfProbability(pool.Headers);
                    pool.HasProbability = probIndex >= 0;

                    for (int i = 1; i < lines.Count; i++)
                    {
                        var parts = lines[i].Split(new[] { ' ', '\t', '\u3000' }, StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length == 0) continue;
                        var item = new DrawItem { Fields = parts.ToList() };
                        if (pool.HasProbability && probIndex < parts.Length)
                            item.Probability = ParseProbabilitySafeStatic(parts[probIndex]);
                        pool.Items.Add(item);
                    }
                }

                // ★ 主界面要播放原始封面（GIF / 视频），批注层单独叠在上面；
                //   不能拿 cover_preview.png（静态合成图），否则动画封面会被定格。
                string originalCover = PoolCover.GetOriginalCoverPathForDisplay(dir);
                if (!string.IsNullOrEmpty(originalCover)) pool.CoverPath = originalCover;
                else
                {
                    var covers = PoolCover.GetCoverFilesForDisplay(dir);
                    if (covers.Length > 0) pool.CoverPath = covers[0];
                }

                pool.ItemCount = pool.Items.Count;
                pool.ContentHash = ComputeContentHash(content);

                return pool;
            }
            catch (Exception ex)
            {
                errors?.Add(LocalizationService.Format("Main.Pool.ReadPoolFailedFormat", dir, ex.Message));
                return null;
            }
        }

        private static string ComputeContentHash(string content)
        {
            if (string.IsNullOrEmpty(content)) return "";
            try
            {
                string normalized = content.Replace("\r\n", "\n").Replace("\r", "\n").Trim();
                using (var sha = System.Security.Cryptography.SHA256.Create())
                {
                    var bytes = System.Text.Encoding.UTF8.GetBytes(normalized);
                    var hash = sha.ComputeHash(bytes);
                    var sb = new System.Text.StringBuilder(hash.Length * 2);
                    foreach (var b in hash) sb.Append(b.ToString("x2"));
                    return sb.ToString();
                }
            }
            catch { return ""; }
        }

        private static double ParseProbabilitySafeStatic(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return 0;
            string s = raw.Trim();
            bool hasPercent = s.EndsWith("%");
            if (hasPercent) s = s.TrimEnd('%').Trim();
            if (!double.TryParse(s, out double v)) return 0;
            return hasPercent ? v / 100.0 : v;
        }

        private void ShowSyncingIndicator(bool show)
        {
            if (SyncIndicator == null) return;
            SyncIndicator.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            try
            {
                if (_syncStoryboard == null) _syncStoryboard = (Storyboard)FindResource("SyncRingStoryboard");
                if (show) { try { _syncStoryboard.Stop(this); } catch { } _syncStoryboard.Begin(this, true); }
                else { try { _syncStoryboard.Stop(this); } catch { } try { _syncStoryboard.Remove(this); } catch { } }
            }
            catch { }
        }

        private System.Windows.Threading.DispatcherTimer _poolWatchTimer;
        private string _lastPoolSignature = "";
        // 3.77.0-snapshot-4：缩略图设置快照（模式/圆角/名字/颜色），用来判断卡片要不要重建
        private string _lastThumbSignature = "";

        // ------------------------------------------------------------------
        // 3.81：卡池列表的搜索 / 排序 / 筛选 / 收藏
        // ------------------------------------------------------------------
        private readonly Dictionary<string, PoolListMeta> _poolMeta =
            new Dictionary<string, PoolListMeta>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Button> _poolButtons =
            new Dictionary<string, Button>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, TextBlock> _poolStarMarks =
            new Dictionary<string, TextBlock>(StringComparer.OrdinalIgnoreCase);
        private readonly List<int> _visibleIndices = new List<int>();
        private bool _visibleIndicesReady;
        /// <summary>3.81：列表顶部当前是否有「当前卡池不在筛选结果内」提示条。</summary>
        private bool _hiddenTipShown;
        private readonly Dictionary<string, long> _lastUsedWritten =
            new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        private PoolListFilter _poolFilter = new PoolListFilter();
        /// <summary>3.81：筛选面板的草稿条件 —— 勾选只改这里，点「应用」才写回 <see cref="_poolFilter"/>。</summary>
        private PoolListFilter _filterDraft = new PoolListFilter();
        private string _lastCardSignature = "";
        private DispatcherTimer _poolSettingsSaveTimer;

        /// <summary>3.81：搜索词变化（SearchBox 防抖后回调）。</summary>
        private void PoolSearchBox_SearchChanged(string text)
        {
            string query = (text ?? "").Trim();
            if (string.Equals(_poolFilter.Query, query, StringComparison.Ordinal)) return;
            _poolFilter.Query = query;
            UpdateUIState(resetCover: false);
        }

        /// <summary>3.81：把 App 里的排序 / 筛选设置搬到内存条件里（启动与从设置页返回时调用）。</summary>
        private void LoadPoolListSettings()
        {
            try
            {
                _poolFilter.SortKey = App.PoolSortKey switch
                {
                    "lastused" => PoolSortKey.LastUsed,
                    "modified" => PoolSortKey.Modified,
                    "custom" => PoolSortKey.Custom,
                    _ => PoolSortKey.Name,
                };
                _poolFilter.SortDescending = App.PoolSortDescending;

                _poolFilter.OnlyStarred = App.PoolFilterStarred;
                _poolFilter.Enabled = App.PoolFilterEnabled;
                _poolFilter.LockedMode = Math.Max(0, Math.Min(2, App.PoolFilterLocked));
                _poolFilter.OnlyProbability = App.PoolFilterProbability;
                _poolFilter.Rules = ParseRuleFilter(App.PoolFilterRules);
                _poolFilter.Time = ParseTimeFilter(App.PoolFilterTime);
                _poolFilter.Months.Clear();
                _poolFilter.Months.AddRange(ParseMonths(App.PoolFilterMonths));
            }
            catch { }
        }

        private static PoolRuleFilter ParseRuleFilter(string raw)
        {
            var result = PoolRuleFilter.None;
            if (string.IsNullOrWhiteSpace(raw)) return result;

            foreach (string token in raw.Split(new[] { '+', ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                switch (token.Trim().ToLowerInvariant())
                {
                    case "starrail": result |= PoolRuleFilter.StarRail; break;
                    case "baold": result |= PoolRuleFilter.BAOld; break;
                    case "banew": result |= PoolRuleFilter.BANew; break;
                    case "plain": result |= PoolRuleFilter.Plain; break;
                }
            }
            return result;
        }

        private static string FormatRuleFilter(PoolRuleFilter rules)
        {
            if (rules == PoolRuleFilter.None) return "";
            var parts = new List<string>();
            if ((rules & PoolRuleFilter.StarRail) != 0) parts.Add("starrail");
            if ((rules & PoolRuleFilter.BAOld) != 0) parts.Add("baold");
            if ((rules & PoolRuleFilter.BANew) != 0) parts.Add("banew");
            if ((rules & PoolRuleFilter.Plain) != 0) parts.Add("plain");
            return string.Join("+", parts);
        }

        private static PoolTimeFilter ParseTimeFilter(string raw)
        {
            var result = PoolTimeFilter.None;
            if (string.IsNullOrWhiteSpace(raw)) return result;

            foreach (string token in raw.Split(new[] { '+', ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                switch (token.Trim().ToLowerInvariant())
                {
                    case "today": result |= PoolTimeFilter.Today; break;
                    case "yesterday": result |= PoolTimeFilter.Yesterday; break;
                    case "7d": result |= PoolTimeFilter.Within7Days; break;
                    case "30d": result |= PoolTimeFilter.Within30Days; break;
                }
            }
            return result;
        }

        private static string FormatTimeFilter(PoolTimeFilter time)
        {
            if (time == PoolTimeFilter.None) return "";
            var parts = new List<string>();
            if ((time & PoolTimeFilter.Today) != 0) parts.Add("today");
            if ((time & PoolTimeFilter.Yesterday) != 0) parts.Add("yesterday");
            if ((time & PoolTimeFilter.Within7Days) != 0) parts.Add("7d");
            if ((time & PoolTimeFilter.Within30Days) != 0) parts.Add("30d");
            return string.Join("+", parts);
        }

        private static List<string> ParseMonths(string raw)
        {
            var list = new List<string>();
            if (string.IsNullOrWhiteSpace(raw)) return list;

            foreach (string token in raw.Split(new[] { ';', ',', '+' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string month = token.Trim();
                if (month.Length == 7 && month[4] == '-') list.Add(month);
            }
            return list;
        }

        /// <summary>3.81：筛选 / 排序变化后延迟合并写一次设置，避免连续勾选时反复写盘。</summary>
        private void SchedulePoolSettingsSave()
        {
            try
            {
                if (_poolSettingsSaveTimer == null)
                {
                    _poolSettingsSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
                    _poolSettingsSaveTimer.Tick += (s, e) =>
                    {
                        _poolSettingsSaveTimer.Stop();
                        SavePoolListSettings();
                    };
                }
                _poolSettingsSaveTimer.Stop();
                _poolSettingsSaveTimer.Start();
            }
            catch { }
        }

        private void SavePoolListSettings()
        {
            try
            {
                App.PoolSortKey = _poolFilter.SortKey switch
                {
                    PoolSortKey.LastUsed => "lastused",
                    PoolSortKey.Modified => "modified",
                    PoolSortKey.Custom => "custom",
                    _ => "name",
                };
                App.PoolSortDescending = _poolFilter.SortDescending;
                App.PoolFilterStarred = _poolFilter.OnlyStarred;
                App.PoolFilterEnabled = _poolFilter.Enabled;
                App.PoolFilterLocked = _poolFilter.LockedMode;
                App.PoolFilterProbability = _poolFilter.OnlyProbability;
                App.PoolFilterRules = FormatRuleFilter(_poolFilter.Rules);
                App.PoolFilterTime = FormatTimeFilter(_poolFilter.Time);
                App.PoolFilterMonths = string.Join(";", _poolFilter.Months);
                App.SaveSettings();
            }
            catch { }
        }

        /// <summary>按目录取元数据（找不到返回 null，调用方按 0 兜底）。</summary>
        private PoolListMeta FindPoolMeta(string dir) => PoolListMeta.Find(_poolMeta, dir);

        /// <param name="resetCover">
        /// 是否重置封面显示。**只有列表整体换掉（首扫 / 刷新 / 恢复上次卡池）才需要**；
        /// 搜索、排序、筛选、收藏只是重排列表，重置封面会让当前卡池的封面 / 视频被停掉后不再加载。
        /// </param>
        private void UpdateUIState(bool resetCover = true)
        {
            bool hasAnyPool = _allPools.Count > 0;
            GrayPlaceholder.Visibility = hasAnyPool ? Visibility.Collapsed : Visibility.Visible;
            EmptyStatePanel.Visibility = hasAnyPool ? Visibility.Collapsed : Visibility.Visible;

            // 无卡池时隐藏底部状态文字，并把抽取按钮变灰
            if (BottomStatsGrid != null)
                BottomStatsGrid.Visibility = hasAnyPool ? Visibility.Visible : Visibility.Collapsed;
            if (BtnDraw1 != null) BtnDraw1.IsEnabled = hasAnyPool;
            if (BtnDrawMulti != null) BtnDrawMulti.IsEnabled = hasAnyPool;

            if (resetCover)
            {
                try { if (_activeVideo != null) _activeVideo.Stop(); } catch { }
                DisplayImage.Visibility = Visibility.Collapsed;
                if (_activeVideo != null) _activeVideo.Visibility = Visibility.Collapsed;
                HideDefaultCoverName();
            }

            try
            {
                SyncDrawnCountToMeta();

                // 唯一一条链路：条件 → 可见集 → 重排 → 圆点与提示
                _visibleIndices.Clear();
                _visibleIndices.AddRange(PoolListQuery.Apply(_allPools, _poolMeta, _poolFilter));
                _visibleIndicesReady = true;

                EnsurePoolButtons();
                ArrangePoolButtons();
                UpdatePoolFilterBadge();
            }
            catch (Exception ex)
            {
                RuntimeLog.Error(ex, "主页：刷新卡池列表失败");
            }

            // 3.33：卡池列表重建后，其它主界面按钮也按当前背景模糊开关刷新样式
            ApplyAcrylicButtons(App.MainBackgroundBlur);
        }

        /// <summary>3.81：Ctrl+F 聚焦卡池搜索框（由 MainWindow 调用）。</summary>
        public bool FocusPoolSearch()
        {
            try
            {
                if (PoolSearchBox == null) return false;
                PoolSearchBox.FocusInput();
                return true;
            }
            catch { return false; }
        }

        /// <summary>3.81：把「本次已抽」同步到元数据（只对当前卡池有意义）。</summary>
        private void SyncDrawnCountToMeta()
        {
            int drawn = 0;
            try { drawn = Engine.DrawnCount; } catch { drawn = 0; }

            for (int i = 0; i < _allPools.Count; i++)
            {
                var meta = FindPoolMeta(_allPools[i].Dir);
                if (meta == null) continue;
                meta.DrawnCount = i == _currentPoolIndex ? drawn : 0;
            }
        }

        /// <summary>
        /// 3.81：卡片实例按目录缓存，池集合与「卡片内容签名」都没变就直接复用。
        /// 以前每次 UpdateUIState 都全量 new Button + 读盘 + 解码，搜索防抖一触发就卡。
        /// </summary>
        private void EnsurePoolButtons()
        {
            string signature = ComputeThumbSignature();

            bool sameDirs = _poolButtons.Count == _allPools.Count;
            if (sameDirs)
            {
                foreach (var pool in _allPools)
                {
                    if (!_poolButtons.ContainsKey(PoolListMeta.KeyOf(pool.Dir))) { sameDirs = false; break; }
                }
            }

            if (sameDirs && !string.Equals(_lastCardSignature, signature, StringComparison.Ordinal))
                sameDirs = false;

            if (sameDirs)
            {
                _lastCardSignature = signature;
                _lastThumbSignature = signature;
                return;
            }

            _poolButtons.Clear();
            _poolStarMarks.Clear();

            for (int i = 0; i < _allPools.Count; i++)
            {
                PoolInfo pool = _allPools[i];
                Button btn = new Button { Tag = i };

                // 3.77：缩略图卡片（整卡圆角 / 悬浮主题框 / 选中呼吸渐变）优先
                if (!TryBuildThumbCard(btn, pool, i))
                {
                    // 3.80.0-Snapshot-3：缩略图卡片装配到一半失败时，清掉它留下的本地值，
                    // 否则纯文字卡片会沿用「透明背景 / 0 边框 / 0 最小高度」而显示异常。
                    btn.ClearValue(Control.BackgroundProperty);
                    btn.ClearValue(Control.BorderThicknessProperty);
                    btn.ClearValue(FrameworkElement.MinHeightProperty);
                    btn.ClearValue(ContentControl.ContentProperty);
                    btn.Content = BuildPoolButtonContent(pool);
                    btn.Style = (Style?)TryFindResource(App.MainBackgroundBlur ? "AcrylicPoolButtonStyle" : "PoolButtonStyle")
                                ?? (Style?)TryFindResource("PoolButtonStyle");
                    // 3.77.0-snapshot-7：默认（纯文本）卡片同样按缩略图设置里的圆角渲染
                    double textRadius = PoolCover.GetThumbRadius(pool.Dir);
                    SetCardRadius(btn, new CornerRadius(textRadius));
                    btn.ApplyTemplate();
                }

                btn.Click += BtnPool_Click;
                AttachTouchContextMenu(btn);
                btn.ContextMenu = BuildPoolContextMenu(i);

                string key = PoolListMeta.KeyOf(pool.Dir);
                _poolButtons[key] = btn;

                // 3.82.1-Snapshot-4：建卡即写入选中态。卡片重建（扫描套用 / 搜索 / 筛选 / 语言切换）后
                // 不必等下一次重排，目标卡片立刻是「选中粗蓝框」而不是悬浮细框。
                SetIsSelected(btn, i == _currentPoolIndex);

                // 3.81：星标不放进卡片（会被卡片圆角裁掉，也会让缩略图卡与文字卡错位），
                // 由 ArrangePoolButtons 放到卡片左侧的 18px 空白里
                _poolStarMarks[key] = BuildStarMark(FindPoolMeta(pool.Dir)?.Starred ?? false);
            }

            // 3.81：这次建卡用的签名记下来，下次比较用（只在真正重建时算一次）
            _lastCardSignature = signature;
            _lastThumbSignature = signature;
        }

        /// <summary>3.81：按可见集重排按钮（复用实例，只 Clear + Add）。</summary>
        private void ArrangePoolButtons()
        {
            // 上一轮的「星标 + 按钮」外层容器先拆开，按钮与星标实例要复用到新容器里
            var oldRows = PoolButtonsPanel.Children.OfType<Grid>().ToList();
            foreach (var row in oldRows) row.Children.Clear();
            PoolButtonsPanel.Children.Clear();

            if (_allPools.Count == 0) return;

            // 3.81：可见集里没有任何收藏池时，左侧不再为星标留白（收藏池存在时所有卡片统一右移，保证对齐）
            bool anyStarredVisible = _visibleIndices.Any(i => i >= 0 && i < _allPools.Count
                && (FindPoolMeta(_allPools[i].Dir)?.Starred ?? false));

            // 当前卡池被筛掉：列表顶部提示条（随列表滚动，不额外占固定行）
            _hiddenTipShown = _visibleIndices.Count > 0 && _currentPoolIndex >= 0 && _currentPoolIndex < _allPools.Count
                && !_visibleIndices.Contains(_currentPoolIndex);

            if (_hiddenTipShown)
            {
                string name = _allPools[_currentPoolIndex].UniqueName ?? "";
                PoolButtonsPanel.Children.Add(new TextBlock
                {
                    Text = LocalizationService.Format("Main.PoolList.SelectionHiddenFormat", name),
                    FontSize = 12,
                    Foreground = ThemeManager.GetBrush("Fg_888888"),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(2, 0, 2, 8),
                    Tag = "hiddenTip",
                });
            }

            foreach (int index in _visibleIndices)
            {
                if (index < 0 || index >= _allPools.Count) continue;
                string key = PoolListMeta.KeyOf(_allPools[index].Dir);
                if (!_poolButtons.TryGetValue(key, out Button? btn) || btn == null) continue;

                // 菜单里的回调捕获的是「_allPools 下标」，下标变了才重建菜单（搜索过滤不会变）
                int oldIndex = btn.Tag is int t ? t : -1;
                if (oldIndex != index)
                {
                    btn.Tag = index;
                    btn.ContextMenu = BuildPoolContextMenu(index);
                }

                SetIsSelected(btn, index == _currentPoolIndex);

                // 3.81：列表项 = 左侧 18px 星标列 + 卡片按钮。
                // 可见集里有收藏池时才留白，否则卡片直接占满；底部间距放在外层 Grid 上，
                // 星标在 18px 列里水平 + 垂直居中，与卡片中心对齐。
                btn.Margin = new Thickness(0);
                var row = new Grid { Background = Brushes.Transparent, Margin = new Thickness(0, 0, 0, 10) };

                if (anyStarredVisible)
                {
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                    if (_poolStarMarks.TryGetValue(key, out var star) && star != null)
                    {
                        Grid.SetColumn(star, 0);
                        row.Children.Add(star);
                    }

                    Grid.SetColumn(btn, 1);
                }

                row.Children.Add(btn);
                PoolButtonsPanel.Children.Add(row);
            }

            if (_visibleIndices.Count == 0)
                PoolButtonsPanel.Children.Add(BuildNoMatchPanel());

            // 3.81：重排后把选中项带回视口，否则用户会以为「筛选把当前卡池删了」
            if (_currentPoolIndex >= 0 && _visibleIndices.Contains(_currentPoolIndex))
            {
                try
                {
                    Dispatcher.BeginInvoke(new Action(EnsureSelectionVisible), DispatcherPriority.Background);
                }
                catch { }
            }
        }

        /// <summary>3.81：把当前选中卡池的卡片滚进视口。</summary>
        private void EnsureSelectionVisible()
        {
            try
            {
                if (_currentPoolIndex < 0) return;
                foreach (var child in PoolButtonsPanel.Children)
                {
                    // 3.81：列表项可能是「星标 + 按钮」的外层 Grid
                    var btn = child as Button ?? (child as Grid)?.Children.OfType<Button>().FirstOrDefault();
                    if (btn != null && btn.Tag is int idx && idx == _currentPoolIndex)
                    {
                        btn.BringIntoView();
                        return;
                    }
                }
            }
            catch { }
        }

        /// <summary>3.81：0 命中提示（与「一个卡池都没有」的空态区分开）。</summary>
        private UIElement BuildNoMatchPanel()
        {
            var panel = new StackPanel
            {
                Margin = new Thickness(0, 24, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
            };

            panel.Children.Add(new TextBlock
            {
                Text = LocalizationService.Get("Main.PoolList.NoMatch"),
                FontSize = 13,
                Foreground = ThemeManager.GetBrush("Fg_666666"),
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 6),
            });

            var clear = new Button
            {
                Content = LocalizationService.Get("Main.PoolList.ClearFilter"),
                FontSize = 13,
                Height = 26,
                Padding = new Thickness(8, 0, 8, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
                Style = TryFindResource("ReportLinkButtonStyle") as Style,
                Foreground = ThemeManager.GetBrush("Fl_0078D7"),
            };
            clear.Click += (s, e) => ClearAllPoolFilters();
            panel.Children.Add(clear);

            return panel;
        }

        /// <summary>3.81：清除搜索词 + 全部筛选条件（不重置排序）。</summary>
        private void ClearAllPoolFilters()
        {
            _poolFilter.Reset();
            try { PoolSearchBox.SetTextWithoutSearch(""); } catch { }
            UpdateUIState(resetCover: false);
            SchedulePoolSettingsSave();
        }

        /// <summary>3.81：刷新筛选按钮的圆点、可用状态与提示。</summary>
        private void UpdatePoolFilterBadge()
        {
            try
            {
                bool hasCondition = _poolFilter.Enabled && _poolFilter.HasConditions;
                bool hiddenSelection = _currentPoolIndex >= 0
                                       && _visibleIndices.Count > 0
                                       && !_visibleIndices.Contains(_currentPoolIndex);

                if (FilterBadge != null)
                {
                    FilterBadge.Visibility = hasCondition ? Visibility.Visible : Visibility.Collapsed;
                    FilterBadge.ToolTip = hiddenSelection && _currentPoolIndex >= 0 && _currentPoolIndex < _allPools.Count
                        ? LocalizationService.Format("Main.PoolList.SelectionHiddenFormat", _allPools[_currentPoolIndex].UniqueName ?? "")
                        : null;
                }

                if (BtnPoolFilter != null)
                {
                    var stats = BuildPoolFilterStats();
                    bool any = stats.HasAnyOption;
                    BtnPoolFilter.IsEnabled = any;
                    BtnPoolFilter.Opacity = any ? 1.0 : 0.45;
                    BtnPoolFilter.ToolTip = any
                        ? LocalizationService.Get("Main.PoolList.Filter")
                        : LocalizationService.Get("Main.PoolList.NoFilterable");
                }
            }
            catch { }
        }

        // ------------------------------------------------------------------
        // 3.81：排序 / 筛选面板（Popup 内容全部用代码生成，数量与类型是动态的）
        // ------------------------------------------------------------------
        private void BtnPoolSort_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (PoolFilterPopup != null) PoolFilterPopup.IsOpen = false;
                if (PoolSortPopup != null)
                {
                    PoolSortPopup.PlacementTarget = BtnPoolSort;
                    BuildPoolSortPanel();
                    PoolSortPopup.IsOpen = true;
                }
            }
            catch { }
        }

        private void BtnPoolFilter_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (PoolSortPopup != null) PoolSortPopup.IsOpen = false;
                if (PoolFilterPopup != null)
                {
                    // 3.81：每次打开都从「已应用的条件」复制一份草稿，关闭面板即丢弃
                    _filterDraft = _poolFilter.Clone();
                    if (ChkPoolFilterEnabled != null) ChkPoolFilterEnabled.IsChecked = _filterDraft.Enabled;

                    PoolFilterPopup.PlacementTarget = BtnPoolFilter;
                    BuildPoolFilterPanel();
                    PoolFilterPopup.IsOpen = true;
                }
            }
            catch { }
        }

        private void ClearPoolFilter_Click(object sender, RoutedEventArgs e)
        {
            // 3.81：「清除筛选」直接清空条件并生效（搜索词一并清空）
            _filterDraft.Reset();
            _filterDraft.Enabled = true;
            if (ChkPoolFilterEnabled != null) ChkPoolFilterEnabled.IsChecked = true;

            _poolFilter.CopyFrom(_filterDraft);
            _poolFilter.Query = "";
            try { PoolSearchBox.SetTextWithoutSearch(""); } catch { }

            UpdateUIState(resetCover: false);
            try { BuildPoolFilterPanel(); } catch { }
            SchedulePoolSettingsSave();
        }

        private void ApplyPoolFilter_Click(object sender, RoutedEventArgs e)
        {
            ApplyFilterDraft();
        }

        /// <summary>3.81：把草稿条件写回实际条件并刷新列表（搜索词仍由输入框实时控制）。</summary>
        private void ApplyFilterDraft()
        {
            try
            {
                _filterDraft.Enabled = ChkPoolFilterEnabled == null || ChkPoolFilterEnabled.IsChecked == true;

                _poolFilter.CopyFrom(_filterDraft);
                UpdateUIState(resetCover: false);
                SchedulePoolSettingsSave();

                if (PoolFilterPopup != null) PoolFilterPopup.IsOpen = false;
            }
            catch (Exception ex)
            {
                RuntimeLog.Error(ex, "主页：应用筛选失败");
            }
        }

        private void PoolFilterEnabled_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_filterDraft == null) return;
                _filterDraft.Enabled = ChkPoolFilterEnabled == null || ChkPoolFilterEnabled.IsChecked == true;

                // 关闭时下方选项全部置灰、清除按钮不可点，所以整块重建一次
                BuildPoolFilterPanel();
            }
            catch { }
        }

        private void OnPoolSortChanged()
        {
            UpdateUIState(resetCover: false);
            try { BuildPoolSortPanel(); } catch { }
            SchedulePoolSettingsSave();
        }

        /// <summary>3.81：勾选只改草稿，不刷新列表；只有时间联动 / 加密互斥需要重建面板。</summary>
        private void OnPoolFilterChanged(bool rebuild = false)
        {
            try
            {
                if (rebuild) BuildPoolFilterPanel();
                else if (BtnClearPoolFilter != null)
                    BtnClearPoolFilter.IsEnabled = _filterDraft.Enabled && _filterDraft.HasConditions;
            }
            catch { }
        }

        private void BuildPoolSortPanel()
        {
            var panel = PoolSortPanel;
            if (panel == null) return;

            panel.Children.Clear();
            panel.Children.Add(BuildPanelHeader(LocalizationService.Get("Main.PoolList.Sort")));

            AddSortRow(panel, "Main.PoolList.SortName", PoolSortKey.Name, "\uE8CB");
            AddSortRow(panel, "Main.PoolList.SortLastUsed", PoolSortKey.LastUsed, "\uE81C");
            AddSortRow(panel, "Main.PoolList.SortModified", PoolSortKey.Modified, "\uE70F");
            AddSortRow(panel, "Main.PoolList.SortCustom", PoolSortKey.Custom, "\uE8FD");

            panel.Children.Add(new Border
            {
                Height = 1,
                Background = ThemeManager.GetBrush("Ui.Separator"),
                Margin = new Thickness(0, 6, 0, 6),
            });

            bool custom = _poolFilter.SortKey == PoolSortKey.Custom;
            panel.Children.Add(BuildOptionRow(
                LocalizationService.Get("Main.PoolList.SortAscending"), "\uE70E",
                !_poolFilter.SortDescending, !custom,
                () => { _poolFilter.SortDescending = false; OnPoolSortChanged(); }));
            panel.Children.Add(BuildOptionRow(
                LocalizationService.Get("Main.PoolList.SortDescending"), "\uE70D",
                _poolFilter.SortDescending, !custom,
                () => { _poolFilter.SortDescending = true; OnPoolSortChanged(); }));
        }

        private void AddSortRow(StackPanel panel, string textKey, PoolSortKey key, string glyph)
        {
            panel.Children.Add(BuildOptionRow(
                LocalizationService.Get(textKey), glyph,
                _poolFilter.SortKey == key, true,
                () =>
                {
                    // 自定义排序：先弹窗排顺序，用户确认后才切换排序键
                    if (key == PoolSortKey.Custom) { BeginCustomOrder(); return; }

                    _poolFilter.SortKey = key;
                    // 默认方向：按名称升序；按最近使用 / 修改时间降序（用户随后可手动改）
                    _poolFilter.SortDescending = key != PoolSortKey.Name;

                    // 选完排序键就收起面板（升降序仍在面板里，切换时保持打开）
                    try { if (PoolSortPopup != null) PoolSortPopup.IsOpen = false; } catch { }

                    UpdateUIState(resetCover: false);
                    SchedulePoolSettingsSave();
                }));
        }

        /// <summary>3.81：进入自定义排序（先提示「会取消收藏置顶」，再打开弹窗）。</summary>
        private void BeginCustomOrder()
        {
            try { if (PoolSortPopup != null) PoolSortPopup.IsOpen = false; } catch { }

            try
            {
                bool hasStarred = _allPools.Any(p => FindPoolMeta(p.Dir)?.Starred == true);

                if (hasStarred && App.CustomOrderStarTip)
                {
                    bool dontAsk = false;
                    var result = CustomMessageBox.ShowConfirmWithCheckbox(
                        Window.GetWindow(this),
                        LocalizationService.Get("Main.PoolCustom.StarFirstTip"),
                        LocalizationService.Get("Main.PoolCustom.Title"),
                        LocalizationService.Get("Main.PoolCustom.StarFirstTipDontAsk"),
                        LocalizationService.Get("Main.PoolCustom.StarContinue"),
                        LocalizationService.Get("Main.Common.Cancel"),
                        out dontAsk);

                    if (dontAsk)
                    {
                        App.CustomOrderStarTip = false;
                        App.SaveSettings();
                    }

                    if (result != MessageBoxResult.Yes)
                    {
                        try { BuildPoolSortPanel(); } catch { }
                        return;
                    }
                }

                var dialog = new CustomOrderDialog(_allPools, _poolMeta) { Owner = Window.GetWindow(this) };
                if (dialog.ShowDialog() != true)
                {
                    try { BuildPoolSortPanel(); } catch { }
                    return;
                }

                // 用户刚排完，必须立刻可见：排序键自动切到「自定义」
                _poolFilter.SortKey = PoolSortKey.Custom;
                _poolFilter.SortDescending = false;
                UpdateUIState(resetCover: false);
                SchedulePoolSettingsSave();
            }
            catch (Exception ex)
            {
                RuntimeLog.Error(ex, "主页：打开自定义排序失败");
                try { Console.WriteLine("[custom-order] " + ex.GetType().Name + ": " + ex.Message); } catch { }
            }
        }

        private TextBlock BuildPanelHeader(string text)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = 12,
                Foreground = ThemeManager.GetBrush("Fg_888888"),
                Margin = new Thickness(4, 2, 4, 6),
            };
        }

        /// <summary>面板里的一行（可选图标 + 文字 + 右侧勾选图标）。</summary>
        private Button BuildOptionRow(string text, string glyph, bool selected, bool enabled, Action onClick)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var icon = new TextBlock
            {
                Text = glyph ?? "",
                FontFamily = App.IconFontFamily,
                FontSize = 13,
                Width = 18,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = selected ? ThemeManager.GetBrush("Fl_0078D7") : ThemeManager.GetBrush("Fg_666666"),
                // 没有图标的行也保留 18px 占位，保证所有行的文字左边缘对齐
            };
            Grid.SetColumn(icon, 0);
            grid.Children.Add(icon);

            var label = new TextBlock
            {
                Text = text,
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = selected ? ThemeManager.GetBrush("Fl_0078D7") : ThemeManager.GetBrush("Fg_333333"),
                FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
            };
            Grid.SetColumn(label, 1);
            grid.Children.Add(label);

            var check = new TextBlock
            {
                Text = "\uE73E",
                FontFamily = App.IconFontFamily,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 2, 0),
                Foreground = ThemeManager.GetBrush("Fl_0078D7"),
                Visibility = selected ? Visibility.Visible : Visibility.Collapsed,
            };
            Grid.SetColumn(check, 2);
            grid.Children.Add(check);

            var btn = new Button
            {
                Height = 32,
                Padding = new Thickness(8, 0, 6, 0),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Style = TryFindResource("ReportLinkButtonStyle") as Style,
                IsEnabled = enabled,
                Opacity = enabled ? 1.0 : 0.45,
                Content = grid,
                FocusVisualStyle = null,
            };
            btn.Click += (s, e) => { try { onClick(); } catch { } };
            return btn;
        }

        private void BuildPoolFilterPanel()
        {
            var panel = PoolFilterPanel;
            if (panel == null) return;

            panel.Children.Clear();
            var stats = BuildPoolFilterStats();
            bool any = false;

            // 收藏
            if (stats.Starred > 0 || _filterDraft.OnlyStarred)
            {
                panel.Children.Add(BuildPanelHeader(LocalizationService.Get("Main.PoolList.GroupStarred")));
                panel.Children.Add(BuildFilterRow("Main.PoolList.FilterStarred", stats.Starred,
                    _filterDraft.OnlyStarred, v => { _filterDraft.OnlyStarred = v; OnPoolFilterChanged(); }));
                any = true;
            }

            // 加密（两个独立复选框：都不勾 = 不限；都勾 = 也不限）
            if (stats.Locked > 0 || stats.Unlocked > 0 || _filterDraft.OnlyLocked || _filterDraft.OnlyUnlocked)
            {
                panel.Children.Add(BuildPanelHeader(LocalizationService.Get("Main.PoolList.GroupLocked")));
                if (stats.Locked > 0 || _filterDraft.OnlyLocked)
                {
                    panel.Children.Add(BuildFilterRow("Main.PoolList.FilterLocked", stats.Locked,
                        _filterDraft.OnlyLocked,
                        v =>
                        {
                            // 3.81：加密两项互斥单选（都不勾 = 不限）
                            _filterDraft.OnlyLocked = v;
                            if (v) _filterDraft.OnlyUnlocked = false;
                            OnPoolFilterChanged(rebuild: true);
                        }));
                }
                if (stats.Unlocked > 0 || _filterDraft.OnlyUnlocked)
                {
                    panel.Children.Add(BuildFilterRow("Main.PoolList.FilterUnlocked", stats.Unlocked,
                        _filterDraft.OnlyUnlocked,
                        v =>
                        {
                            _filterDraft.OnlyUnlocked = v;
                            if (v) _filterDraft.OnlyLocked = false;
                            OnPoolFilterChanged(rebuild: true);
                        }));
                }
                any = true;
            }

            // 抽取方式
            if (stats.Probability > 0 || _filterDraft.OnlyProbability)
            {
                panel.Children.Add(BuildPanelHeader(LocalizationService.Get("Main.PoolList.GroupProbability")));
                panel.Children.Add(BuildFilterRow("Main.PoolList.FilterProbability", stats.Probability,
                    _filterDraft.OnlyProbability, v => { _filterDraft.OnlyProbability = v; OnPoolFilterChanged(); }));
                any = true;
            }

            // 抽卡规则（多选 = 并集；普通抽取与三种预设并列）
            if (stats.StarRail > 0 || stats.BAOld > 0 || stats.BANew > 0 || stats.Plain > 0
                || _filterDraft.Rules != PoolRuleFilter.None)
            {
                panel.Children.Add(BuildPanelHeader(LocalizationService.Get("Main.PoolList.GroupRules")));
                AddRuleRow(panel, "Advanced.Preset.StarRail", stats.StarRail, PoolRuleFilter.StarRail);
                AddRuleRow(panel, "Advanced.Preset.BAOld", stats.BAOld, PoolRuleFilter.BAOld);
                AddRuleRow(panel, "Advanced.Preset.BANew", stats.BANew, PoolRuleFilter.BANew);
                AddRuleRow(panel, "Main.PoolList.FilterRulePlain", stats.Plain, PoolRuleFilter.Plain);
                any = true;
            }

            // 抽取时间（今天 / 昨天 / 7 天内 / 30 天内 / 具体月份）
            if (stats.Today > 0 || stats.Yesterday > 0 || stats.Within7Days > 0 || stats.Within30Days > 0
                || stats.MonthOrder.Count > 0
                || _filterDraft.Time != PoolTimeFilter.None || _filterDraft.Months.Count > 0)
            {
                panel.Children.Add(BuildPanelHeader(LocalizationService.Get("Main.PoolList.GroupTime")));

                AddTimeRow(panel, "Main.PoolList.FilterToday", stats.Today, PoolTimeFilter.Today);
                AddTimeRow(panel, "Main.PoolList.FilterYesterday", stats.Yesterday, PoolTimeFilter.Yesterday);
                AddTimeRow(panel, "Main.PoolList.FilterWithin7Days", stats.Within7Days, PoolTimeFilter.Within7Days);
                AddTimeRow(panel, "Main.PoolList.FilterWithin30Days", stats.Within30Days, PoolTimeFilter.Within30Days);

                foreach (string month in stats.MonthOrder)
                    AddMonthRow(panel, month, stats.Months.TryGetValue(month, out int c) ? c : 0);

                any = true;
            }

            if (!any)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = LocalizationService.Get("Main.PoolList.NoFilterable"),
                    FontSize = 13,
                    Foreground = ThemeManager.GetBrush("Fg_888888"),
                    Margin = new Thickness(4, 8, 4, 8),
                    TextWrapping = TextWrapping.Wrap,
                });
            }

            if (BtnClearPoolFilter != null)
                BtnClearPoolFilter.IsEnabled = _filterDraft.Enabled && _filterDraft.HasConditions;
        }

        private void AddRuleRow(StackPanel panel, string textKey, int count, PoolRuleFilter flag)
        {
            bool selected = (_filterDraft.Rules & flag) != 0;
            if (count <= 0 && !selected) return;

            panel.Children.Add(BuildFilterRow(textKey, count, selected, v =>
            {
                if (v) _filterDraft.Rules |= flag;
                else _filterDraft.Rules &= ~flag;
                OnPoolFilterChanged();
            }));
        }

        private void AddTimeRow(StackPanel panel, string textKey, int count, PoolTimeFilter flag)
        {
            bool selected = (_filterDraft.Time & flag) != 0;
            if (count <= 0 && !selected) return;

            panel.Children.Add(BuildFilterRow(textKey, count, selected, v =>
            {
                if (v) _filterDraft.Time |= flag;
                else _filterDraft.Time &= ~flag;

                // 3.81：近期范围是包含关系 —— 勾「7 天内」自动勾上今天/昨天，勾「30 天内」再带上 7 天内；
                // 反向取消时把更大范围一起取消，保证面板状态始终自洽。
                _filterDraft.Time = NormalizeTimeFilter(_filterDraft.Time, flag, v);
                OnPoolFilterChanged(rebuild: true);
            }));
        }

        private static PoolTimeFilter NormalizeTimeFilter(PoolTimeFilter time, PoolTimeFilter changed, bool on)
        {
            if (on)
            {
                if ((changed & PoolTimeFilter.Within7Days) != 0 || (changed & PoolTimeFilter.Within30Days) != 0)
                    time |= PoolTimeFilter.Today | PoolTimeFilter.Yesterday;
                if ((changed & PoolTimeFilter.Within30Days) != 0)
                    time |= PoolTimeFilter.Within7Days;
            }
            else
            {
                if ((changed & PoolTimeFilter.Today) != 0 || (changed & PoolTimeFilter.Yesterday) != 0)
                    time &= ~(PoolTimeFilter.Within7Days | PoolTimeFilter.Within30Days);
                if ((changed & PoolTimeFilter.Within7Days) != 0)
                    time &= ~PoolTimeFilter.Within30Days;
            }
            return time;
        }

        private void AddMonthRow(StackPanel panel, string month, int count)
        {
            bool selected = _filterDraft.Months.Contains(month);
            if (count <= 0 && !selected) return;

            panel.Children.Add(BuildFilterRowText(month, count, selected, v =>
            {
                if (v)
                {
                    if (!_filterDraft.Months.Contains(month)) _filterDraft.Months.Add(month);
                }
                else _filterDraft.Months.Remove(month);

                OnPoolFilterChanged();
            }));
        }

        /// <summary>筛选面板的一行：复选框 + 名称（数量）。整行可点，复选框自己显示勾选状态。</summary>
        private UIElement BuildFilterRow(string textKey, int count, bool isChecked, Action<bool> onToggle)
            => BuildFilterRowText(LocalizationService.Get(textKey), count, isChecked, onToggle);

        /// <summary>同上，但文字直接给定（月份选项用，如 2026-12）。</summary>
        private UIElement BuildFilterRowText(string text, int count, bool isChecked, Action<bool> onToggle)
        {
            var label = new TextBlock
            {
                Text = LocalizationService.Format("Main.PoolList.FilterOptionFormat", text, count),
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = isChecked ? ThemeManager.GetBrush("Fl_0078D7") : ThemeManager.GetBrush("Fg_333333"),
            };

            var box = new CheckBox
            {
                IsChecked = isChecked,
                Content = label,
                Height = 28,
                FontSize = 13,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Cursor = Cursors.Hand,
                // 3.81：总开关关闭时，下方所有选项置灰不可点
                IsEnabled = _filterDraft == null || _filterDraft.Enabled,
            };

            box.Click += (s, e) =>
            {
                try { onToggle(box.IsChecked == true); } catch { }
            };

            return box;
        }

        // ------------------------------------------------------------------
        // 3.81：筛选统计（打开面板前先扫一遍：只列真实存在的类型与数量）
        // ------------------------------------------------------------------
        private sealed class PoolFilterStats
        {
            public int Starred;
            public int Locked;
            public int Unlocked;
            public int Probability;
            public int StarRail;
            public int BAOld;
            public int BANew;
            public int Plain;

            // 3.81：抽取时间统计（今天 / 昨天 / 7 天内 / 30 天内 / 各月份，互不排斥、各自独立计数）
            public int Today;
            public int Yesterday;
            public int Within7Days;
            public int Within30Days;
            public readonly Dictionary<string, int> Months = new Dictionary<string, int>(StringComparer.Ordinal);
            public readonly List<string> MonthOrder = new List<string>();

            public bool HasAnyOption =>
                Starred > 0 || Locked > 0 || Unlocked > 0 || Probability > 0
                || StarRail > 0 || BAOld > 0 || BANew > 0 || Plain > 0
                || Today > 0 || Yesterday > 0 || Within7Days > 0 || Within30Days > 0 || Months.Count > 0;
        }

        private PoolFilterStats BuildPoolFilterStats()
        {
            var stats = new PoolFilterStats();
            foreach (var pool in _allPools)
            {
                if (pool == null) continue;

                // 3.81：有搜索词时，面板里的数量只统计「搜索结果」，与列表保持一致；
                // 否则会出现「面板显示 5 个，勾完只剩 1 个」的割裂。
                if (!PoolListQuery.MatchesQuery(pool, _poolFilter.Query)) continue;

                var meta = FindPoolMeta(pool.Dir);

                if (meta != null && meta.Starred) stats.Starred++;
                if (pool.IsLocked) stats.Locked++; else stats.Unlocked++;
                if (pool.HasProbability) stats.Probability++;

                switch (PoolListQuery.RuleOf(meta))
                {
                    case PoolRuleFilter.StarRail: stats.StarRail++; break;
                    case PoolRuleFilter.BAOld: stats.BAOld++; break;
                    case PoolRuleFilter.BANew: stats.BANew++; break;
                    default: stats.Plain++; break;
                }

                DateTime baseTime = PoolListQuery.BaseTimeOf(meta);
                if (baseTime != DateTime.MinValue)
                {
                    DateTime today = DateTime.Today;
                    DateTime date = baseTime.Date;

                    if (date == today) stats.Today++;
                    if (date == today.AddDays(-1)) stats.Yesterday++;
                    if (date >= today.AddDays(-6) && date <= today) stats.Within7Days++;
                    if (date >= today.AddDays(-29) && date <= today) stats.Within30Days++;

                    string month = baseTime.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);
                    if (!stats.Months.ContainsKey(month))
                    {
                        stats.Months[month] = 0;
                        stats.MonthOrder.Add(month);
                    }
                    stats.Months[month]++;
                }
            }

            stats.MonthOrder.Sort(StringComparer.Ordinal);
            stats.MonthOrder.Reverse();

            return stats;
        }

        /// <summary>3.81：把所有卡池的卡片相关内容拼成一个字符串（全部走缓存，不读盘）。</summary>
        private string ComputeThumbSignature()
        {
            try
            {
                var sb = new System.Text.StringBuilder();
                foreach (var p in _allPools)
                {
                    var meta = FindPoolMeta(p.Dir);
                    sb.Append(meta?.Name ?? p.UniqueName ?? "").Append('|')
                      .Append(p.IsLocked ? '1' : '0').Append(p.NeedsUnlock ? '1' : '0').Append('|')
                      .Append(meta?.ThumbStamp ?? 0).Append('|')
                      .Append(PoolCover.GetThumbRadius(p.Dir).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)).Append('|')
                      .Append(PoolCover.GetThumbShowText(p.Dir) ? '1' : '0').Append('|')
                      .Append(PoolCover.GetThumbTextColor(p.Dir)?.ToString() ?? "-").Append(';');
                }
                return sb.ToString();
            }
            catch { return ""; }
        }

        private object BuildPoolButtonContent(PoolInfo pool)
        {
            string displayText = pool?.UniqueName ?? "";
            bool isLocked = pool != null && pool.IsLocked;

            var dock = new DockPanel { LastChildFill = true };

            if (isLocked)
            {
                var lockIcon = new TextBlock
                {
                    Text = "\uE72E",
                    FontFamily = App.IconFontFamily,
                    FontSize = 14,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 4, 6, 4)
                };
                DockPanel.SetDock(lockIcon, Dock.Left);
                dock.Children.Add(lockIcon);
            }

            var textBlock = new TextBlock
            {
                Text = displayText,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 4, 0, 4)
            };

            try
            {
                if (pool != null && !string.IsNullOrEmpty(pool.Dir))
                {
                    Color? custom = PoolCover.GetThumbTextColor(pool.Dir);
                    if (custom.HasValue) textBlock.Foreground = new SolidColorBrush(custom.Value);
                }
            }
            catch { }

            dock.Children.Add(textBlock);
            return dock;
        }

        /// <summary>3.81：收藏星标（填充星）。放在列表项左侧的 18px 列里，水平与垂直都居中；不要用金色（金色是内容星级色）。</summary>
        private static TextBlock BuildStarMark(bool visible)
        {
            return new TextBlock
            {
                Text = "\uE735",
                FontFamily = App.IconFontFamily,
                FontSize = 13,
                TextAlignment = TextAlignment.Center,
                // 字形基线略偏下，上移 2px 让星在卡片高度内视觉居中
                Margin = new Thickness(0, -2, 0, 0),
                Foreground = ThemeManager.GetBrush("Fl_0078D7"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = visible ? Visibility.Visible : Visibility.Collapsed,
                IsHitTestVisible = false,
                Tag = "star",
            };
        }

        /// <summary>3.80.0-Snapshot-3：缩略图卡片 —— 与「编辑卡池封面 → 缩略图」预览同一套画法：
        /// 一个带圆角的 Border 就是整张卡片（缩略图放在 Background 上，圆角会把图片一起裁掉），
        /// 上面再叠一层同样圆角的「选中描边」；卡池名与锁图标叠在图片上。
        /// 选中时只显示这层 2px 描边、由它跟着呼吸渐变，卡片图片区域的尺寸完全不变，
        /// 所以缩略图不会再被缩放；悬浮时只改描边颜色。</summary>
        private Grid BuildPoolThumbCard(PoolInfo pool, string displayText, bool isLocked, BitmapSource thumb)
        {
            var inner = new Grid { ClipToBounds = true };

            bool showText = PoolCover.GetThumbShowText(pool.Dir);
            if (showText)
            {
                var textBlock = new TextBlock
                {
                    Text = displayText,
                    FontSize = 16,
                    TextWrapping = TextWrapping.Wrap,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    TextAlignment = TextAlignment.Center,
                    Margin = new Thickness(8, 4, 8, 4),
                    Foreground = new SolidColorBrush(PoolCover.GetThumbTextColor(pool.Dir)
                        ?? (ThemeManager.GetBrush("Fg_333333") is SolidColorBrush b ? b.Color : Color.FromRgb(0x33, 0x33, 0x33))),
                    // 3.78（snapshot-3）：卡片上的卡池名不再加文字阴影
                };
                inner.Children.Add(textBlock);
            }

            if (isLocked)
            {
                var lockIcon = new TextBlock
                {
                    Text = "\uE72E",
                    FontFamily = App.IconFontFamily,
                    FontSize = 13,
                    Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, 4, 6, 0),
                    Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 6, ShadowDepth = 0, Opacity = 0.8 },
                };
                inner.Children.Add(lockIcon);
            }

            double radius = PoolCover.GetThumbRadius(pool.Dir);
            var corner = new CornerRadius(radius > 0.5 ? radius : 0);
            var borderBrush = new SolidColorBrush(GetIdleBorderColor());

            var card = new Border
            {
                // 缩略图放在 Background 上：Border 会按圆角把图片一起裁掉，圆角处不会露出直角
                Background = new ImageBrush(thumb) { Stretch = Stretch.Uniform },
                BorderBrush = borderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = corner,
                ClipToBounds = true,
                SnapsToDevicePixels = true,
                UseLayoutRounding = true,
                Child = inner,
            };

            // 选中时的加粗描边：与卡片同圆角、共享同一个画刷（呼吸渐变同时作用在这一层）
            var outline = new Border
            {
                BorderBrush = borderBrush,
                BorderThickness = new Thickness(2),
                CornerRadius = corner,
                Background = Brushes.Transparent,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed,
                SnapsToDevicePixels = true,
            };
            // 卡片 Tag 指向描边层，选中状态切换时直接取用
            card.Tag = outline;

            var host = new Grid { Background = Brushes.Transparent };
            host.Children.Add(card);
            host.Children.Add(outline);
            return host;
        }

        /// <summary>3.80.0-Snapshot-3：缩略图卡片的尺寸自适应 —— 宽度跟随卡池列表，
        /// 高度按缩略图比例计算（上下限与「编辑卡池封面」预览的 420 宽 / 70~680 高基准一致），
        /// 圆角最大不超过卡片短边的一半，任何比例的图片都能完整地放进列表。</summary>
        private static void FitThumbCard(Button btn, Grid host, BitmapSource thumb, double radius)
        {
            try
            {
                if (btn == null || host == null || thumb == null || thumb.PixelWidth <= 0) return;

                var card = host.Children.OfType<Border>().FirstOrDefault();
                if (card == null) return;

                // 3.81：卡片宽度 = 按钮宽度（按钮自身已右移 18px，星标在外层 Grid 左侧）
                double width = btn.ActualWidth;
                if (width <= 1)
                {
                    // 首次布局前按钮宽度还是 0：先用列表可用宽度估算，SizeChanged 时再纠正
                    width = btn.Parent is FrameworkElement parent && parent.ActualWidth > 1
                        ? parent.ActualWidth
                        : 154.0;
                }
                width = Math.Max(1.0, width);

                const double baseWidth = 420.0;
                double minHeight = width * 70.0 / baseWidth;
                double maxHeight = width * 680.0 / baseWidth;

                // 缩略图铺在边框内侧的背景区域：先按内容区宽度还原出「图片比例的高度」，
                // 再加上下边框（卡片自身边框固定 1px，选中描边由独立一层负责，不挤压图片）。
                // 高度不取整 —— 取整会让内容区比例与图片比例差半个像素，图片上下就会留一条细缝。
                const double borderThickness = 1.0;
                double contentWidth = Math.Max(1.0, width - borderThickness * 2.0);
                double imgRatio = thumb.PixelHeight > 0 ? (double)thumb.PixelWidth / thumb.PixelHeight : 1.0;
                double height = contentWidth / imgRatio + borderThickness * 2.0;
                height = Math.Max(minHeight, Math.Min(height, maxHeight));

                // Height 初值是 NaN（Auto），NaN 与任何数比较都为 false，必须单独判断，
                // 否则第一次永远写不进高度，卡片会被文字高度撑到很矮。
                if (double.IsNaN(card.Height) || Math.Abs(card.Height - height) > 0.5) card.Height = height;

                // 圆角：卡片与选中描边同步，且不超过卡片短边的一半
                double r = radius <= 0.5 ? 0 : Math.Min(radius, Math.Min(width, height) / 2.0);
                if (Math.Abs(card.CornerRadius.TopLeft - r) > 0.05)
                {
                    var corner = new CornerRadius(r);
                    foreach (Border border in host.Children.OfType<Border>())
                        border.CornerRadius = corner;
                }
            }
            catch { }
        }

        // ---------------------------------------------------------------------
        // 3.77：卡片缩略图的整卡圆角 / 悬浮主题框 / 选中呼吸渐变
        // ---------------------------------------------------------------------

        public static readonly DependencyProperty CardRadiusProperty = DependencyProperty.RegisterAttached(
            "CardRadius", typeof(CornerRadius), typeof(MainPage_UC), new PropertyMetadata(new CornerRadius(0)));

        public static void SetCardRadius(UIElement element, CornerRadius value) => element.SetValue(CardRadiusProperty, value);
        public static CornerRadius GetCardRadius(UIElement element) => (CornerRadius)element.GetValue(CardRadiusProperty);

        public static readonly DependencyProperty CardBorderBrushProperty = DependencyProperty.RegisterAttached(
            "CardBorderBrush", typeof(Brush), typeof(MainPage_UC), new PropertyMetadata(null));

        public static void SetCardBorderBrush(UIElement element, Brush value) => element.SetValue(CardBorderBrushProperty, value);
        public static Brush? GetCardBorderBrush(UIElement element) => (Brush?)element.GetValue(CardBorderBrushProperty);

        /// <summary>缩略图卡片的选中呼吸渐变：深蓝 → 主题色 → 深蓝。</summary>
        private static readonly Color CardPulseDark = Color.FromRgb(0x00, 0x4F, 0x9E);

        private Color AccentColor()
        {
            try
            {
                if (ThemeManager.GetBrush("Ui.AccentFill") is SolidColorBrush sb) return sb.Color;
            }
            catch { }
            return Color.FromRgb(0x00, 0x78, 0xD7);
        }

        /// <summary>缩略图卡片：返回 true 表示已经按缩略图样式装配好这个按钮。</summary>
        private bool TryBuildThumbCard(Button btn, PoolInfo pool, int index)
        {
            try
            {
                if (pool == null || string.IsNullOrEmpty(pool.Dir)) return false;
                if (PoolCover.GetThumbMode(pool.Dir) == PoolCover.ThumbMode.Default) return false;

                BitmapSource? thumb = LoadPoolThumb(pool);
                if (thumb == null) return false;

                Style? thumbStyle = (Style?)TryFindResource("ThumbPoolButtonStyle");
                if (thumbStyle != null) btn.Style = thumbStyle;
                btn.Padding = new Thickness(0);
                btn.Background = Brushes.Transparent;
                btn.BorderThickness = new Thickness(0);
                btn.MinHeight = 0;

                double radius = PoolCover.GetThumbRadius(pool.Dir);
                Grid host = BuildPoolThumbCard(pool, pool.UniqueName ?? "", pool.IsLocked, thumb);
                btn.Content = host;
                if (host.Children[0] is Border card && card.BorderBrush is SolidColorBrush borderBrush)
                    SetCardBorderBrush(btn, borderBrush);

                // 3.80.0-Snapshot-3：宽度跟随卡池列表、高度按缩略图比例自适应（圆角也按短边封顶）。
                // 尺寸只依赖列表宽度，不依赖卡片自身高度，因此不会出现「高度变 → 滚动条变 → 宽度变」
                // 的来回抖动。
                FitThumbCard(btn, host, thumb, radius);
                btn.SizeChanged += (s, e) => FitThumbCard(btn, host, thumb, radius);

                btn.MouseEnter += (s, e) => SetCardHover(btn, true);
                btn.MouseLeave += (s, e) => SetCardHover(btn, false);

                return true;
            }
            catch (Exception ex)
            {
                RuntimeLog.Error(ex, "主页：构建卡池缩略图卡片失败");
                return false;
            }
        }

        private Color GetIdleBorderColor()
        {
            try
            {
                if (ThemeManager.GetBrush("Bd_CCCCCC") is SolidColorBrush sb) return sb.Color;
            }
            catch { }
            return Color.FromRgb(0xCC, 0xCC, 0xCC);
        }

        /// <summary>3.80.0-Snapshot-3：缩略图卡片的内容是一个 Grid（卡片 Border + 选中描边），
        /// 纯文字卡片的内容是 DockPanel，不参与这里的判定。</summary>
        private static Border? ThumbCardOf(Button btn) =>
            btn?.Content is Grid host && host.Children.Count > 0 ? host.Children[0] as Border : null;

        private static void SetCardHover(Button btn, bool hover)
        {
            try
            {
                if (GetIsSelected(btn)) return;
                if (GetCardBorderBrush(btn) is not SolidColorBrush brush) return;
                if (ThumbCardOf(btn) == null) return;

                Color idle = Color.FromRgb(0xCC, 0xCC, 0xCC);
                try
                {
                    if (ThemeManager.GetBrush("Bd_CCCCCC") is SolidColorBrush idleBrush) idle = idleBrush.Color;
                }
                catch { }

                Color accent = Color.FromRgb(0x00, 0x78, 0xD7);
                try
                {
                    if (ThemeManager.GetBrush("Ui.AccentFill") is SolidColorBrush accentBrush) accent = accentBrush.Color;
                }
                catch { }

                brush.BeginAnimation(SolidColorBrush.ColorProperty, null);
                brush.Color = hover ? accent : idle;
            }
            catch { }
        }

        private static void ApplyCardSelection(Button btn, bool selected)
        {
            try
            {
                Border? card = ThumbCardOf(btn);
                if (card == null)
                {
                    // 3.82.1-Snapshot-4：纯文字卡片的选中框改由代码直接写入。
                    // 样式触发器（PoolButtonStyle / AcrylicPoolButtonStyle）在卡片重建后不一定立即重新计算，
                    // 曾出现「切换卡池后目标卡片仍是悬浮细框」的现象；本地值会立即生效，取消选中时清掉即可回到样式默认。
                    if (selected)
                    {
                        btn.BorderThickness = new Thickness(2);
                        if (ThemeManager.GetBrush("Bd_0078D7") is Brush accentBrush) btn.BorderBrush = accentBrush;
                    }
                    else
                    {
                        btn.ClearValue(Control.BorderThicknessProperty);
                        btn.ClearValue(Control.BorderBrushProperty);
                    }
                    return;
                }
                if (GetCardBorderBrush(btn) is not SolidColorBrush brush) return;
                Border? outline = card.Tag as Border;

                Color accent = Color.FromRgb(0x00, 0x78, 0xD7);
                try
                {
                    if (ThemeManager.GetBrush("Ui.AccentFill") is SolidColorBrush accentBrush) accent = accentBrush.Color;
                }
                catch { }

                brush.BeginAnimation(SolidColorBrush.ColorProperty, null);
                if (selected)
                {
                    // 3.80.0-Snapshot-3：选中时显示 2px 描边（与纯文字卡片的选中蓝框一样粗），
                    // 图片区域尺寸不变，缩略图不会被再次缩放。
                    if (outline != null) outline.Visibility = Visibility.Visible;
                    var anim = new ColorAnimation
                    {
                        From = CardPulseDark,
                        To = accent,
                        Duration = TimeSpan.FromMilliseconds(1400),
                        AutoReverse = true,
                        RepeatBehavior = RepeatBehavior.Forever,
                    };
                    brush.BeginAnimation(SolidColorBrush.ColorProperty, anim);
                }
                else
                {
                    if (outline != null) outline.Visibility = Visibility.Collapsed;
                    Color idle = Color.FromRgb(0xCC, 0xCC, 0xCC);
                    try
                    {
                        if (ThemeManager.GetBrush("Bd_CCCCCC") is SolidColorBrush idleBrush) idle = idleBrush.Color;
                    }
                    catch { }
                    brush.Color = idle;
                }
            }
            catch { }
        }

        private BitmapSource? LoadPoolThumb(PoolInfo pool)
        {
            try
            {
                string path = PoolCover.GetThumbDisplayPathForDisplay(pool.Dir);
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
                return ImageHelper.LoadBitmapSized(path, 260);
            }
            catch (Exception ex)
            {
                RuntimeLog.Error(ex, "主页：加载卡池缩略图失败");
                return null;
            }
        }

        private void DrawDetail_Click(object sender, RoutedEventArgs e) => ShowDrawDetailDialog();

        private void ShowDrawDetailDialog()
        {
            try
            {
                var session = DrawSession.Current;
                PoolInfo pool = session?.Pool;
                if (pool == null && _currentPoolIndex >= 0 && _currentPoolIndex < _allPools.Count)
                    pool = _allPools[_currentPoolIndex];

                var window = Window.GetWindow(this);
                if (pool != null && pool.NeedsUnlock)
                {
                    if (!EnsurePoolUnlockedAt(_currentPoolIndex)) return;
                    pool = _allPools[_currentPoolIndex];
                }
                if (pool?.Items == null || pool.Items.Count == 0)
                {
                    CustomMessageBox.Show(window, LocalizationService.Get("Main.Draw.NoData"), LocalizationService.Get("Main.BottomBar.DrawDetails"), MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                var drawn = new List<string>();
                var undrawn = new List<string>();

                for (int i = 0; i < pool.Items.Count; i++)
                {
                    string name = pool.Items[i].Fields != null && pool.Items[i].Fields.Count > 0
                        ? pool.Items[i].Fields[0]
                        : pool.Items[i].DisplayName;

                    if (Engine.DrawnIndices.Contains(i)) drawn.Add(name);
                    else undrawn.Add(name);
                }

                var dialog = new DrawDetailDialog(drawn, undrawn) { Owner = window };
                dialog.ShowDialog();
            }
            catch { }
        }
        /// <summary>触摸屏：长按卡池按钮等同于右键，可打开卡池菜单。</summary>
        private static void AttachTouchContextMenu(Button btn)
        {
            try
            {
                var holdTimer = new System.Windows.Threading.DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(650)
                };

                Point startPoint = new Point(0, 0);
                bool fired = false;

                holdTimer.Tick += (s, e) =>
                {
                    holdTimer.Stop();
                    fired = true;

                    try
                    {
                        if (btn.ContextMenu == null) return;
                        btn.ContextMenu.PlacementTarget = btn;
                        // 3.77.0-snapshot-9：长按没有鼠标坐标，默认 MousePoint 会落到左上角，
                        // 这里固定在卡片正下方弹出。
                        btn.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
                        btn.ContextMenu.HorizontalOffset = 12;
                        btn.ContextMenu.VerticalOffset = -8;
                        btn.ContextMenu.IsOpen = true;
                    }
                    catch { }
                };

                btn.PreviewTouchDown += (s, e) =>
                {
                    try
                    {
                        fired = false;
                        startPoint = e.GetTouchPoint(btn).Position;
                        holdTimer.Stop();
                        holdTimer.Start();
                    }
                    catch { }
                };

                btn.PreviewTouchMove += (s, e) =>
                {
                    try
                    {
                        Point p = e.GetTouchPoint(btn).Position;
                        if ((p - startPoint).Length > 14) holdTimer.Stop();
                    }
                    catch { }
                };

                btn.PreviewTouchUp += (s, e) =>
                {
                    try
                    {
                        holdTimer.Stop();

                        // 长按后松手，避免同时触发选中
                        if (fired) e.Handled = true;
                    }
                    catch { }
                };

                // ★ 卡池列表刷新时按钮会被重建：离开视觉树就停掉计时器，
                //   否则每个旧按钮的 650ms 计时器会一直被 Dispatcher 持有。
                btn.Unloaded += (s, e) =>
                {
                    try { holdTimer.Stop(); } catch { }
                };
            }
            catch { }
        }
        private void PoolListBlank_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            // 只有真正点在空白区域时才使用空白菜单；点在卡池按钮上交给按钮自己的菜单。
            if (FindButtonAncestor(e.OriginalSource as DependencyObject) != null) return;

            var menu = BuildBlankPoolContextMenu();
            if (menu == null) return;

            menu.PlacementTarget = sender as UIElement;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
            menu.IsOpen = true;
            e.Handled = true;
        }

        /// <summary>卡池列表空白处的右键菜单：新建卡池 / 导入 / 刷新。</summary>
        private ContextMenu BuildBlankPoolContextMenu()
        {
            var menu = new ContextMenu();
            bool modern = App.UseModernContextMenu;
            if (modern && TryFindResource("Win11ContextMenuStyle") is Style modernMenu)
                menu.Style = modernMenu;
            else if (!modern && TryFindResource("LegacyContextMenuStyle") is Style legacyMenu)
                menu.Style = legacyMenu;

            var newPool = CreatePoolMenuItem(LocalizationService.Get("Main.Menu.NewPool"), "N", "\uE710", () =>
                MessageBus.Publish(new AppMessages.OpenPoolEditor("")));
            var import = CreatePoolMenuItem(LocalizationService.Get("Main.Menu.Import"), "F", "\uE838", ImportPoolFromFile);
            var refresh = CreatePoolMenuItem(LocalizationService.Get("Main.Menu.Refresh"), "R", "\uE72C", RefreshPoolsFromMenu);
            menu.Items.Add(newPool);
            menu.Items.Add(import);
            menu.Items.Add(refresh);

            var itemStyle = TryFindResource(modern ? "Win11MenuItemStyle" : "LegacyMenuItemStyle") as Style;
            if (itemStyle != null)
            {
                newPool.Style = itemStyle;
                import.Style = itemStyle;
                refresh.Style = itemStyle;
            }

            menu.PreviewKeyDown += (s, ev) =>
            {
                Key key = ev.Key == Key.ImeProcessed ? ev.ImeProcessedKey : ev.Key;
                if (key != Key.N && key != Key.R && key != Key.F) return;
                ev.Handled = true;
                menu.IsOpen = false;
                try
                {
                    if (key == Key.N) MessageBus.Publish(new AppMessages.OpenPoolEditor(""));
                    else if (key == Key.F) ImportPoolFromFile();
                    else RefreshPoolsFromMenu();
                }
                catch { }
            };

            // 菜单期间挂起中文输入法，避免关掉菜单后输入法卡住
            ContextMenuImeGuard.Attach(menu);

            return menu;
        }

        private static Button FindButtonAncestor(DependencyObject node)
        {
            while (node != null)
            {
                if (node is Button button) return button;
                node = node is Visual || node is System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(node)
                    : LogicalTreeHelper.GetParent(node);
            }
            return null;
        }

        private ContextMenu BuildPoolContextMenu(int index)
        {
            bool modern = App.UseModernContextMenu;
            var menu = new ContextMenu();
            if (modern && TryFindResource("Win11ContextMenuStyle") is Style menuStyle)
                menu.Style = menuStyle;
            else if (!modern && TryFindResource("LegacyContextMenuStyle") is Style legacyMenuStyle)
                menu.Style = legacyMenuStyle;

            var newPool = CreatePoolMenuItem(LocalizationService.Get("Main.Menu.NewPool"), "N", "\uE710", () =>
                MessageBus.Publish(new AppMessages.OpenPoolEditor("")));
            var refresh = CreatePoolMenuItem(LocalizationService.Get("Main.Menu.Refresh"), "R", "\uE72C", RefreshPoolsFromMenu);
            var browse = CreatePoolMenuItem(LocalizationService.Get("Main.Menu.BrowseFolder"), "B", "\uE838", () => BrowsePoolFolderAt(index));
            var export = CreatePoolMenuItem(LocalizationService.Get("Main.Menu.Export"), "G", "\uE8A7", () => ExportPoolAt(index));
            var edit = CreatePoolMenuItem(LocalizationService.Get("Main.Menu.EditPoolInfo"), "E", "\uE70F", () => EditPoolAt(index));
            var rename = CreatePoolMenuItem(LocalizationService.Get("Main.Menu.Rename"), "M", "\uE8AC", () => RenamePoolAt(index));
            var cover = CreatePoolMenuItem(LocalizationService.Get("Main.Menu.AdjustCover"), "C", "\uE91B", () => PickCoverAt(index));
            bool starred = index >= 0 && index < _allPools.Count && (FindPoolMeta(_allPools[index].Dir)?.Starred ?? false);
            var star = CreatePoolMenuItem(
                LocalizationService.Get(starred ? "Main.Menu.Unstar" : "Main.Menu.Star"),
                "S", starred ? "\uE734" : "\uE735",
                () => TogglePoolStarred(index));
            var history = CreatePoolMenuItem(LocalizationService.Get("Main.Menu.ViewHistory"), "H", "\uE81C", () => OpenPoolHistoryAt(index));
            var report = CreatePoolMenuItem(LocalizationService.Get("Main.Menu.ViewReport"), "V", "\uE721", () => ViewPoolReportAt(index));
            var delete = CreatePoolMenuItem(LocalizationService.Get("Main.Menu.Delete"), "D", "\uE74D", () => DeletePoolAt(index));

            // 3.81：按类型分组，组间加分隔线（文件操作 / 数据 / 外观与收藏 / 查看 / 删除）
            menu.Items.Add(newPool);
            menu.Items.Add(refresh);
            menu.Items.Add(browse);

            menu.Items.Add(new Separator());
            menu.Items.Add(export);
            // 3.74.0：选项里勾了「隐藏『编辑卡池』」时，右键菜单里的入口也要一起收起
            // （以前只隐藏了选项页的「编辑」按钮，这里漏了，设置看起来像没生效）
            if (App.IsEditPoolVisible) menu.Items.Add(edit);
            menu.Items.Add(rename);
            menu.Items.Add(cover);

            menu.Items.Add(new Separator());
            menu.Items.Add(star);

            menu.Items.Add(new Separator());
            menu.Items.Add(history);
            if (App.IsGachaReportVisible) menu.Items.Add(report);

            menu.Items.Add(new Separator());
            menu.Items.Add(delete);

            if (modern)
            {
                var itemStyle = TryFindResource("Win11MenuItemStyle") as Style;
                var sepStyle = TryFindResource("Win11SeparatorStyle") as Style;
                foreach (var item in menu.Items)
                {
                    if (item is MenuItem mi && itemStyle != null) mi.Style = itemStyle;
                    else if (item is Separator sep && sepStyle != null) sep.Style = sepStyle;
                }
            }
            else
            {
                var itemStyle = TryFindResource("LegacyMenuItemStyle") as Style;
                var sepStyle = TryFindResource("LegacySeparatorStyle") as Style;
                foreach (var item in menu.Items)
                {
                    if (item is MenuItem mi && itemStyle != null) mi.Style = itemStyle;
                    else if (item is Separator sep && sepStyle != null) sep.Style = sepStyle;
                }
            }

            // 快捷键：不使用 AccessText（与中文输入法冲突），改为菜单内直接处理按键
            menu.PreviewKeyDown += (s, e) =>
            {
                Action action = null;
                Key key = e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;

                switch (key)
                {
                    case Key.N: action = () => MessageBus.Publish(new AppMessages.OpenPoolEditor("")); break;
                    case Key.R: action = RefreshPoolsFromMenu; break;
                    case Key.B: action = () => BrowsePoolFolderAt(index); break;
                    case Key.G: action = () => ExportPoolAt(index); break;
                    case Key.E: if (App.IsEditPoolVisible) action = () => EditPoolAt(index); break;
                    case Key.M: action = () => RenamePoolAt(index); break;
                    case Key.C: action = () => PickCoverAt(index); break;
                    case Key.S: action = () => TogglePoolStarred(index); break;
                    case Key.H: action = () => OpenPoolHistoryAt(index); break;
                    case Key.V: action = () => ViewPoolReportAt(index); break;
                    case Key.D: action = () => DeletePoolAt(index); break;
                }

                if (action == null) return;

                e.Handled = true;
                menu.IsOpen = false;
                try { action(); } catch { }
            };

            menu.Closed += (s, e) =>
            {
                // 菜单关闭后把焦点还给原目标，避免输入法停留在菜单焦点状态。
                try { InputMethod.SetIsInputMethodEnabled(menu, true); } catch { }
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        if (menu.PlacementTarget is IInputElement target)
                            Keyboard.Focus(target);
                        else
                        {
                            var win = Window.GetWindow(this);
                            win?.Activate();
                        }
                    }
                    catch { }
                }), DispatcherPriority.Input);
            };

            // 鼠标移出菜单后立即关闭，避免菜单长期占据键盘焦点导致输入法卡住。
            bool menuHovered = false;
            menu.MouseEnter += (s, e) => menuHovered = true;
            menu.MouseLeave += (s, e) =>
            {
                if (!menuHovered) return;
                menuHovered = false;
                try { menu.IsOpen = false; } catch { }
            };

            // 菜单期间挂起中文输入法，避免关掉菜单后输入法卡住
            ContextMenuImeGuard.Attach(menu);

            return menu;
        }

        /// <summary>
        /// 导出卡池：直接用「选项 → 卡池」的导出弹窗（勾选卡池、加密卡池验密码、进度、结果提示都在里面）。
        /// 右键哪个卡池就默认勾上哪个。
        /// </summary>
        private void ExportPoolAt(int index)
        {
            try
            {
                if (index < 0 || index >= _allPools.Count) return;
                var window = Window.GetWindow(this);
                if (_allPools.Count == 0)
                {
                    CustomMessageBox.Show(window, LocalizationService.Get("Main.Export.NoPools"), LocalizationService.Get("Main.Export.Title"),
                        MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                var pools = _allPools.Select(p => (Name: p.UniqueName, Dir: p.Dir)).ToList();
                var dlg = new ExportPoolsDialog(pools, _allPools[index].Dir) { Owner = window };
                dlg.ShowDialog();

                if (dlg.ExportedCount > 0)
                    ToastNotification.ShowSuccess(window, LocalizationService.Format("Main.Export.SuccessFormat", dlg.ExportedCount));
            }
            catch (Exception ex)
            {
                RuntimeLog.Error(ex, "打开导出卡池弹窗失败");
                CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Format("Main.Export.FailedFormat", ex.Message), LocalizationService.Get("Main.Export.Title"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        /// <summary>
        /// 导入卡池：直接用「选项 → 卡池」的导入弹窗（支持拖拽 / 多选 / 进度 / 失败汇总）。
        /// </summary>
        private void ImportPoolFromFile()
        {
            try
            {
                var window = Window.GetWindow(this);

                string target = "";
                try
                {
                    string current = CurrentPoolDir();
                    if (!string.IsNullOrEmpty(current)) target = Path.GetDirectoryName(current) ?? "";
                }
                catch { }

                if (string.IsNullOrEmpty(target) || !App.IsValidDirectoryPath(target) || !App.IsDirectoryWritable(target))
                {
                    try
                    {
                        target = App.SearchDirectories?.FirstOrDefault(d =>
                            App.IsValidDirectoryPath(d) && App.IsDirectoryWritable(d)) ?? "";
                    }
                    catch { target = ""; }
                }

                if (string.IsNullOrEmpty(target))
                {
                    CustomMessageBox.Show(window,
                        LocalizationService.Get("Main.Import.NoWritable"),
                        LocalizationService.Get("Main.Import.Title"), MessageBoxButton.OK, MessageBoxImage.Exclamation);
                    return;
                }

                var dlg = new ImportPoolsDialog(target) { Owner = window };
                if (dlg.ShowDialog() != true) return;

                RefreshPoolsFromMenu();
                if (dlg.ImportedCount > 0)
                    ToastNotification.ShowSuccess(window, LocalizationService.Format("Main.Import.SuccessFormat", dlg.ImportedCount));
            }
            catch (Exception ex)
            {
                RuntimeLog.Error(ex, "打开导入卡池弹窗失败");
                CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Format("Main.Import.FailedFormat", ex.Message), LocalizationService.Get("Main.Import.Title"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private static MenuItem CreatePoolMenuItem(string header, string gesture, string glyph, Action action)
        {
            var item = new MenuItem
            {
                // 传统写法：名称后直接写(字母)，不作为访问键，避免与中文输入法冲突
                Header = $"{header}({gesture})",
                Icon = new TextBlock
                {
                    Text = glyph,
                    FontFamily = App.IconFontFamily,
                    FontSize = 13,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };

            item.Click += (s, e) => { try { action(); } catch { } };
            return item;
        }

        /// <summary>右键「调整封面」：和卡池页的「修改封面」一样，进入封面编辑页。</summary>
        private void PickCoverAt(int index)
        {
            if (index < 0 || index >= _allPools.Count) return;

            var pool = _allPools[index];

            // 受保护卡池：修改封面需要验证密码（旧版保护会先迁移）。
            PoolWriteAccessResult accessResult = PoolProtectionService.RequireWriteAccess(
                pool.Dir, LocalizationService.Get("Main.Locked.ActionEditCover"), Window.GetWindow(this));
            if (!accessResult.Allowed) return;

            _coverEditorPoolDir = pool.Dir;
            _coverEditorAccess = accessResult.Access;
            MessageBus.Publish(new AppMessages.OpenCoverEditor(
                pool.Dir, PoolCover.GetOriginalCoverPathForDisplay(pool.Dir), accessResult.Access));
            MessageBus.Publish(new AppMessages.NavigateTo("CoverEditor"));
        }

        private static bool SamePath(string a, string b)
        {
            try
            {
                return string.Equals(Path.GetFullPath(a ?? ""), Path.GetFullPath(b ?? ""),
                    StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return string.Equals(a ?? "", b ?? "", StringComparison.OrdinalIgnoreCase);
            }
        }

        /// <summary>封面编辑页在主界面发起时：把底图 / 批注层 / 两个开关写回卡池，然后刷新封面。</summary>
        private void OnCoverEditorFinished(AppMessages.CoverEditorFinished msg)
        {
            if (msg == null) return;
            if (!msg.Saved)
            {
                // 取消 / 关闭编辑页：不要留下「待写回」的卡池
                _coverEditorPoolDir = "";
                _coverEditorAccess = null;
                return;
            }

            string dir = _coverEditorPoolDir;
            if (string.IsNullOrEmpty(dir)) return;
            if (!string.IsNullOrEmpty(msg.PoolDir) && !SamePath(msg.PoolDir, dir)) return;

            Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    _coverEditorPoolDir = "";
                    PoolWriteAccess? access = _coverEditorAccess;
                    _coverEditorAccess = null;

                    // 3.38：编辑默认封面时没有封面文件，只写批注层 / 圆角
                    bool useDefaultCover = msg.UseDefaultCover;
                    if (!useDefaultCover
                        && (string.IsNullOrEmpty(msg.CoverPath) || !File.Exists(msg.CoverPath))) return;

                    if (!useDefaultCover) PoolCover.SaveCover(dir, msg.CoverPath);
                    if (!string.IsNullOrEmpty(msg.OverlayPath) && File.Exists(msg.OverlayPath))
                        PoolCover.SaveOverlay(dir, msg.OverlayPath);
                    else
                        PoolCover.SaveOverlay(dir, "");
                    PoolCover.SetBlurBackground(dir, msg.BlurBackground);
                    PoolCover.SetRoundCover(dir, msg.RoundCover);
                    // 3.77：封面 / 批注变了，卡片用的自动缩略图缓存要作废
                    PoolCover.InvalidateAutoThumb(dir);

                    // 3.77.0-snapshot-7：使用「原封面缩略图」时，保存后立刻把「封面 + 批注」合成成一张图
                    // 写进卡池目录（cover_thumb_auto.png），主界面卡片与之后的启动都直接读这张合并图。
                    if (PoolCover.GetThumbMode(dir) == PoolCover.ThumbMode.Cover)
                    {
                        try
                        {
                            string merged = PoolCover.EnsureAutoThumb(dir);
                            RuntimeLog.Info("主页：已重建合并缩略图=" + (string.IsNullOrEmpty(merged) ? "失败" : System.IO.Path.GetFileName(merged)));
                        }
                        catch { }
                    }

                    if (access != null)
                    {
                        PoolProtectionError signError = PoolProtectionService.ResignAfterProtectedEdit(
                            dir, access, null, null, out string signDetail);
                        if (signError != PoolProtectionError.None)
                        {
                            RuntimeLog.Error("主界面：封面修改后重签失败：" + dir + "，" + signError + " " + signDetail);
                            CustomMessageBox.Show(Window.GetWindow(this),
                                LocalizationService.Format("PoolProtection.ResignFailedFormat", signDetail),
                                LocalizationService.Get("Main.Common.Error"),
                                MessageBoxButton.OK, MessageBoxImage.Error);
                            return;
                        }
                    }

                    var pool = _allPools.FirstOrDefault(p => SamePath(p.Dir, dir));
                    if (pool != null)
                    {
                        pool.CoverPath = PoolCover.GetOriginalCoverPathForDisplay(dir) ?? "";
                        if (_currentPoolIndex >= 0 && _currentPoolIndex < _allPools.Count
                            && SamePath(_allPools[_currentPoolIndex].Dir, dir))
                        {
                            _lastLoadedCoverPath = null;
                            try { LoadCoverForPool(pool); } catch { }
                            UpdatePoolBackground(pool);
                        }
                    }

                    MessageBus.Publish(new AppMessages.PoolListChanged());
                    // 3.77.0-snapshot-7：不再在这里额外直接刷一次 —— 订阅在离开主页时不会被退订，
                    // 消息能收到；重复刷新会让列表连续重建两次，返回主页时看起来在抽搐。
                }
                catch (Exception ex)
                {
                    RuntimeLog.Error(ex, "应用封面编辑结果失败（主界面）");
                }
            }));
        }
        private void EditPoolAt(int index)
        {
            if (index < 0 || index >= _allPools.Count) return;

            var pool = _allPools[index];

            // 受保护卡池：编辑前验证密码；旧版保护在这里迁移。
            PoolWriteAccessResult accessResult = PoolProtectionService.RequireWriteAccess(
                pool.Dir, LocalizationService.Get("Main.Locked.ActionEdit"), Window.GetWindow(this));
            if (!accessResult.Allowed) return;

            MessageBus.Publish(new AppMessages.OpenPoolEditor(
                pool.Dir, fromMainPage: true, passwordVerified: true, access: accessResult.Access));
        }

        private void RenamePoolAt(int index)
        {
            if (index < 0 || index >= _allPools.Count) return;

            var pool = _allPools[index];

            // 受保护卡池（含刚由旧版迁移的）先取得写凭据；未保护卡池直接放行。
            PoolWriteAccessResult accessResult = PoolProtectionService.RequireWriteAccess(
                pool.Dir, LocalizationService.Get("Main.Locked.ActionRename"), Window.GetWindow(this));
            if (!accessResult.Allowed) return;

            string oldName = string.IsNullOrWhiteSpace(pool.Name) ? Path.GetFileName(pool.Dir) : pool.Name;
            string input = InputDialog.Show(Window.GetWindow(this), LocalizationService.Get("Main.Rename.Title"), LocalizationService.Get("Main.Rename.Prompt"), oldName);
            if (string.IsNullOrWhiteSpace(input)) return;

            input = input.Trim();
            if (input == oldName) return;

            if (input.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Get("Main.Rename.InvalidChars"), LocalizationService.Get("Main.Common.Hint"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (accessResult.Access != null)
            {
                // 受保护卡池：名称是签名载荷的一部分，只更新逻辑名称，不移动物理目录。
                try
                {
                    PoolProtectionError err = PoolProtectionService.ResignAfterProtectedEdit(
                        pool.Dir, accessResult.Access, input, null, out string detail);
                    if (err != PoolProtectionError.None)
                    {
                        CustomMessageBox.Show(Window.GetWindow(this),
                            LocalizationService.Format("PoolProtection.ResignFailedFormat", detail),
                            LocalizationService.Get("Main.Common.Error"),
                            MessageBoxButton.OK, MessageBoxImage.Error);
                        return;
                    }

                    if (string.Equals(App.LastSelectedPoolDir, pool.Dir, StringComparison.OrdinalIgnoreCase))
                    {
                        App.LastSelectedPoolName = input;
                        App.SaveSettings();
                    }

                    RefreshPoolsKeepingSelection(true);
                }
                catch (Exception ex)
                {
                    CustomMessageBox.Show(Window.GetWindow(this),
                        LocalizationService.Format("Main.Rename.FailedFormat", ex.Message),
                        LocalizationService.Get("Main.Common.Error"),
                        MessageBoxButton.OK, MessageBoxImage.Error);
                }
                return;
            }

            // 未保护卡池保持原行为：移动物理目录并迁移列表状态键。
            string parent = Path.GetDirectoryName(pool.Dir);
            string target = Path.Combine(parent, input);
            if (Directory.Exists(target))
            {
                CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Get("Main.Rename.Exists"), LocalizationService.Get("Main.Common.Hint"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            try
            {
                Directory.Move(pool.Dir, target);

                // 3.81：收藏 / 顺序 / 最近使用都是按「目录名」存档的，重命名后要迁移段，否则会丢
                PoolListState.RenameEntry(parent ?? "", oldName, input);

                if (string.Equals(App.LastSelectedPoolDir, pool.Dir, StringComparison.OrdinalIgnoreCase))
                {
                    App.LastSelectedPoolDir = target;
                    App.SaveSettings();
                }

                RefreshPoolsKeepingSelection(true);
            }
            catch (Exception ex)
            {
                CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Format("Main.Rename.FailedFormat", ex.Message), LocalizationService.Get("Main.Common.Error"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void OpenPoolHistoryAt(int index)
        {
            if (index < 0 || index >= _allPools.Count) return;
            if (!EnsurePoolUnlockedAt(index)) return;

            App.LastSelectedPoolDir = _allPools[index].Dir;
            App.SaveSettings();
            MessageBus.Publish(new AppMessages.NavigateTo("History"));
        }

        private void DeletePoolAt(int index)
        {
            if (index < 0 || index >= _allPools.Count) return;

            var pool = _allPools[index];
            string name = pool.UniqueName ?? Path.GetFileName(pool.Dir);

            var window = Window.GetWindow(this);

            // 删除按产品要求不校验密码（即使卡池设置了密码），只做一次普通确认。
            var result = CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Format("Main.Delete.ConfirmFormat", name),
                LocalizationService.Get("Main.Delete.Title"), MessageBoxButton.YesNo, MessageBoxImage.Question,
                yesText: LocalizationService.Get("Main.Delete.Yes"), noText: LocalizationService.Get("Main.Common.Cancel"), yesIcon: "\uE74D");
            if (result != MessageBoxResult.Yes) return;

            bool ok = true;
            string error = "";

            ProgressDialog.Run(Window.GetWindow(this), LocalizationService.Get("Main.Delete.ProgressTitle"), LocalizationService.Format("Main.Delete.ProgressBodyFormat", name), report =>
            {
                try { PoolFileOps.DeleteWithProgress(pool.Dir, report); }
                catch (Exception ex) { ok = false; error = ex.Message; }
            });

            if (!ok)
            {
                RuntimeLog.Error($"删除卡池失败：{name}，{error}");
                CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Format("Main.Delete.FailedFormat", error), LocalizationService.Get("Main.Common.Error"), MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            RuntimeLog.Info($"删除卡池成功：{name}，目录={pool.Dir}");

            if (string.Equals(App.LastSelectedPoolDir, pool.Dir, StringComparison.OrdinalIgnoreCase))
            {
                App.LastSelectedPoolDir = "";
                App.SaveSettings();
            }

            RefreshPoolsKeepingSelection(true);
        }
        /// <summary>外部增删卡池文件夹时，界面跟随刷新（不锁文件夹）。</summary>
        private void StartPoolWatcher()
        {
            try
            {
                StopPoolWatcher();

                UpdatePoolWatchSignature();

                _poolWatchTimer = new System.Windows.Threading.DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(1200)
                };
                _poolWatchTimer.Tick += (s, e) =>
                {
                    try
                    {
                        string sig = PoolWatcher.BuildSignature();
                        if (sig == _lastPoolSignature) return;

                        _lastPoolSignature = sig;
                        RefreshPoolsKeepingSelection(false);
                    }
                    catch { }
                };
                _poolWatchTimer.Start();
            }
            catch { }
        }

        private void StopPoolWatcher()
        {
            try
            {
                if (_poolWatchTimer == null) return;
                _poolWatchTimer.Stop();
                _poolWatchTimer = null;
            }
            catch { }
        }

        private void UpdatePoolWatchSignature()
        {
            try { _lastPoolSignature = PoolWatcher.BuildSignature(); } catch { }
        }
        private PoolInfo _pendingCoverPool;

        /// <summary>
        /// 3.82.1-Snapshot-6：把「换封面 + 换背景」延后到 Background 优先级。
        /// 视频封面要重新打开解码器（实测会让 UI 线程停顿 0.7~1.4 秒），如果和选中态一起同步做，
        /// 点击后连选中框都迟迟不出现，看起来就是卡住。先让改动渲染出来，再加载封面。
        /// </summary>
        private void ScheduleCoverLoad(PoolInfo pool)
        {
            if (pool == null) return;
            _pendingCoverPool = pool;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                // 连点多个卡池时只处理最后一次，避免旧请求把封面又换回去
                if (!ReferenceEquals(_pendingCoverPool, pool)) return;
                _pendingCoverPool = null;
                try { LoadCoverForPool(pool); } catch { }
                try { UpdatePoolBackground(pool); } catch { }
            }), DispatcherPriority.Background);
        }

        /// <summary>3.82.1-Snapshot-4：按卡池下标立即应用选中态（找不到卡片时跳过，由 UpdatePoolUI 兜底）。</summary>
        private void SetCardSelectedByIndex(int index, bool selected)
        {
            try
            {
                if (index < 0 || index >= _allPools.Count) return;
                string key = PoolListMeta.KeyOf(_allPools[index].Dir);
                if (_poolButtons.TryGetValue(key, out Button? btn) && btn != null)
                    SetIsSelected(btn, selected);
            }
            catch { }
        }

        private void UpdatePoolUI()
        {
            ApplyPoolUiState();
            UpdateReportButton();
            UpdatePoolWatchSignature();

            // 3.81：列表里现在可能还有「没有匹配的卡池」提示面板与「当前卡池被隐藏」提示条，
            // 而且每个卡池外面包了一层「星标 + 按钮」的 Grid，不能再直接强转。
            foreach (var child in PoolButtonsPanel.Children)
            {
                var btn = child as Button ?? (child as Grid)?.Children.OfType<Button>().FirstOrDefault();
                if (btn == null) continue;
                if (int.TryParse(btn.Tag?.ToString(), out int idx))
                {
                    SetIsSelected(btn, idx == _currentPoolIndex);
                }
            }

            // 3.81：切池后把新选中项滚进视口（搜索 / 筛选导致列表变短时尤其需要）
            EnsureSelectionVisible();
        }

        private void BtnPool_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && int.TryParse(btn.Tag?.ToString(), out int index))
                SelectPool(index);
        }

        private void SelectPool(int index)
        {
            if (index < 0 || index >= _allPools.Count) return;

            var pool = _allPools[index];
            EnsurePoolItemsLoaded(pool);
            if (DrawSession.Current != null) DrawSession.Current.Pool = pool;
            ReleaseOtherPoolItems(index);

            int oldIndex = _currentPoolIndex;
            _currentPoolIndex = index;
            // 3.82.1-Snapshot-4：切池时只更新「旧选中 / 新选中」两张卡，
            // 目标卡片立刻显示选中粗蓝框，不必等下一次重排。
            if (oldIndex != index)
            {
                SetCardSelectedByIndex(oldIndex, false);
                SetCardSelectedByIndex(index, true);
            }
            Engine.ResetDrawnIndices();
            MarkPoolUsed(pool);

            // 3.76：切池时先清掉上一个卡池的圆角裁剪，等新封面加载完再按新卡池自己的
            // cover_round.txt 应用；否则旧尺寸 / 旧圆角会套到新封面上，裁掉一部分内容。
            _coverRoundEnabled = false;
            _coverContentSize = Size.Empty;
            try
            {
                if (CoverVisualHost != null) CoverVisualHost.Clip = null;
                if (DisplayImage != null) DisplayImage.Clip = null;
                if (_activeVideo != null) _activeVideo.Clip = null;
                if (_bufferVideo != null) _bufferVideo.Clip = null;
                if (CoverOverlayImage != null) CoverOverlayImage.Clip = null;
            }
            catch { }

            RuntimeLog.Info($"选择卡池：{pool.UniqueName}，条目={pool.ItemCount}");
            UpdatePoolUI();
            GrayPlaceholder.Visibility = Visibility.Collapsed;

            // 3.81：从「被筛掉的池」切到筛选结果里的池时，要把顶部的提示条去掉
            if (_hiddenTipShown && _visibleIndicesReady && _visibleIndices.Contains(index))
                ArrangePoolButtons();

            try
            {
                if (PoolArchive.NeedsUnpack(pool.Dir))
                {
                    PoolArchive.UnpackFromArchive(pool.Dir);
                    var covers = PoolCover.GetCoverFilesForDisplay(pool.Dir);
                    pool.CoverPath = covers.Length > 0 ? covers[0] : "";
                }
            }
            catch { }

            LoadPersonalizationForPool(pool);

            // 3.37：封面先同步更新，背景随后跟上。
            // 以前封面包在 Dispatcher.BeginInvoke(Background) 里，点选卡池时背景已经变了、
            // 封面还停在上一张，看起来像「封面延迟更新」。
            // 3.82.1-Snapshot-6：封面加载（视频要重新打开解码器，实测可占用 UI 线程近 1 秒）
            // 改到 Background 优先级执行 —— 先把选中框与列表反馈渲染出来，再换封面，避免点一下卡住。
            ScheduleCoverLoad(pool);

            App.LastSelectedPoolName = pool.UniqueName;
            App.LastSelectedPoolDir = pool.Dir;
            // 3.82.1-Snapshot-2：切池落盘改为 500ms 防抖，启动期连续两次 SelectPool 只写一次文件
            ScheduleSaveSettings();

            MessageBus.Publish(new AppMessages.CurrentPoolChanged(pool.Dir));

            UpdateDrawCountDisplay();
        }

        /// <summary>3.82.1-Snapshot-2：切池后延迟落盘，连续切换只写一次；关窗口时由 MainWindow 兜底保存。</summary>
        private void ScheduleSaveSettings()
        {
            try
            {
                if (_saveSettingsTimer == null)
                {
                    _saveSettingsTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
                    _saveSettingsTimer.Tick += (s, e) =>
                    {
                        try
                        {
                            _saveSettingsTimer.Stop();
                            App.SaveSettings();
                        }
                        catch { }
                    };
                }
                _saveSettingsTimer.Stop();
                _saveSettingsTimer.Start();
            }
            catch { }
        }

        private static void EnsurePoolItemsLoaded(PoolInfo pool)
        {
            if (pool == null || pool.ItemCount <= 0 || pool.Items.Count > 0) return;

            try
            {
                var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { pool.UniqueName };
                var loaded = LoadSinglePoolFromDirStatic(pool.Dir, usedNames);
                if (loaded == null || loaded.Items.Count == 0) return;

                pool.Headers = loaded.Headers;
                pool.Items = loaded.Items;
                pool.HasProbability = loaded.HasProbability;
                pool.CoverPath = loaded.CoverPath;
                pool.ContentHash = loaded.ContentHash;
            }
            catch { }
        }

        /// <summary>
        /// Format 2 卡池在换设备 / 无本机密钥时以占位条目出现。用户真正要抽取、历史或报告时，
        /// 在这里请求密码或恢复文件解锁；成功后把新内容写回同一个 PoolInfo 对象，避免旧引用失效。
        /// </summary>
        private bool EnsurePoolUnlockedAt(int index)
        {
            if (index < 0 || index >= _allPools.Count) return false;
            PoolInfo pool = _allPools[index];
            if (!pool.NeedsUnlock) return true;

            PoolWriteAccessResult unlock = PoolProtectionService.TryUnlockForRead(
                pool.Dir, LocalizationService.Get("Main.Locked.ActionRead"), Window.GetWindow(this));
            if (!unlock.Allowed) return false;

            PoolInfo? loaded = LoadSinglePoolFromDirStatic(
                pool.Dir,
                new HashSet<string>(StringComparer.OrdinalIgnoreCase) { pool.UniqueName },
                null);
            if (loaded == null || loaded.NeedsUnlock)
            {
                RuntimeLog.Warn("卡池解锁后仍无法读取：" + pool.Dir);
                CustomMessageBox.Show(Window.GetWindow(this),
                    LocalizationService.Format("PoolProtection.InvalidBodyFormat", pool.Name),
                    LocalizationService.Get("PoolProtection.InvalidTitle"),
                    MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }

            pool.Name = loaded.Name;
            pool.Headers = loaded.Headers;
            pool.Items = loaded.Items;
            pool.ItemCount = loaded.ItemCount;
            pool.CoverPath = loaded.CoverPath;
            pool.HasProbability = loaded.HasProbability;
            pool.ContentHash = loaded.ContentHash;
            pool.IsLocked = loaded.IsLocked;
            pool.NeedsUnlock = false;

            try
            {
                PoolScanCache[pool.Dir] = (ComputePoolStamp(pool.Dir), pool);
            }
            catch { }

            try
            {
                ApplyPoolMeta(PoolListMeta.BuildAll(_allPools));
            }
            catch { }

            try { UpdateUIState(resetCover: false); } catch { }

            if (index == _currentPoolIndex)
            {
                LoadPersonalizationForPool(pool);
                UpdatePoolBackground(pool);
                _lastLoadedCoverPath = null;
                try { LoadCoverForPool(pool); } catch { }
                try { UpdatePoolUI(); } catch { }
                UpdateDrawCountDisplay();
            }

            return true;
        }

        private void ReleaseOtherPoolItems(int selectedIndex)
        {
            for (int i = 0; i < _allPools.Count; i++)
            {
                if (i == selectedIndex) continue;
                var pool = _allPools[i];
                if (pool?.Items == null || pool.Items.Count == 0) continue;
                if (ReferenceEquals(pool, DrawSession.Current?.Pool)) continue;

                pool.Items.Clear();
                pool.Items = new List<DrawItem>();
            }
        }

        /// <summary>
        /// 3.33：背景模糊开启时把主界面按钮切成亚克力样式（半透明填充 + 可见轮廓线）；
        /// 关闭时恢复原来的默认样式。卡池列表按钮有自己的选中 / 悬浮配色。
        /// </summary>
        private void ApplyAcrylicButtons(bool acrylic)
        {
            try
            {
                var buttonStyle = acrylic ? TryFindResource("AcrylicButtonStyle") as Style : null;
                var poolStyle = (acrylic ? TryFindResource("AcrylicPoolButtonStyle")
                                         : TryFindResource("PoolButtonStyle")) as Style;
                // 3.34：「查看抽取报告」保持无边框链接外观（亚克力只用在悬浮底色上），
                // 不再跟着其它按钮套 AcrylicButtonStyle，否则会多出一圈方框。
                // 3.64：「抽取详情」「查看抽取报告」在简洁布局里也是同款链接按钮。
                var reportStyle = (acrylic ? TryFindResource("AcrylicReportLinkButtonStyle")
                                           : TryFindResource("ReportLinkButtonStyle")) as Style;
                // 3.74.1：「抽取详情」外层有半透明底衬，模糊开启时改用不带内部悬浮色块的样式，
                // 加深交给底衬自己处理
                var statsStyle = (acrylic ? TryFindResource("AcrylicShellLinkButtonStyle")
                                          : TryFindResource("ReportLinkButtonStyle")) as Style;

                foreach (var btn in new[] { BtnOptions, BtnHistory, BtnDraw1, BtnDrawMulti })
                {
                    if (btn == null) continue;
                    if (buttonStyle != null) btn.Style = buttonStyle;
                    else btn.ClearValue(FrameworkElement.StyleProperty);
                }

                if (reportStyle != null)
                {
                    if (BtnViewReport != null) BtnViewReport.Style = reportStyle;
                    if (BtnDrawStats != null) BtnDrawStats.Style = statsStyle ?? reportStyle;
                    // 3.76：重置 / 本次抽取详情也套同款链接按钮样式，悬浮色随模糊开关一起切换
                    if (TxtResetHyperlink != null) TxtResetHyperlink.Style = reportStyle;
                    if (TxtDrawDetailLink != null) TxtDrawDetailLink.Style = reportStyle;
                    // 「抽取详情」在详细布局里和左侧卡片共用整块底衬，按钮本身不画局部悬浮色
                    if (BtnAdvancedStats != null)
                        BtnAdvancedStats.Style = (TryFindResource("AcrylicShellLinkButtonStyle") as Style) ?? reportStyle;
                }

                if (EmptyStatePanel != null)
                {
                    foreach (var btn in EmptyStatePanel.Children.OfType<Button>())
                    {
                        if (buttonStyle != null) btn.Style = buttonStyle;
                        else btn.ClearValue(FrameworkElement.StyleProperty);
                    }
                }

                if (PoolButtonsPanel != null && poolStyle != null)
                {
                    foreach (var btn in PoolButtonsPanel.Children.OfType<Button>())
                        btn.Style = poolStyle;
                }

                // 3.81：搜索框也跟随「主界面背景模糊」，开启时改成亚克力（半透明填充 + 轮廓）
                if (PoolSearchBox != null) PoolSearchBox.SetAcrylic(acrylic);
            }
            catch { }
        }

        private void UpdatePoolBackground(PoolInfo pool)
        {
            try
            {
                // 3.33：背景模糊开启时，主界面按钮统一切成亚克力（半透明 + 轮廓线）
                ApplyAcrylicButtons(App.MainBackgroundBlur);

                if (PoolBgImage == null) return;

                // 3.82.1：每次重新判定背景都要先撤掉上一次的「等待封面出画面」挂起
                CancelPendingRealtimeBlur();

                bool use = pool != null && App.MainBackgroundBlur;
                string cover = use ? PoolCover.GetOriginalCoverPathForDisplay(pool.Dir) : "";

                if (!use)
                {
                    StopRealtimeBlur();
                    PoolBgImage.Source = null;
                    FadePoolBackground(0);
                    UpdateStatusTextContrast();
                    return;
                }

                // 3.33：卡池没有封面时主界面显示的是内置默认封面，背景模糊也用同一张
                if (string.IsNullOrEmpty(cover) || !File.Exists(cover))
                {
                    ApplyStaticPoolBackground("", isDefaultCover: true);
                    return;
                }

                string ext = Path.GetExtension(cover).ToLowerInvariant();
                bool isGif = ext == ".gif";
                bool isVideo = VideoExts.Contains(ext);

                // 3.82.1：视频背景错峰启动 —— 封面视频还没出画面时先挂起，等 MediaOpened / 换层后再启动，
                // 避免启动阶段两条 1440×1080 解码管线同时初始化。GIF 仍即时启动（与封面共用解码器）。
                if (isVideo)
                {
                    if (IsCoverVideoShowing(cover))
                        StartRealtimeBlur(cover, isVideo: true);
                    else
                        SchedulePendingRealtimeBlur(cover);
                    return;
                }

                if (isGif)
                {
                    StartRealtimeBlur(cover, isVideo: false);
                    return;
                }

                // 3.34：静态封面用「提前算好并缓存的模糊图」当背景。
                // 以前是把原图交给 GPU BlurEffect，切页回来时效果层要重新栅格化，
                // 会先看到一张被放大、没糊开的画面（看起来像像素化），过一帧才恢复。
                ApplyStaticPoolBackground(cover, isDefaultCover: false);
            }
            catch { }
        }

        // ================================================================
        // 3.34：静态封面 / 默认封面的模糊背景缓存
        // 模糊本身要几十毫秒（拖动强度滑块时会反复触发），所以分两条路：
        //   ① 缓存命中 → 直接贴位图，不挂 GPU 效果（切页回来第一帧就是糊的）；
        //   ② 缓存没有 → 先用原图 + GPU 模糊顶上（立刻可见），再延迟 220 ms 算一次缓存版换上。
        // ================================================================

        private readonly Dictionary<string, BitmapSource> _staticBlurCache =
            new Dictionary<string, BitmapSource>(StringComparer.OrdinalIgnoreCase);

        /// <summary>背景模糊的工作宽度：低配设备用 640，普通设备 960。</summary>
        private static double BlurWorkWidth => App.LowEndMode ? 640 : 960;

        /// <summary>背景模糊缓存张数上限：低配设备少缓存几张，省内存。</summary>
        private static int MaxStaticBlurCache => App.LowEndMode ? 4 : 8;

        private DispatcherTimer? _staticBlurTimer;
        private string _staticBlurPendingKey = "";
        private string _staticBlurPendingPath = "";
        private bool _staticBlurPendingDefault;

        private static string StaticBlurKey(string coverPath, bool isDefaultCover)
        {
            // 3.75.1：0 = 不模糊，缓存键也要区分 0
            int radius = Math.Max(0, (int)Math.Round(App.MainBackgroundBlurRadius));

            // 文件被换掉（同名覆盖）时缓存必须失效，所以把「最后修改时间」也算进 key
            string stamp = "";
            if (!isDefaultCover)
            {
                try { stamp = File.GetLastWriteTimeUtc(coverPath).Ticks.ToString(); } catch { }
            }

            return (isDefaultCover ? "<default>" : coverPath) + "|" + radius + "|" + stamp;
        }

        private BitmapSource? LoadStaticBlurSource(string coverPath, bool isDefaultCover)
        {
            try
            {
                return isDefaultCover
                    ? LoadEmbeddedImage("Assets/default_cover.jpg")
                    : (ImageHelper.LoadBitmapSized(coverPath, 1920) ?? ImageBlurUtil.LoadSource(coverPath));
            }
            catch { return null; }
        }

        /// <summary>缓存命中就直接用；没命中时切换卡池直接算好再换，首次进入先用 GPU 模糊顶上。</summary>
        private void ApplyStaticPoolBackground(string coverPath, bool isDefaultCover)
        {
            string key = StaticBlurKey(coverPath, isDefaultCover);

            if (_staticBlurCache.TryGetValue(key, out var cached) && cached != null)
            {
                CancelStaticBlurBuild();
                // 3.37：保留当前背景画面（连模糊层一起），换图在同一帧内完成，不闪
                StopRealtimeBlur(keepVisual: true);
                SetStaticPoolBackground(cached);
                return;
            }

            StopRealtimeBlur(keepVisual: true);

            var raw = LoadStaticBlurSource(coverPath, isDefaultCover);
            if (raw == null)
            {
                PoolBgImage.Source = null;
                FadePoolBackground(0);
                UpdateStatusTextContrast();
                return;
            }

            // 3.40.1：切换卡池时旧背景还在，直接同步算好模糊图再换。
            // 以前这里给旧画面挂上 GPU BlurEffect 再换 Source，效果层重建会有一帧空白，
            // 深色主题 / 封面较暗时看起来就是「模糊背景黑一下」。
            bool hasBackground = PoolBgImage.Source != null && PoolBgImage.Opacity > 0.01;
            if (hasBackground)
            {
                var blurred = ImageBlurUtil.MakeBlurred(raw, App.MainBackgroundBlurRadius * 0.9, BlurWorkWidth) ?? raw;
                if (_staticBlurCache.Count >= MaxStaticBlurCache) _staticBlurCache.Clear();
                _staticBlurCache[key] = blurred;
                SetStaticPoolBackground(blurred);
                return;
            }

            // 首次进入主界面（还没有背景）：先用原图 + GPU 模糊立刻可见，再排队算缓存版
            ApplyPoolBgBlur();
            if (!ReferenceEquals(PoolBgImage.Source, raw)) PoolBgImage.Source = raw;
            FadePoolBackground(1);

            ScheduleStaticBlurBuild(coverPath, isDefaultCover, key);
        }

        private void ScheduleStaticBlurBuild(string coverPath, bool isDefaultCover, string key)
        {
            try
            {
                _staticBlurPendingKey = key;
                _staticBlurPendingPath = coverPath;
                _staticBlurPendingDefault = isDefaultCover;

                if (_staticBlurTimer == null)
                {
                    _staticBlurTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
                    _staticBlurTimer.Tick += StaticBlurTimer_Tick;
                }

                // 拖动强度滑块时每一步都会走到这里：重新计时，停下来才真正算一次
                _staticBlurTimer.Stop();
                _staticBlurTimer.Start();
            }
            catch { }
        }

        private void CancelStaticBlurBuild()
        {
            try
            {
                _staticBlurPendingKey = "";
                if (_staticBlurTimer != null) _staticBlurTimer.Stop();
            }
            catch { }
        }

        private void StaticBlurTimer_Tick(object? sender, EventArgs e)
        {
            try
            {
                if (_staticBlurTimer != null) _staticBlurTimer.Stop();

                string key = _staticBlurPendingKey;
                if (string.IsNullOrEmpty(key) || !App.MainBackgroundBlur) return;

                string path = _staticBlurPendingPath;
                bool isDefault = _staticBlurPendingDefault;

                // 排队期间又换了卡池 / 强度：这次就不算了，等新的那次
                if (!string.Equals(StaticBlurKey(path, isDefault), key, StringComparison.OrdinalIgnoreCase)) return;

                var src = LoadStaticBlurSource(path, isDefault);
                if (src == null) return;

                // 工作宽度 960：模糊本身会抹掉细节，960 再放大到窗口足够细腻
                // 低配设备降到 640，缩小计算量与内存占用
                var blurWatch = System.Diagnostics.Stopwatch.StartNew();
                var blurred = ImageBlurUtil.MakeBlurred(src, App.MainBackgroundBlurRadius * 0.9, BlurWorkWidth) ?? src;
                blurWatch.Stop();
                RuntimeLog.Info($"背景模糊生成：{(isDefault ? "默认封面" : Path.GetFileName(path))}，{blurred.PixelWidth}x{blurred.PixelHeight}，强度={App.MainBackgroundBlurRadius:0}，耗时={blurWatch.ElapsedMilliseconds}ms");

                if (_staticBlurCache.Count >= MaxStaticBlurCache) _staticBlurCache.Clear();
                _staticBlurCache[key] = blurred;

                // 只有「主界面还在用这个封面 + 这张背景」时才把 GPU 模糊换成缓存位图
                if (IsVisible && _currentPoolIndex >= 0 && _currentPoolIndex < _allPools.Count)
                {
                    string current = PoolCover.GetOriginalCoverPathForDisplay(_allPools[_currentPoolIndex].Dir);
                    bool stillCurrent = isDefault
                        ? string.IsNullOrEmpty(current) || !File.Exists(current)
                        : string.Equals(current, path, StringComparison.OrdinalIgnoreCase);

                    if (stillCurrent && string.Equals(_staticBlurPendingKey, key, StringComparison.OrdinalIgnoreCase))
                        SetStaticPoolBackground(blurred);
                }
            }
            catch { }
        }

        /// <summary>把已经糊好的静态背景贴上去（不再挂 GPU 模糊，避免切页回来重新栅格化）。</summary>
        private void SetStaticPoolBackground(BitmapSource bitmap)
        {
            try
            {
                if (PoolBgImage == null || bitmap == null) return;

                bool same = ReferenceEquals(PoolBgImage.Source, bitmap);
                PoolBgImage.Effect = null;
                PoolBgImage.Source = bitmap;

                // 同一张图（例如刚从别的页面回来）不再重新淡入，直接显示，避免闪一下
                if (same && PoolBgImage.Opacity >= 0.99) PoolBgImage.Opacity = 1;
                else FadePoolBackground(1);

                UpdateStatusTextContrast();
            }
            catch { }
        }

        // ================================================================
        // 视频 / GIF 封面的「实时模糊背景」（3.32：逐帧跟随）
        // ================================================================

        /// <summary>
        /// 3.61：背景模糊开启时，底部状态文字、右侧「抽取动画」「查看抽取报告」加一层底衬。
        /// 3.63：底衬改成与其它按钮一致的亚克力材质（半透明填充）。
        /// 3.64：取消灰色细边框；「抽取动画」与「查看抽取报告」共用一块底衬；
        /// 简洁布局下左区换成「抽取详情 / 查看抽取报告」两个按钮，用同一款底衬。
        /// 文字颜色仍然交还给主题资源，
        /// 「获得 3 星」「UP 3 星」「保底提示」这些有特殊含义的颜色一律不动。
        /// </summary>
        private void UpdateStatusTextContrast()
        {
            try
            {
                if (StatusScrim == null || BottomStatsGrid == null) return;

                bool compact = IsCompactLayout;
                bool statsVisible = !compact
                                    && _drawButtonsVisible
                                    && (PanelStatsNormal?.Visibility == Visibility.Visible
                                        || PanelStatsAdvanced?.Visibility == Visibility.Visible);

                bool blurActive = App.MainBackgroundBlur
                                  && PoolBgImage != null
                                  && PoolBgImage.Source != null
                                  && PoolBgImage.Opacity > 0.01
                                  // 没有卡池时状态区是收起的，不要留一块空底衬
                                  && BottomStatsGrid.Visibility == Visibility.Visible
                                  && statsVisible;

                // 文字颜色跟随主题：清掉这里以前设过的颜色，让 XAML 里的主题资源重新生效
                ResetStatusTextColors();

                Brush fill = blurActive ? ThemeManager.GetBrush("Ui.AcrylicFill") : null;

                StatusScrim.Background = fill ?? Brushes.Transparent;
                StatusScrim.BorderThickness = new Thickness(0);   // 3.64：不再画灰色边框

                Brush chrome = App.MainBackgroundBlur
                               && PoolBgImage != null
                               && PoolBgImage.Source != null
                               && PoolBgImage.Opacity > 0.01
                    ? (ThemeManager.GetBrush("Ui.AcrylicFill"))
                    : null;
                ApplyChromeScrim(chrome);
            }
            catch { }
        }

        /// <summary>右侧开关块 / 简洁布局按钮块的共用底衬（不画边框）。</summary>
        private void ApplyChromeScrim(Brush fill)
        {
            try
            {
                if (ChkDrawAnimationShell != null)
                {
                    bool visible = _drawButtonsVisible
                                   && ChkDrawAnimationShell.Visibility == Visibility.Visible;
                    ChkDrawAnimationShell.Background = (fill != null && visible) ? fill : Brushes.Transparent;
                    ChkDrawAnimationShell.BorderThickness = new Thickness(0);
                }
                if (CompactStatsShell != null)
                {
                    bool visible = _drawButtonsVisible && IsCompactLayout;
                    // 3.74.1：悬浮「抽取详情」时整块半透明底衬一起加深（用 AcrylicFillHover），
                    // 而不是只在里面那小块按钮上盖一层深色
                    Brush shellFill = fill;
                    if (shellFill != null && visible && CompactStatsShell.IsMouseOver)
                        shellFill = ThemeManager.GetBrush("Ui.AcrylicFillHover");
                    CompactStatsShell.Background = (shellFill != null && visible) ? shellFill : Brushes.Transparent;
                    CompactStatsShell.BorderThickness = new Thickness(0);
                }
                if (BtnViewReport != null)
                {
                    BtnViewReport.Background = Brushes.Transparent;
                    BtnViewReport.BorderThickness = new Thickness(0);
                    BtnViewReport.BorderBrush = Brushes.Transparent;
                }
                if (BtnDrawStats != null)
                {
                    BtnDrawStats.Background = Brushes.Transparent;
                    BtnDrawStats.BorderThickness = new Thickness(0);
                    BtnDrawStats.BorderBrush = Brushes.Transparent;
                }
            }
            catch { }
        }

        /// <summary>
        /// 文字颜色跟随主题：把 XAML 里的主题资源重新挂回去。
        /// 不能用 ClearValue —— 它会把 XAML 里的 DynamicResource 一起清掉，
        /// 深色主题下文字会变回默认黑色，压在灰底衬上几乎看不清。
        /// </summary>
        private void ResetStatusTextColors()
        {
            try
            {
                if (TxtNoRepeatLabel != null)
                    TxtNoRepeatLabel.SetResourceReference(TextBlock.ForegroundProperty, "Fg_000000");
                if (TxtDrawCountNormal != null)
                    TxtDrawCountNormal.SetResourceReference(TextBlock.ForegroundProperty, "Fg_000000");
                if (TxtDrawCountAdvanced != null)
                    TxtDrawCountAdvanced.SetResourceReference(TextBlock.ForegroundProperty, "Fg_000000");

                // 「重置」「本次抽取详情」两个链接里的图标与文字
                SetForegroundResourceInTree(TxtResetHyperlink, "Fg_000000");
                SetForegroundResourceInTree(TxtDrawDetailLink, "Fg_000000");
            }
            catch { }
        }

        private static void SetForegroundResourceInTree(DependencyObject root, string key)
        {
            if (root == null) return;
            if (root is TextBlock block) block.SetResourceReference(TextBlock.ForegroundProperty, key);
            int count = 0;
            try { count = VisualTreeHelper.GetChildrenCount(root); } catch { }
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = null;
                try { child = VisualTreeHelper.GetChild(root, i); } catch { }
                if (child != null) SetForegroundResourceInTree(child, key);
            }
        }

        /// <summary>把当前模糊强度应用到背景图（GPU BlurEffect；改动强度立刻生效）。</summary>
        /// <remarks>3.82.1：缓存已应用的半径 —— 视频背景每帧不再重复建效果层 / 重建资源引用。</remarks>
        private void ApplyPoolBgBlur()
        {
            try
            {
                if (PoolBgImage == null) return;

                if (_bgBlurEffect == null)
                {
                    _bgBlurEffect = new BlurEffect
                    {
                        KernelType = KernelType.Gaussian,
                        RenderingBias = RenderingBias.Performance
                    };
                }

                // 滑块 0~100 → 屏幕上的模糊半径（与原 CPU 模糊的视觉强度接近）
                // 3.75.1：0 表示完全不模糊，去掉效果层，直接用原图（否则 Radius 强制成 1 会有
                // 「缩小的图再放大」的像素块，看起来像马赛克）
                double radius = Math.Max(0.0, App.MainBackgroundBlurRadius * 0.9);
                if (Math.Abs(radius - _bgBlurAppliedRadius) < 0.01 && PoolBgImage.Effect != null) return;

                _bgBlurAppliedRadius = radius;
                _bgBlurEffect.Radius = radius;
                PoolBgImage.Effect = radius > 0.5 ? _bgBlurEffect : null;
            }
            catch { }
        }

        /// <summary>3.82.1：ApplyPoolBgBlur 上一次真正写进 Effect 的半径。</summary>
        private double _bgBlurAppliedRadius = double.NaN;

        /// <summary>
        /// GIF / 视频封面背景：
        /// 视频在 CompositionTarget.Rendering 里逐帧截取当前画面；
        /// GIF 按每一帧自己的延迟推进。画面直接作为 Image.Source，模糊交给 GPU，
        /// 所以不用每帧重算高斯模糊（之前 400 ms 才更新一次，看起来像没同步）。
        /// </summary>
        private void StartRealtimeBlur(string coverPath, bool isVideo)
        {
            // 3.82.1：视频背景优先走 GPU 合成；低配 / 远程桌面 / 抓帧回退开关时保持原抓帧路径。
            bool wantGpu = isVideo && !UseCoverAudioRelay && CanUseGpuBlurComposite();

            // 同一个封面只是调模糊强度（选项页拖动滑块）：不重启 MediaPlayer / GIF，避免画面从头开始
            if (string.Equals(_bgBlurSourcePath, coverPath, StringComparison.OrdinalIgnoreCase)
                && (_bgBlurPlayer != null || _bgBlurGif != null || _bgBlurDrawingImage != null)
                && _bgBlurGpuComposite == wantGpu)
            {
                ApplyPoolBgBlur();

                // 3.76.10：实验性模式下离开主页只是暂停，回来重新对齐继续
                if (UseCoverAudioRelay && _bgBlurPlayer != null)
                {
                    try { SyncRealtimeBlurToCover(); } catch { }
                    try { _bgBlurPlayer.Play(); } catch { }
                    if (!_bgBlurRenderingHooked)
                    {
                        try { CompositionTarget.Rendering += OnBgBlurRendering; _bgBlurRenderingHooked = true; } catch { }
                    }
                    SafeUpdateRealtimeBlurFrame();
                    ScheduleBlurResync();
                    StartBlurSyncTimer();
                }
                return;
            }

            // 3.76.10：实验性模式下直接复用常驻播放器的画面做背景（和声音同源）
            if (isVideo && UseCoverAudioRelay && CoverAudioRelay.IsPlayingPath(coverPath) && CoverAudioRelay.FrameSource != null)
            {
                if (_bgBlurPlayer != null)
                {
                    try { _bgBlurPlayer.MediaEnded -= OnBgBlurMediaEnded; } catch { }
                    try { _bgBlurPlayer.MediaOpened -= BgBlurPlayer_MediaOpened; } catch { }
                    try { _bgBlurPlayer.Stop(); } catch { }
                    try { _bgBlurPlayer.Close(); } catch { }
                    _bgBlurPlayer = null;
                }
                _bgBlurSourcePath = coverPath;
                _bgBlurApplied = false;
                _bgBlurGpuComposite = false;
                ApplyPoolBgBlur();
                SafeUpdateRealtimeBlurFrame();
                if (!_bgBlurRenderingHooked)
                {
                    try { CompositionTarget.Rendering += OnBgBlurRendering; _bgBlurRenderingHooked = true; } catch { }
                }
                return;
            }

            // 3.37：切换实时背景时保留上一帧（含模糊层），新帧就绪后直接替换，避免闪一下
            StopRealtimeBlur(keepVisual: true);
            _bgBlurSourcePath = coverPath;
            _bgBlurApplied = false;
            _bgBlurGpuComposite = wantGpu;
            if (isVideo && App.EnableStartupProbe)
                RuntimeLog.Info($"[BlurBg] mode={(wantGpu ? "gpu" : "cpu30")} cover={Path.GetFileName(coverPath)}");
            ApplyPoolBgBlur();

            try
            {
                if (isVideo)
                {
                    // 3.82.1-Snapshot-3（B2）：封面视频已经是 MediaPlayer + VideoDrawing，
                    // 背景直接复用同一个 Player —— 同一帧、无需校准、少一条解码管线。
                    if (wantGpu && _activeVideo != null && _activeVideo.IsGpu && _activeVideo.Player != null)
                    {
                        double vw = Math.Max(1, _activeVideo.NaturalVideoWidth);
                        double vh = Math.Max(1, _activeVideo.NaturalVideoHeight);
                        _bgBlurVideoDrawing = new VideoDrawing
                        {
                            Player = _activeVideo.Player,
                            Rect = new Rect(0, 0, vw, vh)
                        };
                        var bgGroup = new DrawingGroup();
                        bgGroup.Children.Add(_bgBlurVideoDrawing);
                        _bgBlurDrawingImage = new DrawingImage(bgGroup);
                        // 不要 Freeze：DrawingImage / VideoDrawing 必须保持可变，MediaPlayer 才能逐帧刷新
                        _bgBlurApplied = true;
                        ApplyPoolBgBlur();
                        PoolBgImage.Source = _bgBlurDrawingImage;
                        FadePoolBackground(1);
                        UpdateStatusTextContrast();
                        return;
                    }

                    _bgBlurPlayer = new MediaPlayer { Volume = 0 };
                    _bgBlurPlayer.IsMuted = true;
                    // 3.33：主界面封面视频会循环播放；背景播放器也必须循环，
                    // 否则第二次播放时停在最后一帧，背景不再变化。
                    _bgBlurPlayer.MediaEnded += OnBgBlurMediaEnded;
                    // 3.76.4：从别的页面回到主页时，封面视频已经在中途；
                    // 背景播放器刚打开（从 0 开始），必须在 MediaOpened 后对齐到视频进度，否则背景会从头播、和封面错开
                    _bgBlurPlayer.MediaOpened += BgBlurPlayer_MediaOpened;

                    if (wantGpu)
                    {
                        // 3.82.1：GPU 合成 —— 背景画面由 VideoDrawing 逐帧交给合成器，
                        // 不再每帧 RenderTargetBitmap 抓帧 + 两次 CopyPixels 判断。
                        _bgBlurVideoDrawing = new VideoDrawing { Player = _bgBlurPlayer, Rect = new Rect(0, 0, 1, 1) };
                        var group = new DrawingGroup();
                        group.Children.Add(_bgBlurVideoDrawing);
                        _bgBlurDrawingImage = new DrawingImage(group);
                        // 不要 Freeze：DrawingImage / VideoDrawing 必须保持可变，MediaPlayer 才能逐帧刷新
                    }

                    _bgBlurPlayer.Open(new Uri(coverPath, UriKind.Absolute));
                    _bgBlurPlayerOpenedUtc = DateTime.UtcNow;
                    _bgBlurPlayer.Play();

                    // 封面视频已经在播时（封面没有被重载），直接把背景对齐到它的进度
                    SyncRealtimeBlurToCover();
                    StartBlurSyncTimer();
                }
                else
                {
                    // 3.36：封面 GIF 自己就在逐帧播放，背景直接共用它的解码器与帧号，
                    // 不再单独开一套计时器 —— 否则两边各自从第 0 帧开始，回来时永远差几帧。
                    _bgBlurGif = _gifDecoder;
                    _bgBlurGifIndex = _gifFrameIndex;
                    _bgBlurSharesCoverGif = _bgBlurGif != null;

                    if (_bgBlurGif == null)
                    {
                        _bgBlurGif = ImageHelper.LoadGifFromFile(coverPath);
                        _bgBlurGifIndex = 0;
                        _bgBlurSharesCoverGif = false;
                    }

                    if (_bgBlurGif == null || _bgBlurGif.Frames.Count == 0)
                    {
                        StopRealtimeBlur();
                        FadePoolBackground(0);
                        return;
                    }
                }
            }
            catch
            {
                StopRealtimeBlur();
                FadePoolBackground(0);
                return;
            }

            // 先糊出第一帧，避免等第一帧回调才出现背景
            SafeUpdateRealtimeBlurFrame();

            // 实时背景（视频 / GIF）是媒体画面，不是界面过渡动画；
            // 「禁用动画」只关闭界面动画，不能停掉这里的逐帧刷新。
            if (isVideo)
            {
                // 3.82.1：GPU 合成路径由合成器逐帧刷新，不订阅 Rendering；
                // 只有实验模式（常驻播放器取帧）和抓帧兜底需要每帧回调。
                if (!wantGpu && !_bgBlurRenderingHooked)
                {
                    CompositionTarget.Rendering += OnBgBlurRendering;
                    _bgBlurRenderingHooked = true;
                }
            }
            else
            {
                // GIF：按帧延迟推进，每换一帧就换背景。
                // 3.36：已经和封面共用解码器时由封面的计时器驱动，这里不再重复启动。
                if (!_bgBlurSharesCoverGif)
                {
                    _bgBlurTimer = new DispatcherTimer { Interval = GetFrameDelay(_bgBlurGif.Frames[0]) };
                    _bgBlurTimer.Tick += BgBlurGifTimer_Tick;
                    _bgBlurTimer.Start();
                }
            }
        }

        // ================================================================
        // 3.82.1：GPU 合成 / 抓帧兜底 / 错峰启动 / 同步校准
        // ================================================================

        /// <summary>
        /// 视频封面背景是否走 GPU 合成（VideoDrawing + DrawingImage）。
        /// 低性能模式、「加载速度优先」、远程桌面、显卡等级不足或内部回退开关时返回 false。
        /// </summary>
        private static bool CanUseGpuBlurComposite()
        {
            try
            {
                if (App.BlurRenderMode == App.BlurRenderModeKind.Cpu30) return false;
                if (App.LowEndMode) return false;
                if (App.RenderPreference == App.RenderPreferenceKind.Fast) return false;
                if (App.IsRemoteSession) return false;
                // Tier 低于 2（无硬件加速）时 VideoDrawing 可能不出画面
                if ((RenderCapability.Tier >> 16) < 2) return false;
            }
            catch { return false; }
            return true;
        }

        /// <summary>3.82.1：B1 周期校准定时器（2 秒一次，非强制，偏差小于阈值不 seek）。</summary>
        private void StartBlurSyncTimer()
        {
            try
            {
                if (_bgBlurSyncTimer == null)
                {
                    _bgBlurSyncTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(BlurSyncIntervalMs) };
                    _bgBlurSyncTimer.Tick += (s, e) => SyncBlurToCover(force: false);
                }
                _bgBlurSyncTimer.Stop();
                _bgBlurSyncTimer.Start();
            }
            catch { }
        }

        /// <summary>
        /// B1 同步：把背景播放器对齐到封面视频的进度。
        /// force = 事件驱动（打开 / 换层 / 回页面），忽略阈值与间隔；
        /// 非强制 = 周期检查，偏差 ≤ 120ms 不 seek，避免画面跳变与解码器抖动。
        /// </summary>
        private void SyncBlurToCover(bool force)
        {
            try
            {
                if (_bgBlurPlayer == null) return;
                var cover = _activeVideo;
                if (cover?.Source is not Uri coverUri) return;
                if (!string.Equals(coverUri.LocalPath, _bgBlurSourcePath, StringComparison.OrdinalIgnoreCase)) return;
                if (!force && (DateTime.UtcNow - _lastBlurSyncUtc).TotalMilliseconds < BlurSyncIntervalMs) return;

                TimeSpan coverPos;
                try { coverPos = cover.Position; } catch { return; }

                // 3.76.10：实验性模式下以常驻播放器的音频进度为基准
                if (UseCoverAudioRelay)
                {
                    try
                    {
                        var audioPos = CoverAudioRelay.Position;
                        if (audioPos > TimeSpan.Zero) coverPos = audioPos;
                    }
                    catch { }
                }

                double driftMs;
                try { driftMs = Math.Abs((coverPos - _bgBlurPlayer.Position).TotalMilliseconds); }
                catch { driftMs = double.MaxValue; }

                _lastBlurSyncUtc = DateTime.UtcNow;

                // 偏差在容忍范围内就不 seek：即使是事件驱动的强制校准，
                // 已对齐时再 seek 会让画面白跳一下（实测 MediaOpened 复核时常见 30~100ms）
                if (driftMs <= BlurSyncToleranceMs) return;

                try { _bgBlurPlayer.Position = coverPos; } catch { return; }
                try { _bgBlurPlayer.Play(); } catch { }
                LogBlurSyncProbe(driftMs, coverPos);
            }
            catch { }
        }

        /// <summary>3.82.1：同步探针（默认关闭，RS_BLUR_SYNC_PROBE=1 时输出，供冒烟与排障断言）。</summary>
        private static void LogBlurSyncProbe(double driftMs, TimeSpan coverPos)
        {
            if (!App.LogBlurSyncProbe) return;
            string drift = (double.IsNaN(driftMs) || driftMs > 1e9) ? "n/a" : driftMs.ToString("0");
            RuntimeLog.Info($"[BlurSync] drift={drift}ms pos={coverPos.TotalMilliseconds:0}ms");
        }

        /// <summary>3.82.1：封面视频是否已经出过画面并且就是当前封面。</summary>
        private bool IsCoverVideoShowing(string coverPath)
        {
            try
            {
                if (_activeVideo == null || _activeVideo.Visibility != Visibility.Visible) return false;
                if (!string.Equals(_videoOpenedPath, coverPath, StringComparison.OrdinalIgnoreCase)) return false;
                return _activeVideo.Source is Uri u
                       && string.Equals(u.LocalPath, coverPath, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        /// <summary>3.82.1：视频封面还没出画面 —— 先挂起背景，1.5 秒兜底防 MediaOpened 不来。</summary>
        private void SchedulePendingRealtimeBlur(string coverPath)
        {
            try
            {
                _pendingRealtimeBlurCover = coverPath;
                if (_pendingBlurFallbackTimer == null)
                {
                    _pendingBlurFallbackTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
                    _pendingBlurFallbackTimer.Tick += (s, e) =>
                    {
                        try
                        {
                            if (_pendingBlurFallbackTimer != null) _pendingBlurFallbackTimer.Stop();
                            TryStartPendingRealtimeBlur(fromFallback: true);
                        }
                        catch { }
                    };
                }
                _pendingBlurFallbackTimer.Stop();
                _pendingBlurFallbackTimer.Start();
            }
            catch { }
        }

        private void CancelPendingRealtimeBlur()
        {
            try
            {
                _pendingRealtimeBlurCover = "";
                if (_pendingBlurFallbackTimer != null) _pendingBlurFallbackTimer.Stop();
            }
            catch { }
        }

        /// <summary>3.82.1：封面视频出画面（MediaOpened / 换层）后启动挂起的背景。</summary>
        private void TryStartPendingRealtimeBlur(bool fromFallback = false)
        {
            try
            {
                string cover = _pendingRealtimeBlurCover;
                if (string.IsNullOrEmpty(cover)) return;
                if (!App.MainBackgroundBlur) { CancelPendingRealtimeBlur(); return; }
                if (_currentPoolIndex < 0 || _currentPoolIndex >= _allPools.Count) return;

                string now = PoolCover.GetOriginalCoverPathForDisplay(_allPools[_currentPoolIndex].Dir);
                if (!string.Equals(now, cover, StringComparison.OrdinalIgnoreCase)) { CancelPendingRealtimeBlur(); return; }

                // 正常路径只等封面真的出画面；兜底定时器才允许自行打开（防 MediaOpened 不来）
                if (!fromFallback && !IsCoverVideoShowing(cover)) return;

                CancelPendingRealtimeBlur();
                StartRealtimeBlur(cover, isVideo: true);
            }
            catch { }
        }

        private void BgBlurGifTimer_Tick(object sender, EventArgs e)
        {
            try
            {
                // 3.36：封面 GIF 已经加载出来了 —— 交给封面的帧计时器驱动，不再各走各的
                if (_gifDecoder != null)
                {
                    AttachBackgroundToCoverGif();
                    return;
                }

                if (_bgBlurGif == null || _bgBlurGif.Frames.Count == 0) return;
                _bgBlurGifIndex = (_bgBlurGifIndex + 1) % _bgBlurGif.Frames.Count;
                SafeUpdateRealtimeBlurFrame();

                if (_bgBlurTimer != null && _bgBlurGif != null && _bgBlurGif.Frames.Count > 0)
                    _bgBlurTimer.Interval = GetFrameDelay(_bgBlurGif.Frames[_bgBlurGifIndex]);
            }
            catch { }
        }

        /// <summary>
        /// 3.36：把背景 GIF 接到封面的解码器上 —— 同一个解码器、同一个帧号，
        /// 背景和封面就是同一帧画面，不会因为两边启动时间不同而错位。
        /// </summary>
        private void AttachBackgroundToCoverGif()
        {
            if (_gifDecoder == null) return;
            if (_gifDecoder.Frames.Count == 0) return;

            if (!ReferenceEquals(_bgBlurGif, _gifDecoder) || !_bgBlurSharesCoverGif)
            {
                _bgBlurGif = _gifDecoder;
                _bgBlurSharesCoverGif = true;

                try
                {
                    if (_bgBlurTimer != null)
                    {
                        _bgBlurTimer.Stop();
                        _bgBlurTimer.Tick -= BgBlurGifTimer_Tick;
                        _bgBlurTimer = null;
                    }
                }
                catch { }
            }

            _bgBlurGifIndex = _gifFrameIndex;
            SafeUpdateRealtimeBlurFrame();
        }

        private void OnBgBlurRendering(object sender, EventArgs e)
        {
            if (_bgBlurPlayer == null) return;
            if (PoolBgImage == null || PoolBgImage.Opacity <= 0.01) return;

            // 3.82.1：抓帧兜底路径限制 30fps（33ms），避免每帧抓帧拖慢界面；
            // 实验模式沿用常驻播放器取帧，保持逐帧，不改动其行为。
            if (!UseCoverAudioRelay
                && (DateTime.UtcNow - _lastCpuBlurFrameUtc).TotalMilliseconds < 33)
                return;
            _lastCpuBlurFrameUtc = DateTime.UtcNow;

            SafeUpdateRealtimeBlurFrame();
        }

        /// <summary>背景视频循环：播完回到开头继续，否则第二次播放会停在最后一帧。</summary>
        private void OnBgBlurMediaEnded(object? sender, EventArgs e)
        {
            try
            {
                if (_bgBlurPlayer == null) return;
                _bgBlurPlayer.Position = TimeSpan.Zero;
                _bgBlurPlayer.Play();
                // 背景自己先循环时不要马上被周期校准拉回结尾：等封面也循环（DisplayVideo_MediaEnded）
                _lastBlurSyncUtc = DateTime.UtcNow;
            }
            catch { }
        }

        /// <summary>
        /// 3.76.4：背景播放器打开完成后，对齐到封面视频的当前进度。
        /// 返回主页时视频已经从中途继续，背景播放器从 0 打开，不对齐就会「背景从头播、和封面错开」。
        /// 视频那边 seek 是异步的，所以 160ms 后再补一次对齐。
        /// </summary>
        private void BgBlurPlayer_MediaOpened(object? sender, EventArgs e)
        {
            try
            {
                if (sender is not MediaPlayer mp) return;
                if (!ReferenceEquals(mp, _bgBlurPlayer)) return;
                if (App.EnableStartupProbe)
                    RuntimeLog.Info($"[Startup] MediaOpened:blur={RuntimeLog.Elapsed.TotalMilliseconds:0}ms");

                if (_bgBlurGpuComposite)
                {
                    // 3.82.1：GPU 合成 —— 按自然尺寸设置绘制区域，拉伸交给 Image 的 UniformToFill
                    int vw = mp.NaturalVideoWidth, vh = mp.NaturalVideoHeight;
                    if (vw > 0 && vh > 0 && _bgBlurVideoDrawing != null
                        && _bgBlurDrawingImage != null && PoolBgImage != null)
                    {
                        _bgBlurVideoDrawing.Rect = new Rect(0, 0, vw, vh);
                        ApplyPoolBgBlur();
                        PoolBgImage.Source = _bgBlurDrawingImage;
                        if (!_bgBlurApplied) { FadePoolBackground(1); _bgBlurApplied = true; }
                        UpdateStatusTextContrast();
                        // 淡入刚开始时 Opacity 还是 0，底衬判断会落空；下一帧再补一次
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            try { if (ReferenceEquals(mp, _bgBlurPlayer)) UpdateStatusTextContrast(); } catch { }
                        }), DispatcherPriority.Background);
                    }
                }
                else
                {
                    SafeUpdateRealtimeBlurFrame();
                }

                SyncRealtimeBlurToCover();

                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
                timer.Tick += (s2, e2) =>
                {
                    timer.Stop();
                    try
                    {
                        if (ReferenceEquals(mp, _bgBlurPlayer))
                        {
                            SyncRealtimeBlurToCover();
                            if (!_bgBlurGpuComposite) SafeUpdateRealtimeBlurFrame();
                        }
                    }
                    catch { }
                };
                timer.Start();
            }
            catch { }
        }

        /// <summary>
        /// 3.36：背景播放器是独立的一套 MediaPlayer（为了逐帧抓画面），它往往比封面更早开始。
        /// 封面真正出画面后，把背景对齐到封面的播放位置，两者就不会一直错位。
        /// </summary>
        private void SyncRealtimeBlurToCover()
        {
            try
            {
                if (_bgBlurPlayer == null || _activeVideo == null) return;
                // 3.82.1-Snapshot-3（B2）：背景与封面共用同一个 Player，不需要校准
                if (_bgBlurGpuComposite && _activeVideo.IsGpu) return;
                SyncBlurToCover(force: true);
            }
            catch { }
        }

        /// <summary>3.76.10：实验性模式下视频 seek 是异步的，稍后再对齐两次背景。</summary>
        private void ScheduleBlurResync()
        {
            try
            {
                var t1 = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
                t1.Tick += (s, e) =>
                {
                    t1.Stop();
                    try
                    {
                        SyncRealtimeBlurToCover();
                        SafeUpdateRealtimeBlurFrame();
                    }
                    catch { }
                };
                t1.Start();

                var t2 = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
                t2.Tick += (s, e) =>
                {
                    t2.Stop();
                    try
                    {
                        SyncRealtimeBlurToCover();
                        SafeUpdateRealtimeBlurFrame();
                    }
                    catch { }
                };
                t2.Start();
            }
            catch { }
        }

        /// <summary>
        /// 停止实时模糊背景（视频 / GIF）。
        /// keepVisual = true 时保留最后一帧画面和 GPU 模糊效果：离开主界面时用，
        /// 这样返回主界面时不会先看到一张被放大的 320px 原始帧（看起来像素化）。
        /// </summary>
        private void StopRealtimeBlur(bool keepVisual = false)
        {
            try
            {
                if (_bgBlurRenderingHooked)
                {
                    CompositionTarget.Rendering -= OnBgBlurRendering;
                    _bgBlurRenderingHooked = false;
                }
            }
            catch { }

            try
            {
                if (_bgBlurTimer != null)
                {
                    _bgBlurTimer.Stop();
                    _bgBlurTimer.Tick -= BgBlurGifTimer_Tick;
                    _bgBlurTimer = null;
                }
            }
            catch { }

            try
            {
                if (_bgBlurSyncTimer != null) _bgBlurSyncTimer.Stop();
            }
            catch { }

            _bgBlurGif = null;
            _bgBlurGifIndex = 0;

            // 3.82.1：GPU 合成路径先把当前画面抓成一张静态占位帧，再关播放器；
            // 否则切池 / 离开主页时会黑一下，或留下一个引用已关闭 MediaPlayer 的 DrawingImage。
            bool wasGpu = _bgBlurGpuComposite;
            if (keepVisual && wasGpu) KeepLastBlurFrame();

            if (_bgBlurPlayer != null)
            {
                try { _bgBlurPlayer.MediaEnded -= OnBgBlurMediaEnded; } catch { }
                try { _bgBlurPlayer.MediaOpened -= BgBlurPlayer_MediaOpened; } catch { }
                try { _bgBlurPlayer.Stop(); } catch { }
                try { _bgBlurPlayer.Close(); } catch { }
                _bgBlurPlayer = null;
            }
            if (_bgBlurVideoDrawing != null)
            {
                try { _bgBlurVideoDrawing.Player = null; } catch { }
                _bgBlurVideoDrawing = null;
            }
            _bgBlurDrawingImage = null;
            _bgBlurApplied = false;
            _bgBlurGpuComposite = false;
            _bgBlurSourcePath = "";
            _bgBlurSharesCoverGif = false;

            if (!keepVisual)
            {
                try
                {
                    if (PoolBgImage != null)
                    {
                        PoolBgImage.Effect = null;
                        if (wasGpu) PoolBgImage.Source = null;
                    }
                }
                catch { }
            }

            // 3.82.1：背景画面变化后重算一次底衬（不再挂在每帧路径里）
            UpdateStatusTextContrast();
        }

        /// <summary>
        /// 3.82.1：GPU 合成路径的「保留末帧」—— 关闭播放器前把当前画面抓成 320px 位图铺上，
        /// 切池 / 离开主页瞬间不会黑屏；背景本身有强模糊，320px 足够。
        /// </summary>
        private void KeepLastBlurFrame()
        {
            try
            {
                if (PoolBgImage == null) return;
                // 3.82.1-Snapshot-3（B2）：没有独立背景播放器时，从背景 DrawingImage 引用的封面 Player 取帧
                var player = _bgBlurVideoDrawing?.Player ?? _bgBlurPlayer;
                if (player == null) return;
                int vw = player.NaturalVideoWidth, vh = player.NaturalVideoHeight;
                if (vw <= 0 || vh <= 0) return;

                int w = 320, h = Math.Max(1, (int)Math.Round(w * (double)vh / vw));
                var visual = new DrawingVisual();
                using (var dc = visual.RenderOpen())
                    dc.DrawVideo(player, new Rect(0, 0, w, h));

                var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(visual);
                rtb.Freeze();
                if (!HasVisiblePixels(rtb) || IsNearlyBlack(rtb)) return;

                ApplyPoolBgBlur();
                PoolBgImage.Source = rtb;
            }
            catch { }
        }

        /// <summary>3.76.10：实验性模式下离开主页只暂停背景抓帧，保留播放器与最后一帧。</summary>
        private void PauseRealtimeBlur()
        {
            try
            {
                if (_bgBlurRenderingHooked)
                {
                    CompositionTarget.Rendering -= OnBgBlurRendering;
                    _bgBlurRenderingHooked = false;
                }
            }
            catch { }

            try
            {
                if (_bgBlurTimer != null)
                {
                    _bgBlurTimer.Stop();
                    _bgBlurTimer.Tick -= BgBlurGifTimer_Tick;
                    _bgBlurTimer = null;
                }
            }
            catch { }

            try { if (_bgBlurPlayer != null) _bgBlurPlayer.Pause(); } catch { }
            try { if (_bgBlurSyncTimer != null) _bgBlurSyncTimer.Stop(); } catch { }
        }

        private void SafeUpdateRealtimeBlurFrame()
        {
            try
            {
                // 3.76.8：关闭背景模糊后，任何延迟 / 残留回调都不许再把画面贴回去
                if (!App.MainBackgroundBlur) return;
                if (PoolBgImage == null) return;

                BitmapSource frame = null;

                // 3.82.1：GPU 合成路径不再抓帧；只有 GIF、实验模式、抓帧兜底需要取画面
                MediaPlayer videoSource = (UseCoverAudioRelay || !_bgBlurGpuComposite)
                    ? (CoverAudioRelay.FrameSource ?? _bgBlurPlayer)
                    : null;
                if (videoSource != null)
                {
                    int vw = videoSource.NaturalVideoWidth;
                    int vh = videoSource.NaturalVideoHeight;
                    if (vw > 0 && vh > 0)
                    {
                        // 背景本身是模糊的：截帧宽度 320 就够，越小每帧越便宜
                        int w = 320;
                        int h = Math.Max(1, (int)Math.Round(w * (double)vh / vw));

                        var visual = new DrawingVisual();
                        using (var dc = visual.RenderOpen())
                            dc.DrawVideo(videoSource, new Rect(0, 0, w, h));

                        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                        rtb.Render(visual);
                        rtb.Freeze();
                        // 3.76.7：黑帧 / 透明帧一律不上屏（保持上一帧），避免返回主页时黑屏闪烁
                        if (HasVisiblePixels(rtb) && !IsNearlyBlack(rtb)) frame = rtb;
                    }
                }
                else if (_bgBlurGif != null && _bgBlurGif.Frames.Count > 0)
                {
                    frame = _bgBlurGif.Frames[_bgBlurGifIndex % _bgBlurGif.Frames.Count];
                }

                if (frame == null) return;

                ApplyPoolBgBlur();
                PoolBgImage.Source = frame;
                if (!_bgBlurApplied)
                {
                    FadePoolBackground(1);
                    _bgBlurApplied = true;
                    // 3.82.1：底衬改在背景首次出现时刷新一次（原先每帧都遍历两棵子树重挂资源引用）
                    UpdateStatusTextContrast();
                }
            }
            catch { }
        }

        /// <summary>3.40.1：背景播放器刚打开的一小段时间内出现的纯黑帧不要拿去当背景。</summary>
        private bool IsOpeningBlackFrame(BitmapSource bmp)
        {
            try
            {
                if (_bgBlurPlayer == null) return false;
                if ((DateTime.UtcNow - _bgBlurPlayerOpenedUtc).TotalMilliseconds > 800) return false;
                return IsNearlyBlack(bmp);
            }
            catch { return false; }
        }

        /// <summary>采样判断整帧是否接近纯黑（视频刚打开时的空白帧）。</summary>
        private static bool IsNearlyBlack(BitmapSource bmp)
        {
            try
            {
                int w = bmp.PixelWidth, h = bmp.PixelHeight;
                if (w < 4 || h < 4) return false;

                // 3.76.8：只采样中间一小块（8x8）——每帧都要跑，不能再整帧拷贝（返回主页卡顿就是它）
                int sw = Math.Min(8, w), sh = Math.Min(8, h);
                int sx = Math.Max(0, w / 2 - sw / 2), sy = Math.Max(0, h / 2 - sh / 2);
                var pixels = new byte[sw * sh * 4];
                bmp.CopyPixels(new Int32Rect(sx, sy, sw, sh), pixels, sw * 4, 0);

                long sum = 0;
                for (int i = 0; i < pixels.Length; i += 4)
                    sum += (pixels[i] + pixels[i + 1] + pixels[i + 2]) / 3;

                return pixels.Length > 0 && sum / (pixels.Length / 4) < 12;
            }
            catch { return false; }
        }

        /// <summary>视频还没解出画面时整帧是透明的，这种帧不要拿去当背景。</summary>
        private static bool HasVisiblePixels(BitmapSource bmp)
        {
            try
            {
                int w = bmp.PixelWidth, h = bmp.PixelHeight;
                if (w < 4 || h < 4) return false;

                // 3.76.8：同样只采样中间一小块（8x8）
                int sw = Math.Min(8, w), sh = Math.Min(8, h);
                int sx = Math.Max(0, w / 2 - sw / 2), sy = Math.Max(0, h / 2 - sh / 2);
                var pixels = new byte[sw * sh * 4];
                bmp.CopyPixels(new Int32Rect(sx, sy, sw, sh), pixels, sw * 4, 0);

                for (int i = 3; i < pixels.Length; i += 4)
                    if (pixels[i] > 8) return true;
                return false;
            }
            catch { return true; }
        }

        private void FadePoolBackground(double target)
        {
            try
            {
                if (App.IsAnimationDisabled)
                {
                    PoolBgImage.Opacity = target;
                    UpdateStatusTextContrast();
                    return;
                }

                var anim = new System.Windows.Media.Animation.DoubleAnimation(target, TimeSpan.FromMilliseconds(280))
                {
                    EasingFunction = new System.Windows.Media.Animation.CubicEase
                    { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut }
                };
                // 3.82.1-Snapshot-14：淡入结束后刷新底部底衬。
                // 动画期间 PoolBgImage.Opacity 还是 0，UpdateStatusTextContrast 会判成「背景未就绪」
                // 而把底部半透明底衬设成透明；动画结束后又没有任何人再刷，底衬就一直缺失。
                anim.Completed += (s, e) =>
                {
                    try
                    {
                        PoolBgImage.BeginAnimation(UIElement.OpacityProperty, null);
                        PoolBgImage.Opacity = target;
                        UpdateStatusTextContrast();
                    }
                    catch { }
                };
                PoolBgImage.BeginAnimation(UIElement.OpacityProperty, anim);
            }
            catch { }
        }
        private void LoadPersonalizationForPool(PoolInfo pool)
        {
            try
            {
                if (pool == null) { _currentPersonalization = new PersonalizationSettings(); return; }
                try { if (PoolArchive.NeedsUnpack(pool.Dir)) PoolArchive.UnpackFromArchive(pool.Dir); } catch { }

                string persFile = Path.Combine(pool.Dir, "personalization.json");
                if (File.Exists(persFile))
                {
                    var loaded = PersonalizationSettings.Load(persFile);
                    _currentPersonalization = PoolArchive.ExpandAssetPaths(loaded, pool.Dir);
                }
                else _currentPersonalization = new PersonalizationSettings();
            }
            catch { _currentPersonalization = new PersonalizationSettings(); }
            UpdateDrawAnimationCheckboxVisibility();
        }

        /// <summary>
        /// 直接读取「即将选中卡池」的个性化配置来判断是否需要显示复选框，
        /// 不再依赖可能还是上一个卡池的内存状态。
        /// </summary>
        private void RefreshAnimationCheckboxForSelectedPool()
        {
            try
            {
                bool has = false;
                string dir = App.LastSelectedPoolDir;

                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                {
                    string persFile = Path.Combine(dir, "personalization.json");
                    if (File.Exists(persFile))
                    {
                        var loaded = PersonalizationSettings.Load(persFile);
                        if (loaded?.Items != null)
                        {
                            foreach (var it in loaded.Items)
                            {
                                if (it == null) continue;
                                if (!string.IsNullOrEmpty(it.AvatarFile) || !string.IsNullOrEmpty(it.IllustrationFile))
                                {
                                    has = true;
                                    break;
                                }
                            }
                        }
                    }
                }

                _shouldShowAnimationCheckbox = has;

                // 3.64：开关换成了 OptionToggle，可见性交给外层「抽取动画」那一行
                if (ChkDrawAnimation != null) ChkDrawAnimation.Visibility = Visibility.Visible;
                ApplyBottomChromeVisibility();
                try { UpdateStatusTextContrast(); } catch { }
            }
            catch { }
        }

        private bool HasPersonalizationContent()
        {
            var s = _currentPersonalization;
            if (s == null) return false;
            if (s.Items == null || s.Items.Count == 0) return false;

            foreach (var it in s.Items)
            {
                if (it == null) continue;
                if (!string.IsNullOrEmpty(it.AvatarFile)) return true;
                if (!string.IsNullOrEmpty(it.IllustrationFile)) return true;
            }
            return false;
        }

        private void UpdateDrawAnimationCheckboxVisibility()
        {
            if (ChkDrawAnimation == null) return;

            _shouldShowAnimationCheckbox = HasPersonalizationContent();

            try
            {
                ChkDrawAnimation.BeginAnimation(UIElement.OpacityProperty, null);
                ChkDrawAnimationShell?.BeginAnimation(UIElement.OpacityProperty, null);
            }
            catch { }
            ChkDrawAnimation.Opacity = 1;
            if (ChkDrawAnimationShell != null) ChkDrawAnimationShell.Opacity = 1;

            // 3.64：开关换成了 OptionToggle，用外层「抽取动画」那一行控制可见性
            ApplyBottomChromeVisibility();
            try { UpdateStatusTextContrast(); } catch { }
        }

        private void HideDefaultCoverName()
        {
            if (TxtDefaultCoverName != null) TxtDefaultCoverName.Visibility = Visibility.Collapsed;
        }

        private static BitmapImage LoadEmbeddedImage(string resourcePath)
        {
            return EmbeddedImageLoader.Load(resourcePath);
        }

        /// <summary>
        /// 强制重新加载当前卡池的封面。
        /// ★ 必须绕开 <see cref="LoadCoverForPool"/> 开头「封面路径没变就直接返回」的短路：
        ///   从选项页回来 / 切换动画开关后，视频与 GIF 已经被停掉，短路会让封面再也不出现。
        /// 400 ms 内重复调用只算一次，避免「进入动画 + 选项变更通知」同时触发两遍。
        /// </summary>
        private void ReloadCurrentCover(bool force = false)
        {
            try
            {
                if (_currentPoolIndex < 0 || _currentPoolIndex >= _allPools.Count) return;
                // 3.36：进入动画时要跳过 400 ms 防抖，否则封面会晚于背景开始播放
                if (!force && (DateTime.UtcNow - _lastCoverReloadUtc).TotalMilliseconds < 400) return;

                _lastCoverReloadUtc = DateTime.UtcNow;
                _lastLoadedCoverPath = null;
                LoadCoverForPool(_allPools[_currentPoolIndex]);
            }
            catch { }
        }

        private DateTime _lastCoverReloadUtc = DateTime.MinValue;

        /// <summary>当前封面内容尺寸（图片 / GIF 的像素尺寸、视频的自然尺寸），用于圆角按实际显示区域裁剪。</summary>
        private Size _coverContentSize = Size.Empty;
        /// <summary>当前卡池是否开启「圆角封面」。</summary>
        private bool _coverRoundEnabled;

        private void LoadCoverForPool(PoolInfo pool)
        {
            if (pool == null) return;

            // 3.53：批注层必须和封面本体「同一时刻」出现：
            //   - 图片 / GIF：是同步解码的，加载完立刻叠批注；
            //   - 视频：帧是异步来的，一律等这一层真正出画面（MediaOpened / SwapVideoLayers）
            //     再叠批注，否则返回主界面时会看到「编辑的内容先出来、视频黑屏/旧画面」的错位。
            HideCoverOverlay();
            bool waitVideoFrame = false;
            try
            {
                waitVideoFrame = LoadCoverForPoolCore(pool);
            }
            finally
            {
                if (!waitVideoFrame) UpdateCoverOverlay(pool.Dir);
            }
            // 3.82.1-Snapshot-4：图片 / GIF / 默认封面是同步贴上的，这里就是封面首帧；
            // 视频要等异步帧（OnCoverVideoOpened）再算。
            if (!waitVideoFrame) MarkStartupCoverReady();
        }

        /// <summary>先把批注层藏起来（不清缓存，稍后 UpdateCoverOverlay 直接显示即可）。</summary>
        private void HideCoverOverlay()
        {
            try
            {
                if (CoverOverlayImage == null) return;
                CoverOverlayImage.Visibility = Visibility.Collapsed;
            }
            catch { }
        }

        /// <summary>加载封面本体。返回 true 表示「视频帧还没出来，批注层要等画面就绪再叠」。</summary>
        private bool LoadCoverForPoolCore(PoolInfo pool)
        {
            // 3.33：主界面显示「封面原图 + 透明批注层」。
            // 之前用 pool.CoverPath（优先 cover_preview.png 合成图）再叠加批注层，
            // 图片封面会把批注叠两遍；再次编辑后还会出现旧批注与合成图不同步的错位。
            string coverPath = PoolCover.GetOriginalCoverPathForDisplay(pool.Dir);
            if (string.IsNullOrEmpty(coverPath)) coverPath = pool.CoverPath ?? "";

            // ★ 「圆角封面」是每个卡池自己的设置：先记录开关，再走封面加载的短路判断，
            //   切换卡池时圆角状态才能跟着变。
            _coverRoundEnabled = PoolCover.IsRoundCover(pool.Dir);
            ApplyCoverRounding();

            if (!string.IsNullOrEmpty(coverPath)
                && string.Equals(coverPath, _lastLoadedCoverPath, StringComparison.OrdinalIgnoreCase))
            {
                if (DisplayImage.Visibility == Visibility.Visible && DisplayImage.Source != null)
                    return false;
                if (_activeVideo != null && _activeVideo.Visibility == Visibility.Visible && _activeVideo.Source != null)
                    return false;
                if (_bufferVideo != null && _bufferVideo.Source is Uri bufUri
                    && string.Equals(bufUri.LocalPath, coverPath, StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            _lastLoadedCoverPath = coverPath;

            bool hasCover = !string.IsNullOrEmpty(coverPath) && File.Exists(coverPath);
            string ext = hasCover ? Path.GetExtension(coverPath).ToLowerInvariant() : "";
            bool isVideo = hasCover && VideoExts.Contains(ext);
            bool isGif = hasCover && ext == ".gif";
            bool isImage = hasCover && ImageExts.Contains(ext) && !isGif;

            if (isVideo)
            {
                bool alreadyPlaying = false;
                try
                {
                    var cur = _activeVideo?.Source as Uri;
                    if (cur != null && string.Equals(cur.LocalPath, coverPath, StringComparison.OrdinalIgnoreCase) && _activeVideo.Visibility == Visibility.Visible)
                        alreadyPlaying = true;
                }
                catch { }

                if (alreadyPlaying) return false;
                HideDefaultCoverName();

                if (!_firstVideoLoaded)
                {
                    ShowVideoLoading(true);
                    StopGifPlayback();
                    // 3.82.1-Snapshot-13：视频出画面之前不要显示视频层 —— MediaElement / GPU 层在打开时是黑底，
                    // 冷启动会看到「转圈 + 黑色矩形」。先留一张占位封面，等首帧到了再切到视频。
                    if (DisplayImage.Source == null)
                    {
                        var placeholder = LoadEmbeddedImage("Assets/default_cover.jpg");
                        if (placeholder != null)
                        {
                            DisplayImage.Source = placeholder;
                            DisplayImage.Visibility = Visibility.Visible;
                            _coverContentSize = new Size(placeholder.PixelWidth, placeholder.PixelHeight);
                            ApplyCoverRounding();
                        }
                    }
                    try
                    {
                        _activeVideo.Visibility = Visibility.Collapsed;
                        _activeVideo.Opacity = 1;
                        _activeVideo.Source = new Uri(coverPath);
                    }
                    catch { ShowVideoLoading(false); ShowDefaultCover(pool.Name); return false; }
                }
                else
                {
                    CancelPendingVideoPreload();
                    try
                    {
                        _bufferVideo.Stop();
                        _bufferVideo.Source = null;
                        _bufferVideo.Opacity = 0;
                        _bufferVideo.Visibility = Visibility.Visible;
                        _bufferVideo.Source = new Uri(coverPath);
                    }
                    catch { ShowDefaultCover(pool.Name); return false; }
                }

                // 视频帧是异步来的：批注层交给 MediaOpened / SwapVideoLayers 叠
                return true;
            }

            CancelPendingVideoPreload();
            ShowVideoLoading(false);
            StopGifPlayback();

            // 封面不是视频（图片 / GIF / 默认封面）→ 不会再叠加封面视频的声音
            PublishCoverAudioState(false);

            try { _activeVideo.Stop(); } catch { }
            try { _activeVideo.Source = null; } catch { }
            try { _activeVideo.Visibility = Visibility.Collapsed; } catch { }
            try { _activeVideo.Opacity = 0; } catch { }
            try { _bufferVideo.Stop(); } catch { }
            try { _bufferVideo.Source = null; } catch { }
            try { _bufferVideo.Visibility = Visibility.Collapsed; } catch { }
            try { _bufferVideo.Opacity = 0; } catch { }
            _videoOpenedPath = "";

            if (isGif)
            {
                try
                {
                    HideDefaultCoverName();
                    DisplayImage.Visibility = Visibility.Visible;
                    StartGifPlayback(coverPath);
                    if (DisplayImage.Source == null) ShowDefaultCover(pool.Name);
                }
                catch { ShowDefaultCover(pool.Name); }
                return false;
            }

            if (isImage)
            {
                try
                {
                    HideDefaultCoverName();
                    // ★ 按显示尺寸解码：封面图动辄 4K，整张解进内存再缩到几百 DIP 显示是纯浪费
                    var bitmap = ImageHelper.LoadBitmapSized(coverPath, CoverDecodePixelWidth);
                    if (bitmap != null)
                    {
                        DisplayImage.Source = bitmap;
                        DisplayImage.Visibility = Visibility.Visible;
                        _coverContentSize = new Size(bitmap.PixelWidth, bitmap.PixelHeight);
                        ApplyCoverRounding();
                        RuntimeLog.Info($"封面加载：卡池={pool.UniqueName}，尺寸={bitmap.PixelWidth}x{bitmap.PixelHeight}，按显示宽度 {CoverDecodePixelWidth} 解码");
                    }
                    else
                    {
                        ShowDefaultCover(pool.Name);
                    }
                }
                catch { ShowDefaultCover(pool.Name); }
                return false;
            }
            ShowDefaultCover(pool.Name);
            return false;
        }

        /// <summary>
        /// 主界面大封面的圆角：按「图片 / 视频真正占的那块矩形」裁剪承载控件，
        /// Uniform 显示的上下（或左右）留白不参与圆角，否则圆角落在留白角落上，看着像没生效。
        /// </summary>
        /// <summary>把卡池的透明批注层叠到封面上（GIF / 视频也能带批注）。</summary>
        private void UpdateCoverOverlay(string poolDir)
        {
            try
            {
                if (CoverOverlayImage == null) return;

                string path = PoolCover.GetOverlayPathForDisplay(poolDir);
                if (string.IsNullOrEmpty(path))
                {
                    _lastOverlayPath = "";
                    _lastOverlayTicks = -1;
                    CoverOverlayImage.Source = null;
                    CoverOverlayImage.Visibility = Visibility.Collapsed;
                    return;
                }

                long ticks = 0;
                try { ticks = File.GetLastWriteTimeUtc(path).Ticks; } catch { }

                if (string.Equals(path, _lastOverlayPath, StringComparison.OrdinalIgnoreCase) && ticks == _lastOverlayTicks)
                {
                    CoverOverlayImage.Visibility = Visibility.Visible;
                    return;
                }

                var bmp = ImageHelper.LoadBitmapSized(path, CoverDecodePixelWidth);
                _lastOverlayPath = path;
                _lastOverlayTicks = ticks;
                CoverOverlayImage.Source = bmp;
                CoverOverlayImage.Visibility = bmp != null ? Visibility.Visible : Visibility.Collapsed;
                ApplyCoverRounding();
            }
            catch { }
        }

        private void ApplyCoverRounding()
        {
            try
            {
                if (CoverVisualHost == null) return;

                // 3.76：按「当前真正显示的媒体」取尺寸。图片优先于视频——从视频卡池切到
                // 图片卡池时旧视频层可能还没隐藏，若先取视频尺寸就会把图片按 16:9 裁掉上下。
                Size size;
                if (DisplayImage != null && DisplayImage.Visibility == Visibility.Visible
                    && DisplayImage.Source is BitmapSource bmp && bmp.PixelWidth > 0)
                {
                    size = new Size(bmp.PixelWidth, bmp.PixelHeight);
                }
                else if (_activeVideo != null && _activeVideo.Visibility == Visibility.Visible
                         && _activeVideo.NaturalVideoWidth > 0)
                {
                    size = new Size(_activeVideo.NaturalVideoWidth, _activeVideo.NaturalVideoHeight);
                }
                else if (CoverOverlayImage != null && CoverOverlayImage.Visibility == Visibility.Visible
                         && CoverOverlayImage.Source is BitmapSource ob && ob.PixelWidth > 0)
                {
                    size = new Size(ob.PixelWidth, ob.PixelHeight);
                }
                else
                {
                    size = _coverContentSize;
                }

                if (size.Width <= 0 || size.Height <= 0)
                    size = new Size(CoverVisualHost.ActualWidth, CoverVisualHost.ActualHeight);

                // 容器与子元素都按同一块「封面显示矩形」裁：任何一层尺寸/时序出问题时另一层仍能兜底
                RoundCorner.SetEnabledForContent(CoverVisualHost, _coverRoundEnabled, size);
                if (DisplayImage != null) RoundCorner.SetEnabledForContent(DisplayImage, _coverRoundEnabled, size);
                if (_activeVideo != null) RoundCorner.SetEnabledForContent(_activeVideo.ContentElement, _coverRoundEnabled, size);
                if (_bufferVideo != null) RoundCorner.SetEnabledForContent(_bufferVideo.ContentElement, _coverRoundEnabled, size);
                if (CoverOverlayImage != null) RoundCorner.SetEnabledForContent(CoverOverlayImage, _coverRoundEnabled, size);

                try
                {
                    var geo = CoverVisualHost.Clip as RectangleGeometry;
                    string imgInfo = DisplayImage?.Source is BitmapSource ib
                        ? $"{ib.PixelWidth}x{ib.PixelHeight}" : "-";
                    string vidInfo = $"{_activeVideo?.NaturalVideoWidth}x{_activeVideo?.NaturalVideoHeight}";
                    RuntimeLog.Info($"[Round] on={_coverRoundEnabled} size={size.Width:0}x{size.Height:0} " +
                                    $"host={CoverVisualHost.ActualWidth:0}x{CoverVisualHost.ActualHeight:0} " +
                                    $"rect={(geo == null ? "null" : $"{geo.Rect.Width:0}x{geo.Rect.Height:0}@{geo.Rect.X:0},{geo.Rect.Y:0}")} " +
                                    $"img={DisplayImage?.Visibility}/{imgInfo} " +
                                    $"vid={_activeVideo?.Visibility}/{vidInfo}");
                }
                catch { }
            }
            catch { }
        }

        private void ShowDefaultCover(string poolName)
        {
            var defaultBitmap = LoadEmbeddedImage("Assets/default_cover.jpg");
            if (defaultBitmap != null)
            {
                DisplayImage.Source = defaultBitmap;
                DisplayImage.Visibility = Visibility.Visible;
                _coverContentSize = new Size(defaultBitmap.PixelWidth, defaultBitmap.PixelHeight);
                ApplyCoverRounding();
            }
            else { DisplayImage.Source = null; DisplayImage.Visibility = Visibility.Collapsed; }

            // 3.48：编辑过默认封面后，卡池名已经画进批注位图，这里不再叠加文字，避免出现两遍
            bool nameHandledByOverlay = false;
            try
            {
                if (_currentPoolIndex >= 0 && _currentPoolIndex < _allPools.Count)
                {
                    string dir = _allPools[_currentPoolIndex].Dir ?? "";
                    string overlay = PoolCover.GetOverlayPathForDisplay(dir);
                    nameHandledByOverlay = PoolCover.HasDefaultCoverEdit(dir)
                        && !string.IsNullOrEmpty(overlay) && File.Exists(overlay);
                }
            }
            catch { }

            if (TxtDefaultCoverName != null)
            {
                if (!string.IsNullOrEmpty(poolName) && !nameHandledByOverlay)
                { TxtDefaultCoverName.Text = poolName; TxtDefaultCoverName.Visibility = Visibility.Visible; }
                else { TxtDefaultCoverName.Text = ""; TxtDefaultCoverName.Visibility = Visibility.Collapsed; }
            }
            UpdateDefaultCoverNameStyle();

            try { _activeVideo.Stop(); } catch { }
            try { _activeVideo.Source = null; } catch { }
            try { _activeVideo.Visibility = Visibility.Collapsed; } catch { }
            try { _activeVideo.Opacity = 0; } catch { }
            try { _bufferVideo.Stop(); } catch { }
            try { _bufferVideo.Source = null; } catch { }
            try { _bufferVideo.Visibility = Visibility.Collapsed; } catch { }
            try { _bufferVideo.Opacity = 0; } catch { }

            // 默认封面（静态图）没有声音
            PublishCoverAudioState(false);
        }

        /// <summary>按主界面默认封面的实际显示宽度，套用统一的名称字号与阴影。</summary>
        private void UpdateDefaultCoverNameStyle()
        {
            try
            {
                if (TxtDefaultCoverName == null || CoverVisualHost == null
                    || TxtDefaultCoverName.Visibility != Visibility.Visible) return;
                if (!(DisplayImage?.Source is BitmapSource bitmap)) return;
                DefaultCoverNameStyle.Apply(TxtDefaultCoverName,
                    CoverVisualHost.ActualWidth, CoverVisualHost.ActualHeight,
                    bitmap.PixelWidth, bitmap.PixelHeight);
            }
            catch { }
        }

        /// <summary>
        /// 把「当前封面视频是否带声音」告诉主窗口：带声音时按设置临时静音背景音乐，
        /// 避免视频原声和背景音乐叠在一起。只在状态变化时发一次，切卡池不会反复触发。
        /// </summary>
        private void PublishCoverAudioState(bool hasAudio)
        {
            if (_coverAudioState == hasAudio) return;
            _coverAudioState = hasAudio;
            try { MessageBus.Publish(new AppMessages.PoolCoverAudioChanged(hasAudio)); } catch { }
        }

        /// <summary>3.76.10：封面音频对应的卡池——以主页自己的当前卡池为准。</summary>
        private string CurrentCoverAudioPool()
        {
            try
            {
                if (_currentPoolIndex >= 0 && _currentPoolIndex < _allPools.Count)
                    return _allPools[_currentPoolIndex].Dir;
            }
            catch { }
            try
            {
                if (!string.IsNullOrEmpty(App.LastSelectedPoolDir)) return App.LastSelectedPoolDir;
            }
            catch { }
            return "";
        }

        private void CancelPendingVideoPreload()
        {
            if (_videoPreloader != null) { try { _videoPreloader.Close(); } catch { } }
        }

        private void ShowVideoLoading(bool show)
        {
            try
            {
                if (show)
                {
                    VideoLoadingPanel.Visibility = Visibility.Visible;
                    if (_videoLoadingStoryboard == null) _videoLoadingStoryboard = (Storyboard)FindResource("VideoLoadingStoryboard");
                    try { _videoLoadingStoryboard.Stop(VideoLoadingPanel); } catch { }
                    try { _videoLoadingStoryboard.Begin(VideoLoadingPanel, true); } catch { }

                    if (_videoLoadTimeoutTimer == null)
                    {
                        _videoLoadTimeoutTimer = new DispatcherTimer { Interval = VideoLoadTimeout };
                        _videoLoadTimeoutTimer.Tick += (s, e) =>
                        {
                            _videoLoadTimeoutTimer.Stop();
                            ShowVideoLoading(false);
                            // 3.53 兜底：视频一直没出画面时，别让批注层一直藏着
                            try
                            {
                                if (_currentPoolIndex >= 0 && _currentPoolIndex < _allPools.Count)
                                    UpdateCoverOverlay(_allPools[_currentPoolIndex].Dir);
                            }
                            catch { }
                        };
                    }
                    _videoLoadTimeoutTimer.Stop();
                    _videoLoadTimeoutTimer.Start();
                }
                else
                {
                    if (_videoLoadTimeoutTimer != null) { try { _videoLoadTimeoutTimer.Stop(); } catch { } }
                    try
                    {
                        if (_videoLoadingStoryboard == null) _videoLoadingStoryboard = (Storyboard)FindResource("VideoLoadingStoryboard");
                        _videoLoadingStoryboard.Stop(VideoLoadingPanel);
                        _videoLoadingStoryboard.Remove(VideoLoadingPanel);
                    }
                    catch { }
                    VideoLoadingPanel.Visibility = Visibility.Collapsed;
                }
            }
            catch { }
        }

        private void DisplayVideo_MediaOpened(object sender, RoutedEventArgs e)
        {
            // 3.82.1-Snapshot-3：兜底模式（MediaElement）的事件入口；GPU 模式由 CoverVideoLayer 自己转发
            if (ReferenceEquals(sender, DisplayVideoA)) OnCoverVideoOpened(_layerA);
            else if (ReferenceEquals(sender, DisplayVideoB)) OnCoverVideoOpened(_layerB);
        }

        /// <summary>3.82.1-Snapshot-3：封面视频出画面（GPU / 兜底共用）。</summary>
        private void OnCoverVideoOpened(CoverVideoLayer layer)
        {
            if (layer == null) return;
            if (ReferenceEquals(layer, _bufferVideo)) { SwapVideoLayers(layer); return; }

            ShowVideoLoading(false);
            _firstVideoLoaded = true;
            _videoOpenedPath = layer.Source?.LocalPath ?? "";
            if (App.EnableStartupProbe)
                RuntimeLog.Info($"[Startup] MediaOpened:cover={RuntimeLog.Elapsed.TotalMilliseconds:0}ms");
            // 3.82.1-Snapshot-13：视频首帧到了才显示视频层（打开期间先显示占位封面，避免黑底）
            try
            {
                layer.Visibility = Visibility.Visible;
                layer.Opacity = 1;
            }
            catch { }
            // 3.82.1-Snapshot-4：视频封面首帧已出画面 → 主界面就绪的封面项完成
            MarkStartupCoverReady();
            try
            {
                if (layer.NaturalVideoWidth > 0 && layer.NaturalVideoHeight > 0)
                {
                    _coverContentSize = new Size(layer.NaturalVideoWidth, layer.NaturalVideoHeight);
                    ApplyCoverRounding();
                }
                DisplayImage.Visibility = Visibility.Collapsed;
                DisplayImage.Source = null;
                HideDefaultCoverName();
            }
            catch { }
            // 3.76.10：视频封面音频开关关闭 / 失去焦点时静音视频本身；开启时确保它能出声（必须在 Play 之前设）
            ApplyCoverVideoMute();
            if (UseCoverAudioRelay)
            {
                // 实验性：声音由常驻播放器出，画面 seek 到同一步
                try
                {
                    var audioPos = CoverAudioRelay.PlayForPool(CurrentCoverAudioPool());
                    if (audioPos > TimeSpan.Zero) layer.Position = audioPos;
                }
                catch { }
            }
            try { if (layer.Visibility == Visibility.Visible) layer.Play(); } catch { }

            // 3.59：直接读音轨信息，判断这个封面视频有没有声音
            PublishCoverAudioState(App.CoverVideoAudio && layer.HasAudio);

            // 3.36：封面真的出画面了，把背景播放器对齐到同一时间点（B2 同源，无需校准）
            SyncRealtimeBlurToCover();

            // 3.82.1：视频背景错峰 —— 封面首帧出来后再启动挂起的背景
            TryStartPendingRealtimeBlur();

            // 3.52：视频第一帧到了，再把批注层叠上去（避免批注比画面先出现）
            try { UpdateCoverOverlay(_allPools[_currentPoolIndex].Dir); } catch { }
        }

        /// <summary>3.82.1-Snapshot-3：GPU 模式的封面视频循环（兜底模式走 DisplayVideo_MediaEnded）。</summary>
        private void OnCoverVideoEnded(CoverVideoLayer layer)
        {
            try
            {
                if (layer == null || !ReferenceEquals(layer, _activeVideo)) return;
                layer.Position = TimeSpan.Zero;
                layer.Play();
                _lastBlurSyncUtc = DateTime.UtcNow;
            }
            catch { }
        }

        /// <summary>3.82.1-Snapshot-3：GPU 模式打开失败时回退默认封面，避免黑屏。</summary>
        private void OnCoverVideoFailed(CoverVideoLayer layer)
        {
            try
            {
                if (!ReferenceEquals(layer, _activeVideo)) return;
                RuntimeLog.Warn("封面视频打开失败：" + (layer.Source?.LocalPath ?? ""));
                ShowVideoLoading(false);
                if (_currentPoolIndex >= 0 && _currentPoolIndex < _allPools.Count)
                    ShowDefaultCover(_allPools[_currentPoolIndex].Name);
                // 视频打开失败：默认封面即最终画面，遮罩可以放行（3.82.1-Snapshot-13）
                MarkStartupCoverReady();
            }
            catch { }
        }

        private void SwapVideoLayers(CoverVideoLayer newLayer)
        {
            try
            {
                if (newLayer == null || !ReferenceEquals(newLayer, _bufferVideo)) return;
                var oldLayer = _activeVideo;

                if (UseCoverAudioRelay)
                {
                    // 实验性：先按常驻播放器的进度把新层 seek 到位，再播放 / 显示
                    try
                    {
                        var audioPos = CoverAudioRelay.PlayForPool(CurrentCoverAudioPool());
                        if (audioPos > TimeSpan.Zero) newLayer.Position = audioPos;
                    }
                    catch { }
                }

                newLayer.Visibility = Visibility.Visible;
                newLayer.Opacity = 1;
                newLayer.Play();

                // 3.82.1-Snapshot-3（B2）：先把背景切到新一层的 Player，再清理旧层（旧层 Close 后就没有画面了）
                _activeVideo = newLayer;
                _bufferVideo = oldLayer;
                if (_bgBlurVideoDrawing != null && _bgBlurGpuComposite && _activeVideo.IsGpu && _activeVideo.Player != null)
                {
                    _bgBlurVideoDrawing.Player = _activeVideo.Player;
                    double vw = Math.Max(1, _activeVideo.NaturalVideoWidth);
                    double vh = Math.Max(1, _activeVideo.NaturalVideoHeight);
                    _bgBlurVideoDrawing.Rect = new Rect(0, 0, vw, vh);
                }

                oldLayer.Opacity = 0;
                try { oldLayer.Stop(); } catch { }
                oldLayer.Source = null;
                oldLayer.Visibility = Visibility.Collapsed;

                DisplayImage.Visibility = Visibility.Collapsed;
                DisplayImage.Source = null;
                HideDefaultCoverName();

                _firstVideoLoaded = true;
                ShowVideoLoading(false);
                _videoOpenedPath = _activeVideo.Source?.LocalPath ?? "";

                // 3.36：换层播放的新视频从第 0 秒开始，背景也拉回同一个时间点（B2 同源，无需校准）
                SyncRealtimeBlurToCover();

                // 3.82.1：视频背景错峰 —— 新一层画面就绪后再启动挂起的背景
                TryStartPendingRealtimeBlur();

                // 3.59：新一层成为当前封面，音频状态跟着它
                PublishCoverAudioState(App.CoverVideoAudio && _activeVideo.HasAudio);
                // 3.76：新一层也按「视频封面音频」/ 失去焦点静音决定是否出声
                ApplyCoverVideoMute();
                // 3.76：视频换层后按新视频的宽高比重新套圆角，否则会沿用上一层的 16:9 / 4:3 裁剪
                if (_activeVideo.NaturalVideoWidth > 0)
                    _coverContentSize = new Size(_activeVideo.NaturalVideoWidth, _activeVideo.NaturalVideoHeight);
                ApplyCoverRounding();

                // 3.52：新一层的画面就绪后再叠批注
                try { UpdateCoverOverlay(_allPools[_currentPoolIndex].Dir); } catch { }
            }
            catch { }
        }

        private void DisplayVideo_MediaEnded(object sender, RoutedEventArgs e)
        {
            // 3.82.1-Snapshot-3：兜底模式（MediaElement）的循环；GPU 模式由 OnCoverVideoEnded 处理
            var layer = ReferenceEquals(sender, DisplayVideoA) ? _layerA
                      : ReferenceEquals(sender, DisplayVideoB) ? _layerB : null;
            if (layer == null || layer.IsGpu) return;

            var src = layer.Source;
            if (src == null) return;
            try
            {
                layer.Stop();
                layer.Source = null;
                layer.Source = src;
                if (layer.Visibility == Visibility.Visible) layer.Play();

                // 3.82.1：封面视频循环回开头，背景同步回开头。
                if (ReferenceEquals(layer, _activeVideo) && _bgBlurPlayer != null)
                {
                    try { _bgBlurPlayer.Position = TimeSpan.Zero; } catch { }
                    try { _bgBlurPlayer.Play(); } catch { }
                    _lastBlurSyncUtc = DateTime.UtcNow;
                }
            }
            catch { }
        }

        private void StartGifPlayback(string path)
        {
            StopGifPlayback();
            try
            {
                _gifDecoder = ImageHelper.LoadGifFromFile(path);
                if (_gifDecoder == null || _gifDecoder.Frames.Count == 0) return;

                // ★ 首帧先显示出来（不管页面当前激活与否），否则「页面未激活时回到主界面」会只剩空白；
                //   逐帧播放仍然只在激活时进行。
                // 3.37：同一个 GIF 从离开时的那一帧继续，返回主界面时不会跳回开头（看起来像闪一下）
                int start = 0;
                if (string.Equals(path, _gifCurrentPath, StringComparison.OrdinalIgnoreCase)
                    && _gifDecoder.Frames.Count > 0)
                {
                    start = Math.Max(0, _gifResumeIndex) % _gifDecoder.Frames.Count;
                }

                _gifCurrentPath = path;
                _gifFrameIndex = start;
                DisplayImage.Source = _gifDecoder.Frames[start];
                DisplayImage.Visibility = Visibility.Visible;
                _coverContentSize = new Size(_gifDecoder.Frames[start].PixelWidth, _gifDecoder.Frames[start].PixelHeight);
                ApplyCoverRounding();

                // 3.36：背景如果已经在放这个 GIF，立刻对齐到同一帧
                if (_bgBlurGif != null) AttachBackgroundToCoverGif();

                if (_gifDecoder.Frames.Count > 1)
                    StartGifTimer();
            }
            catch
            {
                var bitmap = ImageHelper.LoadBitmapFromFile(path);
                DisplayImage.Source = bitmap;
            }
        }

        /// <summary>启动逐帧计时器（GIF 帧数 > 1 且页面处于激活状态时才真正开始）。</summary>
        private void StartGifTimer()
        {
            if (_gifDecoder == null || _gifDecoder.Frames.Count <= 1) return;
            if (_gifTimer != null) return;

            _gifTimer = new DispatcherTimer { Interval = GetFrameDelay(_gifDecoder.Frames[_gifFrameIndex]) };
            _gifTimer.Tick += GifTimer_Tick;
            _gifTimer.Start();
        }

        private void StopGifPlayback()
        {
            // 3.37：记住停在第几帧，同一个 GIF 下次从这一帧继续
            if (_gifDecoder != null) _gifResumeIndex = _gifFrameIndex;

            if (_gifTimer != null) { _gifTimer.Stop(); _gifTimer.Tick -= GifTimer_Tick; _gifTimer = null; }
            _gifDecoder = null; _gifFrameIndex = 0;
        }

        private void GifTimer_Tick(object sender, EventArgs e)
        {
            if (_gifDecoder == null || _gifDecoder.Frames.Count == 0) return;
            _gifFrameIndex = (_gifFrameIndex + 1) % _gifDecoder.Frames.Count;
            DisplayImage.Source = _gifDecoder.Frames[_gifFrameIndex];
            if (_gifTimer != null) _gifTimer.Interval = GetFrameDelay(_gifDecoder.Frames[_gifFrameIndex]);

            // 3.36：背景跟着封面的帧走（同一个解码器、同一个帧号）
            if (_bgBlurGif != null || _bgBlurSharesCoverGif)
                AttachBackgroundToCoverGif();
        }

        private TimeSpan GetFrameDelay(BitmapFrame frame)
        {
            try
            {
                if (frame.Metadata is BitmapMetadata meta)
                {
                    var delayObj = meta.GetQuery("/grctlext/Delay");
                    if (delayObj != null)
                    {
                        int delay = Convert.ToInt32(delayObj);
                        int ms = delay * 10; if (ms < 20) ms = 100;
                        return TimeSpan.FromMilliseconds(ms);
                    }
                }
            }
            catch { }
            return TimeSpan.FromMilliseconds(100);
        }

        /// <summary>3.82.1-Snapshot-6：历史统计的失效签名（历史最后写入 + 抽取设置）。</summary>
        private static string BuildDrawStatsSignature(string poolDir, string gachaFile)
        {
            long hist = 0, cfg = 0;
            try { hist = HistoryFiles.GetLastWriteTicks(poolDir); } catch { }
            try
            {
                if (!string.IsNullOrEmpty(gachaFile) && File.Exists(gachaFile))
                    cfg = File.GetLastWriteTimeUtc(gachaFile).Ticks;
            }
            catch { }
            return hist + "|" + cfg;
        }

        /// <summary>3.82.1-Snapshot-6：后台统计历史（累计抽取 / 三星 / UP），完成后回 UI 刷新一次。</summary>
        private void StartHistoryStatsScan(string poolDir, string sig, GachaSettings gs, HashSet<string> upSet)
        {
            if (string.IsNullOrEmpty(poolDir) || !_drawStatsScanning.Add(poolDir)) return;

            string cat3 = gs?.BA3StarCategory ?? "";
            var upList = (upSet != null && upSet.Count > 0) ? new List<string>(upSet) : new List<string>();
            try
            {
                Task.Run(() =>
                {
                    int total = 0, three = 0, up = 0;
                    try
                    {
                        foreach (var line in HistoryFiles.EnumerateLines(poolDir))
                        {
                            if (string.IsNullOrWhiteSpace(line)) continue;
                            var parts = line.Split('|');
                            if (parts.Length < 3) continue;
                            var fields = parts[2].Split('\t');
                            if (fields.Length < 2) continue;

                            total++;
                            string name = (fields[0] ?? "").Trim();
                            string cat = (fields[1] ?? "").Trim();
                            if (CategoryEquals(cat, cat3))
                            {
                                three++;
                                if (upList.Count > 0 && upList.Contains(name)) up++;
                            }
                        }
                    }
                    catch { }
                    return (total, three, up);
                }).ContinueWith(t =>
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        _drawStatsScanning.Remove(poolDir);
                        if (!t.IsCompletedSuccessfully) return;
                        var r = t.Result;
                        _drawStatsCache[poolDir] = new DrawStatsCache { Sig = sig, Total = r.Item1, Three = r.Item2, Up = r.Item3 };
                        if (_currentPoolIndex >= 0 && _currentPoolIndex < _allPools.Count
                            && string.Equals(_allPools[_currentPoolIndex].Dir, poolDir, StringComparison.OrdinalIgnoreCase))
                        {
                            try { UpdateDrawCountDisplay(); } catch { }
                        }
                    }));
                });
            }
            catch { _drawStatsScanning.Remove(poolDir); }
        }

        private void UpdateDrawCountDisplay()
        {
            if (PanelStatsNormal == null) return;

            bool isAdvanced = false;
            if (_currentPoolIndex >= 0 && _currentPoolIndex < _allPools.Count)
                isAdvanced = Engine.HasActiveGachaStrategy(_allPools[_currentPoolIndex].Dir);

            _statsAdvancedActive = isAdvanced;
            _statsBANew = false;
            _statsBANewLines = null;
            if (TxtPityTwoStarInfo != null) TxtPityTwoStarInfo.Visibility = Visibility.Collapsed;
            if (isAdvanced)
            {
                PanelStatsNormal.Visibility = Visibility.Collapsed;
                PanelStatsAdvanced.Visibility = Visibility.Visible;

                var pool = _allPools[_currentPoolIndex];
                string gachaFile = Path.Combine(pool.Dir, "gacha_settings.ini");
                var gs = GachaSettings.LoadSettingsFromFile(gachaFile);
                var state = Engine.LoadGachaState(pool.Dir);

                // ★ 3.76：「蔚蓝档案（新）」用三行状态文字（招募积分 / 累计抽取次数 / 保底），
                //   旧池仍是四行；两种都顶部对齐，切换卡池时第一行位置不变。
                if (TxtDrawCountAdvanced != null) TxtDrawCountAdvanced.Visibility = Visibility.Visible;

                if (gs != null && (gs.PresetName == "蔚蓝档案（旧）" || gs.PresetName == "蔚蓝档案（新）"))
                {
                    // 3.76：蔚蓝档案（新/旧）外部只留「招募积分/点数」一行，其余数据收进面板
                    if (BtnAdvancedStats != null) BtnAdvancedStats.Visibility = Visibility.Visible;
                    bool isBAOld = gs.PresetName == "蔚蓝档案（旧）";
                    int totalDraws = 0, upThreeStarCount = 0, threeStarCount = 0;
                    var upSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if (gs.BAPoolType == "限时招募") { if (!string.IsNullOrEmpty(gs.BAUp3Star)) upSet.Add(gs.BAUp3Star.Trim()); }
                    else if (gs.BAPoolType == "庆典招募")
                    {
                        foreach (var n in DrawEngine.ParseUpObjectsString(gs.BAMainUp3Stars)) upSet.Add(n);
                        // ★ 3.76：庆典只有主 UP 算「抽到 UP」；次 UP 与报告里的「歪」判定保持一致。
                        if (isBAOld)
                            foreach (var n in DrawEngine.ParseUpObjectsString(gs.BASubUp3Stars)) upSet.Add(n);
                        if (upSet.Count == 0 && !string.IsNullOrEmpty(gs.BAUp3Star)) upSet.Add(gs.BAUp3Star.Trim());
                    }

                    // 3.82.1-Snapshot-6：历史统计改为「缓存 + 后台扫描」。
                    // 历史分片可达上百 MB（实测某池 200 个分片、约 100MB），同步全量扫描要 700ms，
                    // 切到该池时会明显卡住 —— 先在后台算，算完再刷新文字。
                    if (HistoryFiles.AnyExists(pool.Dir))
                    {
                        string statsSig = BuildDrawStatsSignature(pool.Dir, gachaFile);
                        if (_drawStatsCache.TryGetValue(pool.Dir, out var cached) && cached != null && cached.Sig == statsSig)
                        {
                            totalDraws = cached.Total;
                            threeStarCount = cached.Three;
                            upThreeStarCount = cached.Up;
                        }
                        else
                        {
                            StartHistoryStatsScan(pool.Dir, statsSig, gs, upSet);
                        }
                    }

                    if (!isBAOld)
                    {
                        // ★ 3.76：蔚蓝档案（新）—— 详细布局四行状态文字：
                        //   招募积分 / 累计抽取次数 / 小保底剩余 / 大保底剩余。
                        int smallPity = gs.BASmallPity > 0 ? gs.BASmallPity : 100;
                        int bigPity = gs.BABigPity > 0 ? gs.BABigPity : 200;
                        int points = state.BAPoints < 0 ? 0 : state.BAPoints;

                        int smallRemain = Math.Max(0, smallPity - points);
                        int bigRemain = Math.Max(0, bigPity - points);
                        int twoPityLimit = gs.BA2StarPity > 0 ? gs.BA2StarPity : 10;
                        int twoRemain = Math.Max(0, twoPityLimit - state.Pity4);

                        TxtDrawCountAdvanced.Text = LocalizationService.Format("Main.Gacha.RecruitPointsFormat", points);
                        TxtDrawCountAdvanced.Foreground = ThemeManager.GetBrush("Fg_000000");
                        TxtDrawCountAdvanced.Visibility = Visibility.Visible;

                        TxtPity5Info.Visibility = Visibility.Collapsed;
                        TxtPity5Info.Text = LocalizationService.Format("Main.Gacha.TotalDrawsFormat", totalDraws);
                        TxtPity5Info.Foreground = ThemeManager.GetBrush("Fg_000000");

                        TxtPity4Info.Visibility = Visibility.Collapsed;
                        if (state.BASmallUsed)
                            TxtPity4Info.Text = LocalizationService.Get("Main.Gacha.SmallPityTriggered");
                        else
                            TxtPity4Info.Text = LocalizationService.Format("Main.Gacha.SmallPityRemainFormat", smallRemain);
                        TxtPity4Info.Foreground = ThemeManager.GetThemedBrushFromHex("#0078D7");

                        if (TxtPityExtraInfo != null)
                        {
                            TxtPityExtraInfo.Visibility = Visibility.Collapsed;
                            TxtPityExtraInfo.Text = LocalizationService.Format("Main.Gacha.BigPityRemainFormat", bigRemain);
                            TxtPityExtraInfo.Foreground = ThemeManager.GetThemedBrushFromHex("#C026D3");
                        }

                        if (TxtPityTwoStarInfo != null)
                        {
                            TxtPityTwoStarInfo.Visibility = Visibility.Collapsed;
                            TxtPityTwoStarInfo.Text = LocalizationService.Format("Main.Gacha.TwoStarRemainFormat", twoRemain);
                            TxtPityTwoStarInfo.Foreground = ThemeManager.GetBrush("Fg_000000");
                        }

                        _statsBANew = true;
                        _statsBANewLines = new[]
                        {
                            LocalizationService.Format("Main.Gacha.RecruitPointsFormat", points),
                            LocalizationService.Format("Main.Gacha.TotalDrawsFormat", totalDraws),
                            LocalizationService.Format("Main.Gacha.Up3StarCountFormat", upThreeStarCount),
                            LocalizationService.Format("Main.Gacha.ThreeStarCountFormat", threeStarCount),
                            LocalizationService.Format("Main.Gacha.TwoStarRemainFormat", twoRemain)
                        };
                    }
                    else
                    {
                        int baPityLimit = gs.BA2StarPity > 0 ? gs.BA2StarPity : 10;
                        int baRemain = baPityLimit - state.Pity4;
                        if (baRemain < 0) baRemain = 0;

                        TxtDrawCountAdvanced.Text = LocalizationService.Format("Main.Gacha.RecruitCoinsFormat", totalDraws);
                        TxtDrawCountAdvanced.Foreground = ThemeManager.GetBrush("Fg_000000");
                        TxtDrawCountAdvanced.Visibility = Visibility.Visible;

                        if (gs.BAPoolType == "常驻招募")
                        {
                            TxtPity5Info.Visibility = Visibility.Collapsed;
                            TxtPity4Info.Visibility = Visibility.Collapsed;
                            TxtPity4Info.Text = LocalizationService.Format("Main.Gacha.ThreeStarCountFormat", threeStarCount);
                            TxtPity4Info.Foreground = ThemeManager.GetThemedBrushFromHex("#0078D7");
                        }
                        else
                        {
                            TxtPity5Info.Visibility = Visibility.Collapsed;
                            TxtPity5Info.Text = LocalizationService.Format("Main.Gacha.Up3StarCountFormat", upThreeStarCount);
                            TxtPity5Info.Foreground = ThemeManager.GetThemedBrushFromHex("#C026D3");

                            TxtPity4Info.Visibility = Visibility.Collapsed;
                            TxtPity4Info.Text = LocalizationService.Format("Main.Gacha.ThreeStarCountFormat", threeStarCount);
                            TxtPity4Info.Foreground = ThemeManager.GetThemedBrushFromHex("#0078D7");
                        }

                        if (TxtPityExtraInfo != null)
                        {
                            TxtPityExtraInfo.Visibility = Visibility.Collapsed;
                            TxtPityExtraInfo.Text = LocalizationService.Format("Main.Gacha.TwoStarRemainFormat", baRemain);
                            TxtPityExtraInfo.Foreground = ThemeManager.GetThemedBrushFromHex("#666666");
                        }
                    }
                }
                else
                {
                    if (BtnAdvancedStats != null) BtnAdvancedStats.Visibility = Visibility.Collapsed;
                    int count = 0;
                    try { if (HistoryFiles.AnyExists(pool.Dir)) count = (int)Math.Min(int.MaxValue, HistoryFiles.CountTotalLines(pool.Dir)); } catch { count = 0; }

                    TxtDrawCountAdvanced.Text = LocalizationService.Format("Main.Gacha.TotalDrawsFormat", count);
                    TxtDrawCountAdvanced.Foreground = ThemeManager.GetBrush("Fg_000000");
                    TxtDrawCountAdvanced.Visibility = Visibility.Visible;

                    int fivePityLimit = (gs != null && gs.FiveStarPity > 0) ? gs.FiveStarPity : 90;
                    int fourPityLimit = (gs != null && gs.FourStarPity > 0) ? gs.FourStarPity : 10;

                    int remaining5 = fivePityLimit - state.Pity5;
                    if (remaining5 < 0) remaining5 = 0;

                    // 3.76：星穹铁道的跃迁文案按池类型区分角色 / 光锥；
                    // 5 星行金色、4 星行紫色，UP 保底时 5 星行变红。
                    string warp = gs?.WarpType ?? "";
                    bool lightConeWarp = warp.Contains("光锥");
                    bool standardWarp = warp.Contains("群星");
                    string fiveLabel = standardWarp ? LocalizationService.Get("Main.Gacha.FiveStarRoleOrCone")
                        : (lightConeWarp ? LocalizationService.Get("Main.Gacha.FiveStarCone") : LocalizationService.Get("Main.Gacha.FiveStarRole"));
                    string fourLabel = standardWarp ? LocalizationService.Get("Main.Gacha.FourStarRoleOrCone")
                        : (lightConeWarp ? LocalizationService.Get("Main.Gacha.FourStarConeOrRole") : LocalizationService.Get("Main.Gacha.FourStarRoleOrCone"));

                    TxtPity5Info.Visibility = Visibility.Visible;
                    if (state.Guaranteed5UP)
                    {
                        TxtPity5Info.Text = LocalizationService.Format("Main.Gacha.PityRemainCurrentFormat", remaining5, fiveLabel);
                        TxtPity5Info.Foreground = ThemeManager.GetThemedBrushFromHex("#D32F2F");
                    }
                    else
                    {
                        TxtPity5Info.Text = LocalizationService.Format("Main.Gacha.PityRemainFormat", remaining5, fiveLabel);
                        TxtPity5Info.Foreground = ThemeManager.GetThemedBrushFromHex("#D4A017");
                    }

                    int remaining4 = fourPityLimit - state.Pity4;
                    if (remaining4 < 0) remaining4 = 0;

                    TxtPity4Info.Visibility = Visibility.Visible;
                    TxtPity4Info.Text = state.Guaranteed4UP
                        ? LocalizationService.Format("Main.Gacha.PityRemainCurrentFormat", remaining4, fourLabel)
                        : LocalizationService.Format("Main.Gacha.PityRemainFormat", remaining4, fourLabel);
                    TxtPity4Info.Foreground = ThemeManager.GetThemedBrushFromHex("#7B1FA2");

                    if (TxtPityExtraInfo != null) TxtPityExtraInfo.Visibility = Visibility.Collapsed;
                }
            }
            else
            {
                PanelStatsNormal.Visibility = Visibility.Visible;
                PanelStatsAdvanced.Visibility = Visibility.Collapsed;
                TxtDrawCountNormal.Foreground = ThemeManager.GetBrush("Fg_000000");

                if (ChkNoRepeat.IsChecked == true)
                {
                    TxtDrawCountNormal.Text = LocalizationService.Format("Main.Stats.DrawCountFormat", Engine.DrawnCount);
                    // 3.82.1：把同一份数字留给「抽取详情」面板，避免「累计抽取次数」与「已抽取对象数」用两个来源
                    TxtDrawCountNormal.Tag = Engine.DrawnCount;
                }
                else
                {
                    int count = 0;
                    if (_currentPoolIndex >= 0 && _currentPoolIndex < _allPools.Count)
                    {
                        // 3.77.0-snapshot-17：历史可能拆成多个分片
                        try { if (HistoryFiles.AnyExists(_allPools[_currentPoolIndex].Dir)) count = (int)Math.Min(int.MaxValue, HistoryFiles.CountTotalLines(_allPools[_currentPoolIndex].Dir)); } catch { count = 0; }
                    }
                    TxtDrawCountNormal.Text = LocalizationService.Format("Main.Stats.TotalCountFormat", count);
                    TxtDrawCountNormal.Tag = count;
                }
            }

            // 3.64：悬浮面板的数据 + 底部底衬跟着当前状态走（避免抽取后残留一条边）
            SyncDrawStatsPopup();
            UpdateStatusTextContrast();
            UpdatePopupActions();
            // 3.68.1：普通池 / 高级池切换后，「不重复抽取」与右列的显隐要立刻跟着变
            // 3.76：切池后状态区高度会变（普通池 40 / 蔚蓝 44 / 星穹多行），
            // 这里重新摆一次布局，避免底部卡片与按钮中心线错位。
            ApplyLayoutMode();
        }

        /// <summary>保底剩余抽数的统一说法：已经到点时写「下一抽必得」。</summary>
        private static string PityRemainText(int remain, string what)
            => remain <= 0
                ? LocalizationService.Format("Main.Gacha.NextDrawGuaranteeFormat", what)
                : LocalizationService.Format("Main.Gacha.NextDrawRemainFormat", remain, what);

        private static bool CategoryEquals(string a, string b) => (a ?? "").Trim() == (b ?? "").Trim();

        /// <summary>3.64：「抽取详情」悬浮面板的数据（和旧布局的状态文字保持同步）。</summary>
        private void SyncDrawStatsPopup()
        {
            try
            {
                if (TxtPopupCount == null) return;

                if (_statsAdvancedActive)
                {
                    if (_statsBANew && _statsBANewLines != null && _statsBANewLines.Length >= 5)
                    {
                        // ★ 3.76：蔚蓝档案（新）在面板里逐行显示五行（含 2 星保底），不挤成一行
                        TxtPopupCount.Text = _statsBANewLines[0];
                        SetPopupLine(TxtPopupPity5, _statsBANewLines[1], "Fg_000000");
                        SetPopupLine(TxtPopupPity4, _statsBANewLines[2], "#C026D3");
                        SetPopupLine(TxtPopupExtra, _statsBANewLines[3], "#0078D7");
                        SetPopupLine(TxtPopupExtra2, _statsBANewLines[4], "#666666");
                    }
                    else
                    {
                        TxtPopupCount.Text = string.IsNullOrWhiteSpace(TxtDrawCountAdvanced?.Text)
                            ? LocalizationService.Format("Main.Popup.TotalCountFormat", 0)
                            : TxtDrawCountAdvanced.Text;
                        CopyPopupLine(TxtPity5Info, TxtPopupPity5);
                        CopyPopupLine(TxtPity4Info, TxtPopupPity4);
                        CopyPopupLine(TxtPityExtraInfo, TxtPopupExtra);
                        if (TxtPopupExtra2 != null) TxtPopupExtra2.Visibility = Visibility.Collapsed;
                    }
                }
                else
                {
                    TxtPopupCount.Text = string.IsNullOrWhiteSpace(TxtDrawCountNormal?.Text)
                        ? LocalizationService.Format("Main.Stats.DrawCountFormat", 0)
                        : TxtDrawCountNormal.Text;
                    if (TxtPopupPity5 != null) TxtPopupPity5.Visibility = Visibility.Collapsed;
                    if (TxtPopupPity4 != null) TxtPopupPity4.Visibility = Visibility.Collapsed;
                    if (TxtPopupExtra != null) TxtPopupExtra.Visibility = Visibility.Collapsed;
                    if (TxtPopupExtra2 != null) TxtPopupExtra2.Visibility = Visibility.Collapsed;
                }

                // 3.75：详情行补上「已抽取 X 个对象」，和「本次抽取详情」对话框里的已抽列表同源
                // 3.82.1：普通池「不重复抽取」关闭时，累计抽取次数取的是历史总数；
                //        详情行必须跟着用同一个数，否则会出现「累计 1234 / 已抽取 0 个对象」。
                if (TxtPopupDetailCount != null)
                {
                    int detail = Engine.DrawnCount;
                    if (!_statsAdvancedActive && TxtDrawCountNormal?.Tag is int normalCount)
                        detail = normalCount;
                    TxtPopupDetailCount.Text = LocalizationService.Format("Main.Popup.DetailCountFormat", detail);
                }
            }
            catch { }
        }

        private static void CopyPopupLine(TextBlock source, TextBlock target)
        {
            if (target == null) return;
            bool has = source != null && !string.IsNullOrWhiteSpace(source.Text);
            target.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
            target.Text = source?.Text ?? "";
            // 3.65：把原来的特殊颜色一起带过来（UP3星紫、3星蓝、保底红…），不要统一成灰色
            if (has && source.Foreground != null) target.Foreground = source.Foreground;
        }

        /// <summary>3.76：写一行面板文字；color 可以是 "Fg_xxx" 资源名或 "#RRGGBB"。</summary>
        private static void SetPopupLine(TextBlock target, string text, string color)
        {
            if (target == null) return;
            target.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
            target.Text = text ?? "";
            target.Foreground = !string.IsNullOrEmpty(color) && color.StartsWith("Fg_", StringComparison.Ordinal)
                ? ThemeManager.GetBrush(color)
                : ThemeManager.GetThemedBrushFromHex(color);
        }

        // ================================================================
        // 「抽取详情」面板（3.65 悬浮 / 固定，3.68 面板内可直接操作）
        // ================================================================

        private System.Windows.Threading.DispatcherTimer _statsCloseTimer;
        private bool _statsPinned;
        /// <summary>3.76：当前打开面板的锚点（简洁布局的「抽取详情」或详细布局蔚蓝卡池的「抽取详情」）。</summary>
        private FrameworkElement _statsAnchor;
        private bool _statsWindowHooked;
        private Window _statsWindow;

        /// <summary>面板卡片宽（和 XAML 里 Border 的 Width 保持一致，用来水平居中）。</summary>
        private const double DrawStatsPanelWidth = 272;

        /// <summary>卡片外面给阴影留的空白（XAML 里外层 Grid 的 Margin）。</summary>
        private const double DrawStatsShadowMargin = 12;

        private void HookStatsWindow()
        {
            if (_statsWindowHooked) return;
            var window = Window.GetWindow(this);
            if (window == null) return;
            _statsWindowHooked = true;
            _statsWindow = window;
            try { window.PreviewMouseDown += StatsWindow_PreviewMouseDown; } catch { }
            try { window.Deactivated += StatsWindow_Deactivated; } catch { }
        }

        private void UnhookStatsWindow()
        {
            if (!_statsWindowHooked) return;
            _statsWindowHooked = false;
            try { if (_statsWindow != null) _statsWindow.PreviewMouseDown -= StatsWindow_PreviewMouseDown; } catch { }
            try { if (_statsWindow != null) _statsWindow.Deactivated -= StatsWindow_Deactivated; } catch { }
            _statsWindow = null;
        }

        /// <summary>3.72：切到别的应用时主窗口失去激活，面板（独立弹层）要跟着收起，
        /// 否则它会一直压在其他应用的窗口上面。</summary>
        private void StatsWindow_Deactivated(object sender, EventArgs e)
        {
            try { HideDrawStatsPanel(); } catch { }
        }

        /// <summary>点面板外面（页面空白 / 其它按钮）就收起；点「抽取详情」本身交给它的 Click 处理。</summary>
        private void StatsWindow_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            try
            {
                if (DrawStatsPopup == null || !DrawStatsPopup.IsOpen) return;
                if (BtnDrawStats != null && BtnDrawStats.IsMouseOver) return;
                HideDrawStatsPanel();
            }
            catch { }
        }

        private void ShowDrawStatsPanel(bool pin, FrameworkElement anchor = null)
        {
            var target = anchor ?? BtnDrawStats;
            if (DrawStatsPopup == null || target == null) return;

            SyncDrawStatsPopup();
            UpdatePopupActions();
            _statsAnchor = target;
            DrawStatsPopup.PlacementTarget = target;
            DrawStatsPopup.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
            // 卡片中心对准按钮中心（弹层内容 = 卡片宽 + 两侧阴影留白）
            double outerWidth = DrawStatsPanelWidth + (DrawStatsShadowMargin * 2);
            DrawStatsPopup.HorizontalOffset = (target.ActualWidth - outerWidth) / 2;
            // 3.73.0：弹层底边贴着按钮顶边，卡片下方那 12px 阴影留白正好就是卡片与按钮的间距。
            // 3.74.0：再往上抬 12——鼠标悬停在按钮的放大镜图标上时，弹层窗口不能压到按钮上，
            // 否则按钮会收到 MouseLeave，出现「开一下又收起来」的反复闪动。
            DrawStatsPopup.VerticalOffset = -12;

            if (pin) _statsPinned = true;
            DrawStatsPopup.IsOpen = true;
        }

        private void HideDrawStatsPanel()
        {
            _statsPinned = false;
            CancelStatsClose();
            if (DrawStatsPopup != null) DrawStatsPopup.IsOpen = false;
        }

        /// <summary>鼠标移出后等一小会儿再关：避免面板弹出瞬间的鼠标抖动导致开了又关、反复闪烁。</summary>
        private void StartStatsClose()
        {
            if (_statsCloseTimer == null)
            {
                _statsCloseTimer = new System.Windows.Threading.DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(180)
                };
                _statsCloseTimer.Tick += (s, e) =>
                {
                    try { _statsCloseTimer.Stop(); } catch { }
                    if (_statsPinned) return;
                    // 3.74.0：鼠标还在按钮（包括按钮里的放大镜图标）或面板上时不收——
                    // 弹层窗口一出现，按钮可能收到一次 MouseLeave，不加判断就会「开一下又关」。
                    var anchor = _statsAnchor ?? BtnDrawStats;
                    if (anchor != null && anchor.IsMouseOver) return;
                    if (BtnDrawStats != null && BtnDrawStats.IsMouseOver) return;
                    if (DrawStatsPopup?.Child is UIElement panelChild && panelChild.IsMouseOver) return;
                    if (DrawStatsPopup != null) DrawStatsPopup.IsOpen = false;
                };
            }
            _statsCloseTimer.Stop();
            _statsCloseTimer.Start();
        }

        private void CancelStatsClose()
        {
            try { _statsCloseTimer?.Stop(); } catch { }
        }

        /// <summary>3.74.1：鼠标进出「抽取详情」底衬时重新算一次底衬颜色——
        /// 背景模糊开启时，悬浮的加深效果要作用在整块半透明底衬上。</summary>
        private void CompactShell_MouseEnter(object sender, MouseEventArgs e) => RefreshChromeScrim();

        private void CompactShell_MouseLeave(object sender, MouseEventArgs e) => RefreshChromeScrim();

        /// <summary>3.76：详细布局的卡片整块悬浮加深（不再只加深按钮那一小块）。</summary>
        private void StatusScrim_MouseEnter(object sender, MouseEventArgs e)
        {
            try
            {
                if (App.MainBackgroundBlur)
                    StatusScrim.Background = ThemeManager.GetBrush("Ui.AcrylicFillHover");
            }
            catch { }
        }

        private void StatusScrim_MouseLeave(object sender, MouseEventArgs e)
        {
            try { UpdateStatusTextContrast(); } catch { }
        }

        private void ChkDrawAnimationShell_MouseEnter(object sender, MouseEventArgs e)
        {
            try
            {
                if (App.MainBackgroundBlur)
                    ChkDrawAnimationShell.Background = ThemeManager.GetBrush("Ui.AcrylicFillHover");
            }
            catch { }
        }

        private void ChkDrawAnimationShell_MouseLeave(object sender, MouseEventArgs e)
        {
            try { RefreshChromeScrim(); } catch { }
        }

        private void RefreshChromeScrim()
        {
            try
            {
                Brush chrome = App.MainBackgroundBlur
                               && PoolBgImage != null
                               && PoolBgImage.Source != null
                               && PoolBgImage.Opacity > 0.01
                    ? ThemeManager.GetBrush("Ui.AcrylicFill")
                    : null;
                ApplyChromeScrim(chrome);
            }
            catch { }
        }

        /// <summary>鼠标悬浮「抽取详情」——预览面板（未固定）。</summary>
        private void BtnDrawStats_MouseEnter(object sender, MouseEventArgs e)
        {
            try
            {
                CancelStatsClose();
                if (DrawStatsPopup == null || DrawStatsPopup.IsOpen) return;
                ShowDrawStatsPanel(pin: false);
            }
            catch { }
        }

        private void BtnDrawStats_MouseLeave(object sender, MouseEventArgs e)
        {
            try
            {
                if (_statsPinned) return;
                // 3.74.0：鼠标只是从图标挪到按钮里的文字，不算「离开」
                if (BtnDrawStats != null && BtnDrawStats.IsMouseOver) return;
                StartStatsClose();
            }
            catch { }
        }

        /// <summary>鼠标移到面板上：别让「移出按钮」的延时把它关掉，否则点不到面板里的按钮。</summary>
        private void DrawStatsPanel_MouseEnter(object sender, MouseEventArgs e)
        {
            CancelStatsClose();
        }

        private void DrawStatsPanel_MouseLeave(object sender, MouseEventArgs e)
        {
            try
            {
                if (_statsPinned) return;
                StartStatsClose();
            }
            catch { }
        }

        /// <summary>点击「抽取详情」——固定面板（鼠标移开也不收起）；再点一次收起。</summary>
        private void BtnDrawStats_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                CancelStatsClose();
                if (_currentPoolIndex >= 0 && _currentPoolIndex < _allPools.Count
                    && _allPools[_currentPoolIndex].NeedsUnlock
                    && !EnsurePoolUnlockedAt(_currentPoolIndex)) return;
                if (_statsPinned && DrawStatsPopup?.IsOpen == true) HideDrawStatsPanel();
                else ShowDrawStatsPanel(pin: true);
            }
            catch { }
        }

        /// <summary>3.76：详细布局下蔚蓝档案（新/旧）的「抽取详情」入口，打开同一个面板。</summary>
        private void BtnAdvancedStats_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                CancelStatsClose();
                if (_currentPoolIndex >= 0 && _currentPoolIndex < _allPools.Count
                    && _allPools[_currentPoolIndex].NeedsUnlock
                    && !EnsurePoolUnlockedAt(_currentPoolIndex)) return;
                if (_statsPinned && DrawStatsPopup?.IsOpen == true) HideDrawStatsPanel();
                else ShowDrawStatsPanel(pin: true, anchor: BtnAdvancedStats);
            }
            catch { }
        }

        private void BtnAdvancedStats_MouseEnter(object sender, MouseEventArgs e)
        {
            try
            {
                CancelStatsClose();
                if (DrawStatsPopup == null || DrawStatsPopup.IsOpen) return;
                ShowDrawStatsPanel(pin: false, anchor: BtnAdvancedStats);
            }
            catch { }
        }

        private void BtnAdvancedStats_MouseLeave(object sender, MouseEventArgs e)
        {
            try
            {
                if (_statsPinned) return;
                if (BtnAdvancedStats != null && BtnAdvancedStats.IsMouseOver) return;
                StartStatsClose();
            }
            catch { }
        }

        private void StatsReset_Click(object sender, RoutedEventArgs e)
        {
            // 3.73.0：点「重置」不再收起面板——面板上的次数会立刻变回 0，
            // 顺便在窗口顶部给一条「已重置本次抽取数据。」的提示，让用户知道点到了。
            ResetDrawRecords();
            ToastNotification.ShowSuccess(Window.GetWindow(this), LocalizationService.Get("Main.Stats.ResetDone"));
        }

        private void StatsDetail_Click(object sender, RoutedEventArgs e)
        {
            HideDrawStatsPanel();
            ShowDrawDetailDialog();
        }

        private void DrawStatsPopup_Closed(object sender, EventArgs e)
        {
            _statsPinned = false;
        }

        private void ChkDrawAnimation_Click(object sender, RoutedEventArgs e)
        {
            PoolUiState.SetDrawAnimation(CurrentPoolDir(), ChkDrawAnimation.IsChecked == true);
        }

        private string CurrentPoolDir()
        {
            try
            {
                if (_currentPoolIndex >= 0 && _currentPoolIndex < _allPools.Count)
                    return _allPools[_currentPoolIndex].Dir;
            }
            catch { }
            return "";
        }

        /// <summary>按当前卡池恢复「不重复抽取 / 抽卡动画」的开关状态。</summary>
        private void ApplyPoolUiState()
        {
            try
            {
                string dir = CurrentPoolDir();

                bool noRepeat = PoolUiState.GetNoRepeat(dir, App.IsNoRepeat);
                if (ChkNoRepeat != null) ChkNoRepeat.IsChecked = noRepeat;
                // 3.68：简洁布局的开关和详细布局的状态区是两个控件，状态要一起同步
                if (ChkNoRepeatCompact != null) ChkNoRepeatCompact.IsChecked = noRepeat;
                if (ChkNoRepeat != null)
                {
                    if (TxtResetHyperlink != null)
                        TxtResetHyperlink.Visibility = noRepeat ? Visibility.Visible : Visibility.Collapsed;

                    if (TxtDrawDetailLink != null)
                        TxtDrawDetailLink.Visibility = noRepeat ? Visibility.Visible : Visibility.Collapsed;
                }

                if (ChkDrawAnimation != null)
                    ChkDrawAnimation.IsChecked = PoolUiState.GetDrawAnimation(dir, true);

                UpdateReportButton();
                UpdatePopupActions();
            }
            catch { }
        }

        private void ChkNoRepeat_Click(object sender, RoutedEventArgs e)
        {
            bool on = (sender as CheckBox)?.IsChecked == true;
            // 两个开关互相同步（代码赋值不会再触发 Click，不会递归）
            if (ChkNoRepeat != null && ChkNoRepeat.IsChecked != on) ChkNoRepeat.IsChecked = on;
            if (ChkNoRepeatCompact != null && ChkNoRepeatCompact.IsChecked != on) ChkNoRepeatCompact.IsChecked = on;

            App.IsNoRepeat = on;
            PoolUiState.SetNoRepeat(CurrentPoolDir(), on);
            App.SaveSettings();
            UpdateDrawCountDisplay();
            TxtResetHyperlink.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            if (TxtDrawDetailLink != null)
                TxtDrawDetailLink.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            UpdatePopupActions();
        }

        private async void PerformDraw(int count)
        {
            if (_currentPoolIndex < 0 || _currentPoolIndex >= _allPools.Count) return;
            var pool = _allPools[_currentPoolIndex];
            if (pool.Items.Count == 0) return;

            // 3.81.2-Snapshot-3：未开无上限 9,999；开启后禁用历史 1,000,000；启用历史保留 2,147,483,647
            int drawLimit = DrawFlowHelper.GetDrawCountLimit();
            if (count > drawLimit)
            {
                CustomMessageBox.Show(Window.GetWindow(this),
                    LocalizationService.Format("Main.InvalidDrawCountFormat", drawLimit),
                    LocalizationService.Get("Main.Common.Hint"), MessageBoxButton.OK, MessageBoxImage.Warning);
                UpdateDrawCountDisplay();
                SetDrawButtonsVisible(true);
                return;
            }

            var drawTimer = System.Diagnostics.Stopwatch.StartNew();
            RuntimeLog.Info($"开始抽取：卡池={pool.UniqueName}，次数={count}，不重复={ChkNoRepeat.IsChecked == true}");

            LoadPersonalizationForPool(pool);

            var session = DrawSession.Current ?? new DrawSession();
            session.Pool = pool;
            session.Pers = _currentPersonalization ?? new PersonalizationSettings();
            session.NoRepeat = ChkNoRepeat.IsChecked == true;
            session.Highlight = HighlightConfig.FromSettings(Engine.GetGachaSettings(pool.Dir));
            session.LastDrawCount = count;
            session.RefreshDisplayMode();

            session.UseAnimation = _shouldShowAnimationCheckbox
                                && ChkDrawAnimation?.IsChecked == true;

            // ★ 3.77.0-snapshot-17：只有「开启实验性开关 + 次数 > 9999 + 关闭不重复抽取」的普通卡池，
            //   才走独立批量路径；高级规则卡池仍走原有 PerformDraw，保留保底/状态机。
            // ★ 3.81.2-Snapshot-2：高级规则卡池也允许 > 9999 次；所有大次数抽取都不播逐条动画。
            bool advancedRules = Engine.HasActiveGachaStrategy(pool.Dir);
            bool unlimitedPath = App.UnlimitedDrawCount && !advancedRules && count > 9999 && session.NoRepeat == false;
            bool hugeDraw = App.UnlimitedDrawCount && count > 9999;
            if (hugeDraw) session.UseAnimation = false;

            // 3.81.2-Snapshot-1：历史禁用且超过 100 万次时，先确认明细无法恢复
            if (unlimitedPath
                && !DrawFlowHelper.ConfirmHistoryDisabledOverflow(Window.GetWindow(this), count))
            {
                UpdateDrawCountDisplay();
                SetDrawButtonsVisible(true);
                return;
            }

            DrawSession.Current = session;
            RuntimeLog.Info($"抽取参数：卡池={pool.UniqueName}，条目={pool.ItemCount}，次数={count}，不重复={session.NoRepeat}，动画={session.UseAnimation}，展示模式={session.DisplayMode}");

            // ★ 计算放后台线程，避免界面在抽取/统计期间进入「未响应」；
            //   但遮罩只在真正耗时（≥500 次）时才显示 —— 少量抽取显示遮罩会一闪而过。
            var win = Window.GetWindow(this) as MainWindow;
            bool heavyWork = count >= UiThresholds.BackgroundWorkMinCount;
            bool showBusy = count >= UiThresholds.LoadingOverlayMinCount;
            List<DrawResultData> results;
            try
            {
                if (unlimitedPath)
                {
                    win?.ShowDrawBusy(LocalizationService.Get("Main.Draw.Busy"));
                    await Dispatcher.Yield(DispatcherPriority.Background);
                    results = await Task.Run(() => session.PerformDrawUnlimited(count));
                }
                else if (heavyWork)
                {
                    if (showBusy) win?.ShowDrawBusy(LocalizationService.Get("Main.Draw.Busy"));
                    await Dispatcher.Yield(DispatcherPriority.Background);
                    results = await Task.Run(() => session.PerformDraw(count));
                }
                else
                {
                    results = session.PerformDraw(count);
                }
            }
            catch (Exception ex)
            {
                // ★ 不在 async void 里 throw（会变成未处理异常直接炸掉进程），
                //   改为记录日志并提示用户。
                RuntimeLog.Error(ex, $"抽取失败：卡池={pool.UniqueName}，次数={count}");
                CustomMessageBox.Show(Window.GetWindow(this),
                    LocalizationService.Format("Main.Draw.FailedFormat", ex.Message),
                    LocalizationService.Get("Main.Draw.FailedTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            finally
            {
                if (showBusy) win?.HideDrawBusy();
            }

            RuntimeLog.Info($"抽取完成：卡池={pool.UniqueName}，请求={count}，结果={results.Count}，耗时={drawTimer.ElapsedMilliseconds}ms");

            if (results.Count == 0) { UpdateDrawCountDisplay(); return; }

            if (session.UseAnimation)
            {
                MessageBus.Publish(new AppMessages.OpenDrawAnimation(
                    results, pool.Dir, count, session.Pers, session.Highlight, session.DisplayMode, count == 1));
                MessageBus.Publish(new AppMessages.NavigateTo("DrawAnimation"));
            }
            else
            {
                MessageBus.Publish(new AppMessages.OpenDrawResultPage(
                    results, pool.Dir, count, session.Pers, session.Highlight, session.DisplayMode,
                    unlimitedPath ? session.TotalDrawn : 0, App.IsHistoryDisabled));
                MessageBus.Publish(new AppMessages.NavigateTo("DrawResultPage"));
            }

            UpdateDrawCountDisplay();
        }

        /// <summary>启用高级抽卡规则的卡池才显示「查看抽取报告」。</summary>
        private bool _reportRowHooked;
        private void UpdateReportButton()
        {
            try
            {
                if (BtnViewReport == null) return;

                _showReportButton = !string.IsNullOrEmpty(CurrentPoolDir()) && App.IsGachaReportVisible;

                // 3.68：详细布局右下角一个「查看抽取报告」，简洁布局的收进「抽取详情」面板
                ApplyBottomChromeVisibility();
                try { UpdateStatusTextContrast(); } catch { }
            }
            catch { }
        }

        /// <summary>3.81：右键某个卡池直接打开它的抽取报告（先切到该池，再走主界面报告入口）。</summary>
        private void ViewPoolReportAt(int index)
        {
            try
            {
                if (index < 0 || index >= _allPools.Count) return;
                if (!EnsurePoolUnlockedAt(index)) return;
                if (_currentPoolIndex != index) SelectPool(index);

                HideDrawStatsPanel();
                string dir = _allPools[index].Dir;
                if (string.IsNullOrEmpty(dir)) return;

                App.LastSelectedPoolDir = dir;
                App.GachaReportReturnPage = "Main";
                App.SaveSettings();

                MessageBus.Publish(new AppMessages.NavigateTo("GachaReport"));
            }
            catch (Exception ex)
            {
                RuntimeLog.Error(ex, "主页：打开卡池抽取报告失败");
            }
        }

        private void BtnViewReport_Click(object sender, RoutedEventArgs e)
        {            try
            {
                HideDrawStatsPanel();
                if (_currentPoolIndex < 0 || _currentPoolIndex >= _allPools.Count) return;
                if (!EnsurePoolUnlockedAt(_currentPoolIndex)) return;
                string dir = CurrentPoolDir();
                if (string.IsNullOrEmpty(dir)) return;

                App.LastSelectedPoolDir = dir;
                App.GachaReportReturnPage = "Main";
                App.SaveSettings();

                MessageBus.Publish(new AppMessages.NavigateTo("GachaReport"));
            }
            catch { }
        }
        /// <summary>主界面右键封面：打开与卡池列表相同的菜单（含「调整封面」）。</summary>
        private void CenterPanelRoot_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            try
            {
                if (_currentPoolIndex < 0 || _currentPoolIndex >= _allPools.Count) return;

                var menu = BuildPoolContextMenu(_currentPoolIndex);
                menu.PlacementTarget = CenterPanelRoot;
                menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
                menu.IsOpen = true;
                e.Handled = true;
            }
            catch { }
        }

        private void BtnOptions_Click(object sender, RoutedEventArgs e) => MessageBus.Publish(new AppMessages.NavigateTo("Options"));

        private void BtnHistory_Click(object sender, RoutedEventArgs e)
        {
            // ★ 完全没有卡池时也允许进入历史记录页，页面里会显示“当前未找到任何卡池。”
            if (_allPools == null || _allPools.Count == 0)
            {
                MessageBus.Publish(new AppMessages.NavigateTo("History"));
                return;
            }

            if (_currentPoolIndex < 0 || _currentPoolIndex >= _allPools.Count)
            {
                CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Get("Main.Draw.SelectPoolFirst"), LocalizationService.Get("Main.Common.Hint"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (!EnsurePoolUnlockedAt(_currentPoolIndex)) return;
            if (_allPools[_currentPoolIndex].ItemCount == 0)
            {
                CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Get("Main.Draw.SelectPoolFirst"), LocalizationService.Get("Main.Common.Hint"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            MessageBus.Publish(new AppMessages.NavigateTo("History"));
        }

        private void BtnDraw1_Click(object sender, RoutedEventArgs e)
        {
            TryCompleteLolChallenge();
            if (_currentPoolIndex < 0 || _currentPoolIndex >= _allPools.Count) return;
            if (!EnsurePoolUnlockedAt(_currentPoolIndex)) return;
            var pool = _allPools[_currentPoolIndex];
            if (pool.Items.Count == 0) return;

            var win = Window.GetWindow(this);
            int? adjusted = DrawFlowHelper.CheckAndAdjustCount(
                win, pool, Engine, ChkNoRepeat.IsChecked == true, 1);
            if (adjusted == null)
            {
                // ★ 修复：此处虽然是单抽，但为了防御状态不一致，取消时也确保恢复
                SetDrawButtonsVisible(true);
                return;
            }

            PerformDraw(adjusted.Value);
        }

        private async void BtnDrawMulti_Click(object sender, RoutedEventArgs e)
        {
            TryCompleteLolChallenge();
            var win = Window.GetWindow(this) as MainWindow;
            if (win == null) return;

            if (_currentPoolIndex < 0 || _currentPoolIndex >= _allPools.Count) return;
            if (!EnsurePoolUnlockedAt(_currentPoolIndex)) return;
            var pool = _allPools[_currentPoolIndex];
            if (pool.Items.Count == 0) return;

            // 3.81.2-Snapshot-3：次数面板上限按开关与历史记录状态决定
            int panelMax = DrawFlowHelper.GetDrawCountLimit();
            int? picked = await win.ShowDrawCountPanelAsync(10, panelMax);
            if (picked == null)
            {
                // ★ 修复：如果在输入面板上直接点击了取消，面板在关闭时可能已经恢复过，这里防御性调用一次（由于状态一致会直接返回，不会重复播放动画）
                SetDrawButtonsVisible(true);
                return;
            }

            int count = picked.Value;

            int? adjusted = DrawFlowHelper.CheckAndAdjustCount(
                win, pool, Engine, ChkNoRepeat.IsChecked == true, count);
            if (adjusted == null)
            {
                // ★ 修复：在“超出数量”或“抽完”的弹窗上点击取消，通过标准动画方法平滑恢复按钮
                SetDrawButtonsVisible(true);
                return;
            }

            PerformDraw(adjusted.Value);
        }

        private void ResetText_Click(object sender, RoutedEventArgs e) => ResetDrawRecords();

        private void ResetDrawRecords()
        {
            Engine.ResetDrawnIndices();
            if (_currentPoolIndex >= 0 && _currentPoolIndex < _allPools.Count)
                Engine.ResetGachaState(_allPools[_currentPoolIndex].Dir);
            UpdateDrawCountDisplay();
        }

        private void BtnNewPoolFromMain_Click(object sender, RoutedEventArgs e)
        {
            MessageBus.Publish(new AppMessages.OpenPoolEditor(""));
        }

        private void BtnImportPoolFromMain_Click(object sender, RoutedEventArgs e)
        {
            string targetParent = App.SearchDirectories.FirstOrDefault(d => App.IsValidDirectoryPath(d));

            if (string.IsNullOrEmpty(targetParent) || !App.IsDirectoryWritable(targetParent))
            {
                CustomMessageBox.Show(Window.GetWindow(this),
                    LocalizationService.Get("Main.Import.NoWritable"),
                    LocalizationService.Get("Main.Import.Title"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var dialog = new ImportPoolsDialog(targetParent) { Owner = Window.GetWindow(this) };
            if (dialog.ShowDialog() == true)
            {
                MessageBus.Publish(new AppMessages.PoolListChanged());
            }
        }
    }
}
