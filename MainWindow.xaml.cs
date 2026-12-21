using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using RandomDrawer.Messaging;

namespace RandomDrawer
{
    public partial class MainWindow : Window
    {
        private readonly Dictionary<string, UserControl> _pageCache = new Dictionary<string, UserControl>();
        private readonly Stack<string> _navStack = new Stack<string>();
        private readonly Dictionary<string, string> _parentPageCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private static readonly HashSet<string> _transientPages = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "Personalization", "DrawResultPage", "DrawAnimation" };

        private static readonly HashSet<string> _drawFlowPages = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "DrawAnimation", "DrawResultPage" };

        private bool _isGoingBack = false;
        private bool _isSwitching = false;
        private bool _skipLeaveCheck = false;
        private DispatcherTimer _switchWatchdog;

        private string _pendingNavKey = null;
        private bool _pendingIsBack = false;

        private string _currentPageKey = "Main";
        /// <summary>3.82.2-Snapshot-9：最近一次非最小化状态（用于关闭时记住最大化）。</summary>
        private WindowState _lastNonMinimizedWindowState = WindowState.Normal;
        /// <summary>3.82.1-Snapshot-2：封面编辑页未创建时暂存的打开请求，页面创建后补发。</summary>
        private AppMessages.OpenCoverEditor _pendingCoverEditor;
        /// <summary>3.82.1-Snapshot-10：抽取动画 / 结果页首次打开时页面还没创建（懒加载），
        /// 数据消息会先于页面订阅到达而丢失 —— 暂存起来，页面创建后补发。</summary>
        private AppMessages.OpenDrawAnimation _pendingDrawAnimation;
        private AppMessages.OpenDrawResultPage _pendingDrawResult;
        /// <summary>3.82.1-Snapshot-13：编辑卡池 / 高级规则 / 个性化这三类页面也是懒加载，
        /// 打开参数先于页面创建到达会丢失 —— 同样缓存到页面创建后补发。</summary>
        private AppMessages.OpenPoolEditor _pendingPoolEditor;
        private AppMessages.OpenAdvancedGacha _pendingAdvancedGacha;
        private AppMessages.OpenPersonalization _pendingPersonalization;
        private UserControl _currentPage = null;

        private static readonly TimeSpan TopBarDuration = TimeSpan.FromMilliseconds(240);
        /// <summary>3.45：返回主界面时导航栏与页面同时退场，动画整体加速。</summary>
        private static readonly TimeSpan TopBarFastHideDuration = TimeSpan.FromMilliseconds(90);
        private const double TopBarFullHeight = 48;

        private readonly MediaPlayer _musicPlayer = new MediaPlayer();
        /// <summary>当前卡池封面视频是否带声音（由主界面探测后通知）。</summary>
        private bool _coverAudioActive = false;
        private string _loadedMusicFullPath = "";
        /// <summary>本次运行内确认无法播放的曲目（相对资源目录）；列表循环 / 随机播放会自动跳过。</summary>
        private readonly HashSet<string> _brokenMusicTracks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>当前自动切歌的目标曲目；为空表示本次加载来自用户主动选择。</summary>
        private string _autoAdvancePath = "";
        private string _currentMusicPath = "";
        private bool _musicErrorShown = false;
        private bool _musicShouldPlay;
        private System.Windows.Threading.DispatcherTimer _musicDebounce;
        // ★ 防抖计时器只创建一次，必须读取“当前”待应用参数，不能捕获第一次调用时的值
        private string _musicPendingPath = "";
        private bool _musicPendingEnabled;
        private double _musicPendingVolume = 0.5;
        private bool _musicPendingMuted;
        private bool _isAppActive = true;
        private bool _startupErrorShown;

        private readonly List<Key> _cheatCode = new List<Key>
        { Key.Up, Key.Up, Key.Down, Key.Down, Key.Left, Key.Right, Key.Left, Key.Right };
        private int _cheatIndex = 0;

        // ================================================================
        // ★ 抽取次数浮动面板
        // ================================================================
        private TaskCompletionSource<int?> _drawCountTcs;
        private int _drawCountMax = 9999;

        // ★ 记录"因面板打开而被隐藏按钮"的宿主
        private IDrawButtonsHost _hiddenButtonHost = null;

        // ================================================================
        // ★ CompositionTarget.Rendering 动画引擎
        // ================================================================
        private enum PanelAnimState { Idle, Showing, Hiding }
        private PanelAnimState _panelAnimState = PanelAnimState.Idle;
        private Stopwatch _panelAnimClock;
        private double _panelAnimStartY;
        private double _panelAnimTargetY;
        private double _panelAnimStartOpacity;
        private double _panelAnimTargetOpacity;
        private double _panelAnimDurationMs;
        private Action _panelAnimCompleted;
        private bool _panelAnimSubscribed = false;

        // 面板的动画常量
        private const double PanelShowFromY = 40;
        private const double PanelHideToY = 40;
        private const double PanelShowDurationMs = 240;
        private const double PanelHideDurationMs = 180;

        public MainWindow()
        {
            InitializeComponent();

            // 3.79.1-Snapshot-2：全局省略号提示（截断的 TextBlock 悬浮显示完整文本）
            EllipsisHint.Install(this);

            ApplyScreenAdaptation();

            try { _musicPlayer.Volume = App.MusicVolume; } catch { }
            try { _musicPlayer.IsMuted = App.IsMuted; } catch { }

            MessageBus.Subscribe<AppMessages.NavigateTo>(OnNavigateRequested);
            MessageBus.Subscribe<AppMessages.NavigateBack>(OnNavigateBackRequested);
            MessageBus.Subscribe<AppMessages.MusicSettingsChanged>(OnMusicSettingsChanged);
            MessageBus.Subscribe<AppMessages.DrawResultPageContinueDraw>(OnDrawResultPageContinueDraw);
            // 窗口标题里的 {pool} / {page} 会随卡池与页面变化
            MessageBus.Subscribe<AppMessages.CurrentPoolChanged>(OnCurrentPoolChangedForTitle);
            MessageBus.Subscribe<AppMessages.PoolCoverAudioChanged>(OnPoolCoverAudioChanged);
            MessageBus.Subscribe<AppMessages.PoolAudioSettingsChanged>(OnPoolAudioSettingsChanged);
            MessageBus.Subscribe<AppMessages.PoolListChanged>(OnPoolListChangedForTitle);
            MessageBus.Subscribe<AppMessages.UiOptionsChanged>(OnUiOptionsChangedForTitle);
            MessageBus.Subscribe<AppMessages.LolChanged>(OnLolChangedForTitle);
            // 3.82.1-Snapshot-2：封面编辑页是懒加载的，页面还没创建时先把打开请求记下来
            MessageBus.Subscribe<AppMessages.OpenCoverEditor>(OnOpenCoverEditorRequested);
            // 3.82.1-Snapshot-10：抽取动画 / 结果页同样是懒加载，先记下数据、页面创建后补发
            MessageBus.Subscribe<AppMessages.OpenDrawAnimation>(OnOpenDrawAnimationRequested);
            MessageBus.Subscribe<AppMessages.OpenDrawResultPage>(OnOpenDrawResultPageRequested);
            MessageBus.Subscribe<AppMessages.OpenPoolEditor>(OnOpenPoolEditorRequested);
            MessageBus.Subscribe<AppMessages.OpenAdvancedGacha>(OnOpenAdvancedGachaRequested);
            MessageBus.Subscribe<AppMessages.OpenPersonalization>(OnOpenPersonalizationRequested);

            _musicPlayer.MediaEnded += MusicPlayer_MediaEnded;
            _musicPlayer.MediaFailed += MusicPlayer_MediaFailed;
            _musicPlayer.MediaOpened += MusicPlayer_MediaOpened;

            if (Application.Current != null)
            {
                Application.Current.Activated += App_Activated;
                Application.Current.Deactivated += App_Deactivated;
            }

            this.StateChanged += MainWindow_StateChanged;

            BuildPageCache();

            // 3.79.0：切换语言后要重建缓存里的页面（DynamicResource 的文本由资源字典自动刷新，
            // 代码里生成的文本和页面初始化时写死的文本需要重建才能更新）
            LocalizationService.LanguageChanged += OnLanguageChanged;

            UpdateWindowTitle();

            SourceInitialized += (s, e) =>
            {
                SingleInstance.Hook(this);
                try { ThemeManager.ApplyWindowChrome(this); } catch { }
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    try { ThemeManager.ApplyWindowChrome(this); } catch { }
                }), DispatcherPriority.ApplicationIdle);
            };

            Loaded += MainWindow_Loaded;
            Closed += MainWindow_Closed;
            // 3.82.1-Snapshot-4：首帧之前先挂遮罩（WPF 首帧可能比 ContentRendered 早很多）
            PrepareStartupOverlay();
            // 窗口首帧之后才开始计时判定（首帧前的构建过程用户看不到）
            ContentRendered += MainWindow_ContentRendered;
        }

        /// <summary>
        /// 3.82.1-Snapshot-4：窗口创建时就先挂上启动遮罩。
        /// 只等 ContentRendered 再显示会先露出 1 秒左右的白底空白窗口 —— 那正是「启动白屏」的来源。
        /// </summary>
        private void PrepareStartupOverlay()
        {
            try
            {
                if (!App.StartupOverlayEnabled || App.IsSmokeTest) return;
                if (App.ShowWelcome) return;          // 欢迎页是首屏，不挂遮罩
                if (StartupOverlay == null) return;

                StartupOverlay.BeginAnimation(UIElement.OpacityProperty, null);
                StartupOverlay.Opacity = 1;
                StartupOverlay.Visibility = Visibility.Visible;
                _startupOverlayVisible = true;
                _startupOverlayShownUtc = DateTime.UtcNow;

                // 窗口先透明：首帧完成前不显示白底空白，等 ContentRendered 再显示窗口
                this.Opacity = 0;
                _startupWindowTransparent = true;

                // 兜底：ContentRendered 万一没触发，2 秒后强制显示窗口，避免一直看不见
                StopStartupTimer(ref _startupWindowFallbackTimer);
                _startupWindowFallbackTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2000) };
                _startupWindowFallbackTimer.Tick += (s, e) => ShowStartupWindow();
                _startupWindowFallbackTimer.Start();
            }
            catch (Exception ex) { RuntimeLog.Error(ex, "预显示启动遮罩失败"); }
        }

        /// <summary>3.79.0：创建页面缓存。3.82.1-Snapshot-2：除主界面外改为懒加载（首次导航时创建）。</summary>
        private void BuildPageCache()
        {
            var totalWatch = System.Diagnostics.Stopwatch.StartNew();
            _pageCache.Clear();
            // 主界面在启动时就要存在：启动路径、无封面兜底、跨页面返回都直接引用它
            _pageCache["Main"] = CreateCachedPage("Main", () => new MainPage_UC());
            totalWatch.Stop();
            if (App.EnableStartupProbe)
                RuntimeLog.Info($"[Startup] BuildPageCache={totalWatch.ElapsedMilliseconds}ms（懒加载，仅 Main）");
        }

        /// <summary>3.82.1-Snapshot-2：按 key 创建页面（懒加载与语言切换重建共用）。</summary>
        private UserControl CreatePageByKey(string key)
        {
            switch (key)
            {
                case "Main": return new MainPage_UC();
                case "Pool": return new NewPoolPage_UC();
                case "History": return new HistoryPage_UC();
                case "GachaReport": return new GachaReportPage_UC();
                case "Options": return new OptionsPage_UC();
                case "AdvancedGacha": return new AdvancedGachaPage_UC();
                case "Personalization": return new PersonalizationPage_UC();
                case "DrawResultPage": return new DrawResultPage_UC();
                case "DrawAnimation": return new DrawAnimationPage_UC();
                case "CoverEditor": return new CoverEditorPage_UC();
                case "Welcome": return new WelcomePage_UC();
                default: return null;
            }
        }

        /// <summary>3.82.1-Snapshot-2：编辑页还没创建时先记下打开请求，页面创建后补发（懒加载）。</summary>
        private void OnOpenCoverEditorRequested(AppMessages.OpenCoverEditor msg)
        {
            if (msg == null) return;
            if (!_pageCache.ContainsKey("CoverEditor")) _pendingCoverEditor = msg;
        }

        /// <summary>3.82.1-Snapshot-10：抽取动画页还没创建时先记下数据，页面创建后补发（懒加载）。</summary>
        private void OnOpenDrawAnimationRequested(AppMessages.OpenDrawAnimation msg)
        {
            if (msg == null) return;
            if (!_pageCache.ContainsKey("DrawAnimation")) _pendingDrawAnimation = msg;
        }

        /// <summary>3.82.1-Snapshot-10：抽取结果页还没创建时先记下数据，页面创建后补发（懒加载）。</summary>
        private void OnOpenDrawResultPageRequested(AppMessages.OpenDrawResultPage msg)
        {
            if (msg == null) return;
            if (!_pageCache.ContainsKey("DrawResultPage")) _pendingDrawResult = msg;
        }

        /// <summary>3.82.1-Snapshot-13：编辑卡池页还没创建时先记下打开参数，页面创建后补发。
        /// 3.82.1-Snapshot-15：这条消息的导航原本由 <c>NewPoolPage</c> 自己处理 —— 页面还没创建时
        /// 没人导航，消息会被吞掉（表现为点「修改 / 新建卡池」完全没反应）。改为由主窗口主动跳转。</summary>
        private void OnOpenPoolEditorRequested(AppMessages.OpenPoolEditor msg)
        {
            if (msg == null) return;
            if (_pageCache.ContainsKey("Pool")) return;

            _pendingPoolEditor = msg;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try { Navigate("Pool"); } catch { }
            }), DispatcherPriority.Background);
        }

        /// <summary>3.82.1-Snapshot-13：高级规则页还没创建时先记下打开参数，页面创建后补发。</summary>
        private void OnOpenAdvancedGachaRequested(AppMessages.OpenAdvancedGacha msg)
        {
            if (msg == null) return;
            if (!_pageCache.ContainsKey("AdvancedGacha")) _pendingAdvancedGacha = msg;
        }

        /// <summary>3.82.1-Snapshot-13：个性化页每次进入都重建，先记下参数、页面创建后补发。</summary>
        private void OnOpenPersonalizationRequested(AppMessages.OpenPersonalization msg)
        {
            if (msg == null) return;
            if (!_pageCache.ContainsKey("Personalization")) _pendingPersonalization = msg;
        }

        /// <summary>3.82.1-Snapshot-2：懒加载入口 —— 首次访问某个页面时才构造它。</summary>
        private UserControl GetOrCreatePage(string key)
        {
            if (_pageCache.TryGetValue(key, out var page) && page != null) return page;

            var watch = System.Diagnostics.Stopwatch.StartNew();
            page = CreatePageByKey(key);
            watch.Stop();
            if (page == null) return null;
            _pageCache[key] = page;
            if (App.EnableStartupProbe && watch.ElapsedMilliseconds >= 30)
                RuntimeLog.Info($"[Startup] Page:{key}={watch.ElapsedMilliseconds}ms（懒加载）");

            // 编辑页刚创建时补发缓存的打开请求，否则会停在空状态（主界面「调整封面」先发消息、后导航）
            if (key == "CoverEditor" && _pendingCoverEditor != null)
            {
                var pending = _pendingCoverEditor;
                _pendingCoverEditor = null;
                try { MessageBus.Publish(pending); } catch { }
            }
            // 抽取动画 / 结果页刚创建时补发数据（两者都是先发数据、后导航）
            if (key == "DrawAnimation" && _pendingDrawAnimation != null)
            {
                var pending = _pendingDrawAnimation;
                _pendingDrawAnimation = null;
                try { MessageBus.Publish(pending); } catch { }
            }
            if (key == "DrawResultPage" && _pendingDrawResult != null)
            {
                var pending = _pendingDrawResult;
                _pendingDrawResult = null;
                try { MessageBus.Publish(pending); } catch { }
            }
            if (key == "Pool" && _pendingPoolEditor != null)
            {
                var pending = _pendingPoolEditor;
                _pendingPoolEditor = null;
                try { MessageBus.Publish(pending); } catch { }
            }
            if (key == "AdvancedGacha" && _pendingAdvancedGacha != null)
            {
                var pending = _pendingAdvancedGacha;
                _pendingAdvancedGacha = null;
                try { MessageBus.Publish(pending); } catch { }
            }
            if (key == "Personalization" && _pendingPersonalization != null)
            {
                var pending = _pendingPersonalization;
                _pendingPersonalization = null;
                try { MessageBus.Publish(pending); } catch { }
            }

            return page;
        }

        /// <summary>3.82.1：单页构造耗时埋点（只有超过 30ms 才记录，避免日志被小页面刷满）。</summary>
        private static T CreateCachedPage<T>(string key, Func<T> factory) where T : class
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            T page = factory();
            watch.Stop();
            if (App.EnableStartupProbe && watch.ElapsedMilliseconds >= 30)
                RuntimeLog.Info($"[Startup] Page:{key}={watch.ElapsedMilliseconds}ms");
            return page;
        }

        // ================================================================
        // ★ 启动遮罩（3.82.1-Snapshot-4）
        //   完全遮挡窗口，等「主界面就绪 + 背景音乐就绪」后移除。
        //   ★ 首帧立即遮挡，不用「延迟显示」：启动期 UI 线程被同步加载占满，
        //     DispatcherTimer 会被推迟到数秒后（实测 2.9 秒）才触发，
        //     延迟显示等于把遮罩拖到就绪之后 —— 结果用户看到的是没有遮罩的白屏。
        // ================================================================
        /// <summary>最短停留：遮罩一旦显示，至少停留这么久再淡出（从窗口真正显示算起）。</summary>
        private const double StartupOverlayMinVisibleMs = 500;
        private const double StartupOverlayFadeOutMs = 180;
        /// <summary>兜底：超时强制淡出并记 WARN，避免异常情况下界面被锁死。</summary>
        private const double StartupOverlayTimeoutMs = 8000;

        private DispatcherTimer _startupOverlayMinTimer;
        private DispatcherTimer _startupOverlayTimeoutTimer;
        private DispatcherTimer _startupWindowFallbackTimer;
        private DateTime _startupOverlayShownUtc = DateTime.MinValue;
        private bool _startupOverlayVisible;
        private bool _startupOverlayHiding;
        private bool _startupWindowTransparent;
        private bool _startupMainReady;
        private bool _startupMusicReady;

        /// <summary>3.82.1-Snapshot-4：窗口首帧后开始计时；预显示模式下遮罩已经挂着，只补计时与兜底。</summary>
        private void MainWindow_ContentRendered(object sender, EventArgs e)
        {
            ContentRendered -= MainWindow_ContentRendered;
            try
            {
                // 欢迎页是首屏，不挂遮罩（主界面此时还没导航，按配置判断）
                if (App.ShowWelcome && !App.IsSmokeTest) return;
                if (!App.StartupOverlayEnabled || App.IsSmokeTest) return;
                if (_startupOverlayVisible)
                {
                    if (App.EnableStartupProbe)
                        RuntimeLog.Info($"[Startup] OverlayPreShown={RuntimeLog.Elapsed.TotalMilliseconds:0}ms");
                    ShowStartupWindow();
                    StartStartupOverlayTimeout();
                    TryFinishStartupOverlay();
                    return;
                }
                BeginStartupOverlay();
            }
            catch (Exception ex) { RuntimeLog.Error(ex, "启动遮罩初始化失败"); }
        }

        /// <summary>
        /// 3.82.1-Snapshot-4：首帧渲染完成后再显示窗口。
        /// WPF 首帧完成前窗口只能显示背景色（白底空白），这段「白屏」无法用遮罩遮盖 ——
        /// 所以窗口先以 Opacity=0 存在，首帧出来（此时遮罩已可见）再显示。
        /// </summary>
        private void ShowStartupWindow()
        {
            if (!_startupWindowTransparent) return;
            _startupWindowTransparent = false;
            StopStartupTimer(ref _startupWindowFallbackTimer);
            try { this.Opacity = 1; } catch { }
            // 3.82.1-Snapshot-12：最小显示时长从「窗口真正可见」开始算，
            // 否则首帧渲染耗时（约 0.5 秒）会被算进遮罩可见时间，用户实际只看到很短一瞬。
            _startupOverlayShownUtc = DateTime.UtcNow;
        }

        /// <summary>3.82.1-Snapshot-4：开始启动遮罩（内部入口，冒烟用例直接调用）。</summary>
        internal void BeginStartupOverlay()
        {
            if (StartupOverlay == null) return;
            ResetStartupOverlayState();

            // 已经全部就绪（无音乐、无卡池等极快启动）：不显示，避免无意义的一闪
            if (IsStartupReady()) { MarkStartupOverlaySkipped(); return; }

            ShowStartupOverlay();
            StartStartupOverlayTimeout();
        }

        /// <summary>3.82.1-Snapshot-4：8 秒兜底 —— 超时强制淡出并记 WARN，避免界面被锁死。</summary>
        private void StartStartupOverlayTimeout()
        {
            StopStartupTimer(ref _startupOverlayTimeoutTimer);
            _startupOverlayTimeoutTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(StartupOverlayTimeoutMs) };
            _startupOverlayTimeoutTimer.Tick += (s, e) =>
            {
                StopStartupTimer(ref _startupOverlayTimeoutTimer);
                if (!_startupOverlayVisible) return;
                RuntimeLog.Warn($"[Startup] OverlayTimeout=1 main={(_startupMainReady ? 1 : 0)} music={(_startupMusicReady ? 1 : 0)}");
                FadeOutStartupOverlay();
            };
            _startupOverlayTimeoutTimer.Start();
        }

        /// <summary>3.82.1-Snapshot-4：主界面就绪（扫描套用 + 封面首帧，由主界面聚合后通知）。</summary>
        public void NotifyStartupMainReady()
        {
            if (_startupMainReady) return;
            _startupMainReady = true;
            TryFinishStartupOverlay();
        }

        /// <summary>3.82.1-Snapshot-4：背景音乐就绪（含「无需播放音乐」与失败兜底）。</summary>
        public void NotifyStartupMusicReady()
        {
            if (_startupMusicReady) return;
            _startupMusicReady = true;
            if (App.EnableStartupProbe)
                RuntimeLog.Info($"[Startup] MusicReady={RuntimeLog.Elapsed.TotalMilliseconds:0}ms");
            TryFinishStartupOverlay();
        }

        private bool IsStartupReady() => _startupMainReady && _startupMusicReady;

        /// <summary>3.82.1-Snapshot-4：复位显示状态（就绪信号不重置 —— 它们可能早于开始判定到达）。</summary>
        private void ResetStartupOverlayState()
        {
            StopStartupTimer(ref _startupOverlayMinTimer);
            StopStartupTimer(ref _startupOverlayTimeoutTimer);
            StopStartupTimer(ref _startupWindowFallbackTimer);
            _startupOverlayShownUtc = DateTime.MinValue;
            _startupOverlayVisible = false;
            _startupOverlayHiding = false;
            // 复位时窗口必须恢复可见，避免透明窗口留在屏幕上
            if (_startupWindowTransparent) ShowStartupWindow();
            try
            {
                if (StartupOverlay != null)
                {
                    StartupOverlay.BeginAnimation(UIElement.OpacityProperty, null);
                    StartupOverlay.Opacity = 0;
                    StartupOverlay.Visibility = Visibility.Collapsed;
                }
            }
            catch { }
        }

        private static void StopStartupTimer(ref DispatcherTimer timer)
        {
            try { timer?.Stop(); } catch { }
            timer = null;
        }

        /// <summary>3.82.1-Snapshot-4：开始判定时就已全部就绪 —— 遮罩全程不显示。</summary>
        private void MarkStartupOverlaySkipped()
        {
            StopStartupTimer(ref _startupOverlayTimeoutTimer);
            if (App.EnableStartupProbe)
                RuntimeLog.Info($"[Startup] OverlaySkipped=1 main={(_startupMainReady ? 1 : 0)} music={(_startupMusicReady ? 1 : 0)}");
        }

        private void ShowStartupOverlay()
        {
            if (StartupOverlay == null) return;
            _startupOverlayVisible = true;
            _startupOverlayHiding = false;
            _startupOverlayShownUtc = DateTime.UtcNow;

            try
            {
                // 首帧立即不透明遮挡（不做淡入）：此时界面还是构建中的空白，先遮住再说
                StartupOverlay.BeginAnimation(UIElement.OpacityProperty, null);
                StartupOverlay.Opacity = 1;
                StartupOverlay.Visibility = Visibility.Visible;
                if (App.EnableStartupProbe)
                    RuntimeLog.Info($"[Startup] OverlayShown={RuntimeLog.Elapsed.TotalMilliseconds:0}ms");
            }
            catch (Exception ex) { RuntimeLog.Error(ex, "显示启动遮罩失败"); }
        }

        /// <summary>3.82.1-Snapshot-4：两项都就绪后，按「最短停留」再淡出。</summary>
        private void TryFinishStartupOverlay()
        {
            if (!IsStartupReady()) return;
            if (!_startupOverlayVisible || _startupOverlayHiding) return;

            double visibleMs = (DateTime.UtcNow - _startupOverlayShownUtc).TotalMilliseconds;
            double wait = StartupOverlayMinVisibleMs - visibleMs;
            if (wait <= 0) { FadeOutStartupOverlay(); return; }

            StopStartupTimer(ref _startupOverlayMinTimer);
            _startupOverlayMinTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(wait) };
            _startupOverlayMinTimer.Tick += (s, e) =>
            {
                StopStartupTimer(ref _startupOverlayMinTimer);
                FadeOutStartupOverlay();
            };
            _startupOverlayMinTimer.Start();
        }

        /// <summary>3.82.1-Snapshot-4：淡出并隐藏。超时也走这里，只是提前记 WARN。</summary>
        private void FadeOutStartupOverlay()
        {
            if (!_startupOverlayVisible || _startupOverlayHiding) return;
            _startupOverlayHiding = true;

            StopStartupTimer(ref _startupOverlayMinTimer);
            StopStartupTimer(ref _startupOverlayTimeoutTimer);

            double shownMs = (DateTime.UtcNow - _startupOverlayShownUtc).TotalMilliseconds;
            bool minVisibleHit = shownMs >= StartupOverlayMinVisibleMs;
            if (App.EnableStartupProbe)
                RuntimeLog.Info($"[Startup] OverlayHidden={shownMs:0}ms minVisible={(minVisibleHit ? 1 : 0)}");

            void Finish()
            {
                _startupOverlayVisible = false;
                _startupOverlayHiding = false;
                try
                {
                    if (StartupOverlay != null)
                    {
                        StartupOverlay.BeginAnimation(UIElement.OpacityProperty, null);
                        StartupOverlay.Opacity = 0;
                        StartupOverlay.Visibility = Visibility.Collapsed;
                    }
                }
                catch { }
            }

            try
            {
                if (App.IsAnimationDisabled || StartupOverlay == null) { Finish(); return; }
                var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(StartupOverlayFadeOutMs));
                fadeOut.Completed += (s, e) => Finish();
                StartupOverlay.BeginAnimation(UIElement.OpacityProperty, fadeOut);
            }
            catch { Finish(); }
        }

        /// <summary>3.79.0-Snapshot-10：切换语言时显示灰色遮罩（渐入 → 应用语言 → 渐出）。</summary>
        public void ShowLanguageSwitchOverlay(Action apply)
        {
            if (LanguageSwitchOverlay == null)
            {
                try { apply(); } catch (Exception ex) { RuntimeLog.Error(ex, "切换语言失败"); }
                return;
            }
            try
            {
                LanguageSwitchOverlay.Visibility = Visibility.Visible;
                LanguageSwitchOverlay.Opacity = 0;
                if (App.IsAnimationDisabled)
                {
                    LanguageSwitchOverlay.Opacity = 1;
                    try { apply(); } catch (Exception ex) { RuntimeLog.Error(ex, "切换语言失败"); }
                    LanguageSwitchOverlay.Visibility = Visibility.Collapsed;
                    return;
                }

                var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160));
                fadeIn.Completed += (s, e) =>
                {
                    try { apply(); } catch (Exception ex) { RuntimeLog.Error(ex, "切换语言失败"); }
                    var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
                    timer.Tick += (s2, e2) =>
                    {
                        timer.Stop();
                        var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(220));
                        fadeOut.Completed += (s3, e3) => LanguageSwitchOverlay.Visibility = Visibility.Collapsed;
                        LanguageSwitchOverlay.BeginAnimation(UIElement.OpacityProperty, fadeOut);
                    };
                    timer.Start();
                };
                LanguageSwitchOverlay.BeginAnimation(UIElement.OpacityProperty, fadeIn);
            }
            catch
            {
                try { apply(); } catch { }
                LanguageSwitchOverlay.Visibility = Visibility.Collapsed;
            }
        }

        /// <summary>3.79.0：切换语言后重建页面缓存并回到当前页面（语言资源由 DynamicResource 自动刷新）。</summary>
        private void OnLanguageChanged()
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    string key = string.IsNullOrEmpty(_currentPageKey) ? "Main" : _currentPageKey;
                    // 3.82.1-Snapshot-2：只重建「已经创建过」的页面；没打开过的页面仍按需创建
                    var existing = _pageCache.Keys.Where(k => k != "Main").ToList();
                    PageHost.Children.Clear();
                    _currentPage = null;
                    BuildPageCache();
                    foreach (var k in existing) GetOrCreatePage(k);
                    Navigate(key, force: true);
                    UpdateWindowTitle();
                }
                catch (Exception ex) { RuntimeLog.Error(ex, "语言切换后重建页面失败"); }
            }), DispatcherPriority.Background);
        }

        private void ApplyScreenAdaptation()
        {
            try
            {
                var wa = SystemParameters.WorkArea;
                double screenW = wa.Width;
                double screenH = wa.Height;

                if (screenW < 320 || screenH < 240)
                {
                    screenW = SystemParameters.PrimaryScreenWidth;
                    screenH = SystemParameters.PrimaryScreenHeight;
                }

                double desiredW = 1000;
                double desiredH = 700;
                double hardMinW = 900;
                double hardMinH = 620;

                // 3.82.2-Snapshot-7：记忆窗口大小 / 自定义窗口尺寸。
                // 开启记忆时优先使用上次关闭记录；尚未记录过或关闭记忆时使用自定义尺寸。
                if (App.WindowSizeMemory
                    && App.WindowSizeLastWidth >= hardMinW && App.WindowSizeLastHeight >= hardMinH)
                {
                    desiredW = App.WindowSizeLastWidth;
                    desiredH = App.WindowSizeLastHeight;
                }
                else if (App.WindowSizeCustomWidth >= hardMinW && App.WindowSizeCustomHeight >= hardMinH)
                {
                    desiredW = App.WindowSizeCustomWidth;
                    desiredH = App.WindowSizeCustomHeight;
                }

                desiredW = Math.Max(hardMinW, desiredW);
                desiredH = Math.Max(hardMinH, desiredH);

                // 3.82.2-Snapshot-10：取消窗口尺寸上限（不再按屏幕 92% 收窄）；
                // 过大尺寸在选项页应用前会先警告。
                double initW = desiredW;
                double initH = desiredH;

                double minW = Math.Min(initW, hardMinW);
                double minH = Math.Min(initH, hardMinH);

                this.WindowStartupLocation = WindowStartupLocation.Manual;
                this.Width = initW;
                this.Height = initH;
                this.MinWidth = minW;
                this.MinHeight = minH;

                this.Left = wa.Left + Math.Max(0, (screenW - initW) / 2);
                this.Top = wa.Top + Math.Max(0, (screenH - initH) / 2);

                // 3.82.2-Snapshot-9：记忆窗口大小时一并恢复最大化状态。
                if (App.WindowSizeMemory && App.WindowSizeLastMaximized)
                {
                    this.WindowState = WindowState.Maximized;
                    _lastNonMinimizedWindowState = WindowState.Maximized;
                }
            }
            catch
            {
                this.Width = 1000;
                this.Height = 700;
                this.MinWidth = 900;
                this.MinHeight = 620;
            }
        }

        /// <summary>
        /// 3.82.2-Snapshot-7：按「选项 → 常规 → 外观 → 窗口尺寸」立即调整当前窗口尺寸。
        /// 只改尺寸、不改位置。
        /// 3.82.2-Snapshot-10：取消尺寸上限；只保证不小于窗口最小尺寸。
        /// </summary>
        public void ApplyWindowSize(double width, double height)
        {
            try
            {
                const double hardMinW = 900;
                const double hardMinH = 620;

                double w = Math.Max(hardMinW, width);
                double h = Math.Max(hardMinH, height);
                if (double.IsNaN(w) || double.IsInfinity(w)) w = hardMinW;
                if (double.IsNaN(h) || double.IsInfinity(h)) h = hardMinH;

                if (WindowState != WindowState.Normal) WindowState = WindowState.Normal;
                Width = w;
                Height = h;
            }
            catch { }
        }

        /// <summary>3.82.2-Snapshot-7：关闭时记录正常状态的窗口尺寸，供下次启动恢复。</summary>
        private void CaptureWindowSizeForRestore()
        {
            if (!App.WindowSizeMemory) return;
            try
            {
                Rect bounds = RestoreBounds;
                double w = bounds.IsEmpty || bounds.Width <= 0 ? Width : bounds.Width;
                double h = bounds.IsEmpty || bounds.Height <= 0 ? Height : bounds.Height;
                if (double.IsNaN(w) || double.IsNaN(h) || double.IsInfinity(w) || double.IsInfinity(h)) return;
                if (w < 100 || h < 100) return;
                App.WindowSizeLastWidth = Math.Round(w);
                App.WindowSizeLastHeight = Math.Round(h);
                // 3.82.2-Snapshot-9：关闭时记住是否最大化；最小化时使用进入最小化前的状态。
                App.WindowSizeLastMaximized = _lastNonMinimizedWindowState == WindowState.Maximized;
            }
            catch { }
        }

        private void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            App.LoadSettings();

            // 启动时读取卡池/资源目录失败：统一提示一次（不自动创建目录）
            var startupErrors = App.StartupErrors.ToList();
            if (startupErrors.Count > 0 && !_startupErrorShown)
            {
                _startupErrorShown = true;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        CustomMessageBox.Show(this,
                            LocalizationService.Get("Main.Startup.ReadError") + "\n\n" + string.Join("\n\n", startupErrors),
                            LocalizationService.Get("Main.Startup.ReadFailedTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                    catch { }
                }), DispatcherPriority.ApplicationIdle);
            }

            try { ThemeManager.ApplyWindowChrome(this); } catch { }

            try { _musicPlayer.Volume = App.MusicVolume; } catch { }

            // 首次运行 → 先进欢迎页（无顶栏、无导航）；之后启动直接进主界面
            // 冒烟测试进程直接进主界面，避免所有用例都从欢迎页开始
            // 3.82.1-Snapshot-4：主界面在首帧之后再加载 —— 启动遮罩要先渲染出来，
            // 否则窗口 Show 后 UI 线程被主界面构建占满，首帧拖到近 1 秒，用户先看到白底空白窗口。
            bool showWelcome = App.ShowWelcome && !App.IsSmokeTest;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    Navigate(showWelcome ? "Welcome" : "Main", force: true);
                    UpdateMusicMuteState();
                }
                catch (Exception ex) { RuntimeLog.Error(ex, "主界面加载失败"); }
            }), DispatcherPriority.Background);

            try { UpdateBackgroundMusic(App.LastMusicPath, App.IsMusicEnabled, App.MusicVolume, App.IsMuted); } catch { }

            Dispatcher.BeginInvoke(new Action(() =>
            {
                try { UpdateBackgroundMusic(App.LastMusicPath, App.IsMusicEnabled, App.MusicVolume, App.IsMuted); }
                catch { }
            }), DispatcherPriority.ApplicationIdle);

            Dispatcher.BeginInvoke(new Action(() =>
            {
                try { AdaptDrawCountPanelToWindow(); } catch { }
            }), DispatcherPriority.Loaded);

            Dispatcher.BeginInvoke(new Action(() =>
            {
                try { ShowLolLaunchNotice(); } catch { }
            }), DispatcherPriority.Loaded);

            Dispatcher.BeginInvoke(new Action(() =>
            {
                try { PromptNewLanguageFiles(); } catch (Exception ex) { RuntimeLog.Error(ex, "检查新语言文件失败"); }
            }), DispatcherPriority.ApplicationIdle);
        }

        private bool _languagePromptShown;

        /// <summary>3.79.0：启动时发现资源目录里有此前未询问过的 .lang 文件，逐个询问是否加入语言列表（不切换语言）。</summary>
        private void PromptNewLanguageFiles()
        {
            if (App.IsSmokeTest || _languagePromptShown) return;
            _languagePromptShown = true;
            var files = LocalizationService.DiscoverNewFiles();
            foreach (var info in files)
            {
                string fileName = System.IO.Path.GetFileName(info.FilePath ?? "");
                string langName = string.IsNullOrWhiteSpace(info.Name) ? fileName : info.Name;
                var result = CustomMessageBox.Show(this,
                    LocalizationService.Format("Options.Language.DiscoveredBody", fileName, langName),
                    LocalizationService.Get("Options.Language.DiscoveredTitle"),
                    MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (result == MessageBoxResult.Yes) LocalizationService.AcceptDiscovered(info);
                else LocalizationService.DismissDiscovered(info);
            }
        }

        /// <summary>4 月 1 日启动时弹一次可点气泡；点它跳到选项页对应卡片。</summary>
        private void ShowLolLaunchNotice()
        {
            if (App.IsSmokeTest) return;
            if (!LolChallenge.TryTakeLaunchNotice()) return;

            ToastNotification.ShowInfo(this, LolChallenge.NoticeText, 10000, () =>
            {
                LolChallenge.RequestOpenOptionsCard();
                Navigate("Options", force: true);
            });
        }

        private void MainWindow_Closed(object sender, EventArgs e)
        {
            try { FloatingOverlay.CloseAll(); } catch { }
            UnsubscribePanelAnim();

            MessageBus.Unsubscribe<AppMessages.NavigateTo>(OnNavigateRequested);
            MessageBus.Unsubscribe<AppMessages.NavigateBack>(OnNavigateBackRequested);
            MessageBus.Unsubscribe<AppMessages.MusicSettingsChanged>(OnMusicSettingsChanged);
            MessageBus.Unsubscribe<AppMessages.DrawResultPageContinueDraw>(OnDrawResultPageContinueDraw);
            MessageBus.Unsubscribe<AppMessages.OpenCoverEditor>(OnOpenCoverEditorRequested);
            MessageBus.Unsubscribe<AppMessages.OpenDrawAnimation>(OnOpenDrawAnimationRequested);
            MessageBus.Unsubscribe<AppMessages.OpenDrawResultPage>(OnOpenDrawResultPageRequested);
            MessageBus.Unsubscribe<AppMessages.OpenPoolEditor>(OnOpenPoolEditorRequested);
            MessageBus.Unsubscribe<AppMessages.OpenAdvancedGacha>(OnOpenAdvancedGachaRequested);
            MessageBus.Unsubscribe<AppMessages.OpenPersonalization>(OnOpenPersonalizationRequested);

            if (Application.Current != null)
            {
                Application.Current.Activated -= App_Activated;
                Application.Current.Deactivated -= App_Deactivated;
            }

            foreach (var page in _pageCache.Values)
            {
                if (page is IDisposable d) { try { d.Dispose(); } catch { } }
            }

            try { _musicPlayer.Stop(); } catch { }
            try { _musicPlayer.Close(); } catch { }
            // 3.82.2-Snapshot-7：关闭时记录窗口尺寸（开启「记忆窗口大小」时）。
            try { CaptureWindowSizeForRestore(); } catch { }
            try { App.SaveSettings(); } catch { }
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            // ★ 抽取 / 渲染结果 / 生成长图期间禁止关闭程序：
            //   这些操作在 UI 线程上分块跑，中途关窗会留下半成品文件或让渲染卡死。
            try
            {
                if (AppBusy.IsBusy)
                {
                    e.Cancel = true;
                    RuntimeLog.Info("正在处理中，已拦截关闭窗口：" + AppBusy.CurrentReasons);
                    try
                    {
                        ToastNotification.ShowWarning(this, LocalizationService.Get("Main.BusyHint"));
                    }
                    catch { }
                    return;
                }
            }
            catch { }

            if (_drawCountTcs != null)
            {
                UnsubscribePanelAnim();
                var tcs = _drawCountTcs;
                _drawCountTcs = null;
                DrawCountOverlay.Visibility = Visibility.Collapsed;
                SetDrawCountBusy(false);
                RestoreHiddenButtonHost();
                tcs.TrySetResult(null);
            }

            var currentPage = _currentPage;
            if (currentPage is IConfirmLeave confirm)
            {
                if (confirm.CanLeave())
                {
                    // 3.82.2-Snapshot-7：此时窗口仍存在，记录正常尺寸最可靠。
                    try { CaptureWindowSizeForRestore(); } catch { }
                    base.OnClosing(e);
                    return;
                }
                e.Cancel = true;
                return;
            }
            try { CaptureWindowSizeForRestore(); } catch { }
            base.OnClosing(e);
        }

        private void App_Activated(object sender, EventArgs e)
        {
            _isAppActive = true;
            // 3.76.10：实验性功能开启时，封面音频跟随窗口焦点
            if (App.ExperimentalCoverAudio) { try { CoverAudioRelay.SetWindowActive(true); } catch { } }
            UpdateMusicMuteState();
            // 3.34：窗口获得 / 失去焦点都不再暂停主界面封面（视频 / GIF），只影响背景音乐。
        }

        private void App_Deactivated(object sender, EventArgs e)
        {
            _isAppActive = false;
            if (App.ExperimentalCoverAudio) { try { CoverAudioRelay.SetWindowActive(false); } catch { } }
            UpdateMusicMuteState();
        }

        // ================================================================
        // ★ CompositionTarget.Rendering 动画引擎
        // ================================================================

        private void SubscribePanelAnim()
        {
            if (_panelAnimSubscribed) return;
            _panelAnimSubscribed = true;
            CompositionTarget.Rendering += OnPanelRendering;
        }

        private void UnsubscribePanelAnim()
        {
            if (!_panelAnimSubscribed) return;
            _panelAnimSubscribed = false;
            CompositionTarget.Rendering -= OnPanelRendering;
            _panelAnimClock?.Stop();
        }

        private void OnPanelRendering(object sender, EventArgs e)
        {
            if (_panelAnimState == PanelAnimState.Idle) return;
            if (_panelAnimClock == null) return;

            double elapsedMs = _panelAnimClock.Elapsed.TotalMilliseconds;
            double t = Math.Min(1.0, elapsedMs / _panelAnimDurationMs);

            // 手写缓动曲线，避免每次 new EasingFunction 的对象开销
            double eased = _panelAnimState == PanelAnimState.Showing
                ? EaseOutCubic(t)
                : EaseInCubic(t);

            // 直接写渲染层属性：不触发 Measure/Arrange
            DrawCountPanelTransform.Y = _panelAnimStartY + (_panelAnimTargetY - _panelAnimStartY) * eased;
            DrawCountPanelAnimator.Opacity = _panelAnimStartOpacity + (_panelAnimTargetOpacity - _panelAnimStartOpacity) * eased;

            if (t >= 1.0)
            {
                var completed = _panelAnimCompleted;
                _panelAnimCompleted = null;
                _panelAnimState = PanelAnimState.Idle;
                _panelAnimClock.Stop();
                UnsubscribePanelAnim();

                DrawCountPanelTransform.Y = _panelAnimTargetY;
                DrawCountPanelAnimator.Opacity = _panelAnimTargetOpacity;

                completed?.Invoke();
            }
        }

        private static double EaseOutCubic(double t) => 1.0 - Math.Pow(1.0 - t, 3.0);
        private static double EaseInCubic(double t) => t * t * t;

        private void StartPanelAnimation(
            double fromY, double toY,
            double fromOpacity, double toOpacity,
            double durationMs,
            PanelAnimState state,
            Action onCompleted)
        {
            // 中断旧动画
            UnsubscribePanelAnim();

            _panelAnimState = state;
            _panelAnimStartY = fromY;
            _panelAnimTargetY = toY;
            _panelAnimStartOpacity = fromOpacity;
            _panelAnimTargetOpacity = toOpacity;
            _panelAnimDurationMs = Math.Max(1, durationMs);
            _panelAnimCompleted = onCompleted;

            DrawCountPanelTransform.Y = fromY;
            DrawCountPanelAnimator.Opacity = fromOpacity;

            _panelAnimClock = Stopwatch.StartNew();
            SubscribePanelAnim();
        }

        // ================================================================
        // ★ 抽取次数浮动面板：显示 / 隐藏
        // ================================================================

        public Task<int?> ShowDrawCountPanelAsync(int defaultCount = 10, int maxCount = 9999)
        {
            SetDrawCountBusy(false);
            if (_drawCountTcs != null) return _drawCountTcs.Task;

            _drawCountMax = maxCount > 0 ? maxCount : 9999;
            _drawCountTcs = new TaskCompletionSource<int?>();

            if (defaultCount <= 0) defaultCount = 1;
            if (defaultCount > _drawCountMax) defaultCount = _drawCountMax;
            TxtDrawCountInput.Text = defaultCount.ToString();

            AdaptDrawCountPanelToWindow();
            HideCurrentPageDrawButtons();

            DrawCountOverlay.Visibility = Visibility.Visible;


            // 先把面板排版好再启动动画，避免首帧掉帧
            DrawCountOverlay.UpdateLayout();

            if (App.IsAnimationDisabled)
            {
                DrawCountPanelTransform.Y = 0;
                DrawCountPanelAnimator.Opacity = 1;
            }
            else
            {
                StartPanelAnimation(
                    PanelShowFromY, 0,
                    0, 1,
                    PanelShowDurationMs,
                    PanelAnimState.Showing,
                    null);
            }

            Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    TxtDrawCountInput.Focus();
                    TxtDrawCountInput.CaretIndex = TxtDrawCountInput.Text.Length;
                }
                catch { }
            }), DispatcherPriority.Input);

            return _drawCountTcs.Task;
        }

        /// <summary>
        /// 面板尺寸自适应屏幕工作区：
        ///   · 宽度 = min(720, max(400, workAreaW * 0.40))
        ///   · 高度 = min(560, max(360, workAreaH * 0.55))
        /// 由于 Viewbox 是 DownOnly，实际尺寸只会小于等于设计稿 420，不会放大。
        /// </summary>
        private void AdaptDrawCountPanelToWindow()
        {
            try
            {
                var wa = SystemParameters.WorkArea;
                double screenW = wa.Width;
                double screenH = wa.Height;

                if (screenW < 320) screenW = SystemParameters.PrimaryScreenWidth;
                if (screenH < 240) screenH = SystemParameters.PrimaryScreenHeight;

                double maxW = Math.Max(400, Math.Min(720, screenW * 0.40));
                double maxH = Math.Max(360, Math.Min(560, screenH * 0.55));

                DrawCountPanelAnimator.MaxWidth = maxW;
                DrawCountPanelAnimator.MaxHeight = maxH;
            }
            catch { }
        }

        private void CloseDrawCountPanel(int? result, bool restoreButtons)
        {
            if (_drawCountTcs == null) return;

            var tcs = _drawCountTcs;
            _drawCountTcs = null;

            Action afterHide = () =>
            {
                DrawCountOverlay.Visibility = Visibility.Collapsed;
                DrawCountPanelTransform.Y = PanelHideToY;
                DrawCountPanelAnimator.Opacity = 0;

                if (restoreButtons)
                {
                    RestoreHiddenButtonHost();
                }
                else
                {
                    _hiddenButtonHost = null;
                }

                tcs.TrySetResult(result);
            };

            if (App.IsAnimationDisabled)
            {
                afterHide();
                return;
            }

            // 取消时立刻恢复按钮（与面板淡出并行），避免面板关完才出现按钮的停顿
            if (restoreButtons)
            {
                RestoreHiddenButtonHost();
            }
            else
            {
                _hiddenButtonHost = null;
            }

            double startY = DrawCountPanelTransform.Y;
            double startOpacity = DrawCountPanelAnimator.Opacity;
            if (startOpacity <= 0) startOpacity = 1;

            StartPanelAnimation(
                startY, PanelHideToY,
                startOpacity, 0,
                PanelHideDurationMs,
                PanelAnimState.Hiding,
                afterHide);
        }

        // ================================================================
        // ★ 按钮显隐
        // ================================================================
        private void HideCurrentPageDrawButtons()
        {
            try
            {
                if (_currentPage is IDrawButtonsHost host)
                {
                    host.SetDrawButtonsVisibleInstant(false);
                    _hiddenButtonHost = host;
                }
            }
            catch { }
        }

        private void RestoreHiddenButtonHost()
        {
            try
            {
                if (_hiddenButtonHost != null)
                {
                    _hiddenButtonHost.SetDrawButtonsVisible(true);
                    _hiddenButtonHost = null;
                }
            }
            catch { }
        }

        private void DrawCountNumBtn_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag != null)
            {
                TxtDrawCountInput.Text = btn.Tag.ToString();
                TxtDrawCountInput.Focus();
                TxtDrawCountInput.CaretIndex = TxtDrawCountInput.Text.Length;
            }
        }

        // ================================================================
        // 「开始抽取」按钮：点阵加载动画 + 禁用按钮
        // ================================================================
        private void SetDrawCountBusy(bool busy)
        {
            try
            {
                if (BtnDrawCountConfirm != null) BtnDrawCountConfirm.IsEnabled = !busy;
                if (BtnDrawCountCancel != null) BtnDrawCountCancel.IsEnabled = !busy;

                if (TxtStartIcon != null) TxtStartIcon.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;

                if (StartSpinner != null)
                {
                    StartSpinner.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
                    StartSpinner.SetColor(ThemeManager.GetBrush("Fg_333333"));

                    // 状态类动画：即使「禁用动画」开启也要转，否则看起来像卡住了
                    if (busy) StartSpinner.Start();
                    else StartSpinner.Stop();
                }
            }
            catch { }
        }

        private void DrawCountCancel_Click(object sender, RoutedEventArgs e)
        {
            CloseDrawCountPanel(null, restoreButtons: true);
        }

        /// <summary>显示「正在抽取」遮罩（大量抽取时避免界面像未响应）。</summary>
        public void ShowDrawBusy(string? text = null)
        {
            try
            {
                text ??= LocalizationService.Get("Main.Draw.Busy");
                AppBusy.Enter("draw");
                if (TxtDrawBusy != null) TxtDrawBusy.Text = text;
                if (DrawBusyOverlay != null) DrawBusyOverlay.Visibility = Visibility.Visible;
                if (DrawBusySpinner != null)
                {

                    // 状态类动画：禁用动画时也照常旋转
                    DrawBusySpinner.Start();
                }
            }
            catch { }
        }

        /// <summary>隐藏「正在抽取」遮罩。</summary>
        public void HideDrawBusy()
        {
            try
            {
                AppBusy.Exit("draw");
                if (DrawBusySpinner != null) DrawBusySpinner.Stop();
                if (DrawBusyOverlay != null) DrawBusyOverlay.Visibility = Visibility.Collapsed;
            }
            catch { }
        }

        // ================================================================
        // 「生成长图」进度遮罩
        // ★ 必须挂在窗口根 Grid（跨两行）：放在页面里会被 PageHost 裁掉顶部导航栏，
        //   卡片也只会相对内容区居中，看起来偏下。
        // ================================================================
        // ================================================================
        /// <summary>显示「正在生成长图」遮罩（覆盖整个窗口，卡片居中）。</summary>
        public void ShowShareBusy(string? text = null)
        {
            try
            {
                text ??= LocalizationService.Get("Main.Busy.Sharing");
                if (TxtShareBusy != null) TxtShareBusy.Text = text;
                if (ShareBusyBar != null) ShareBusyBar.Value = 0;
                if (TxtShareBusyPercent != null) TxtShareBusyPercent.Text = "0%";

                if (ShareBusyOverlay == null) return;

                AppBusy.Enter("share");
                ShareBusyOverlay.BeginAnimation(UIElement.OpacityProperty, null);
                ShareBusyOverlay.Opacity = App.IsAnimationDisabled ? 1 : 0;
                ShareBusyOverlay.Visibility = Visibility.Visible;

                if (!App.IsAnimationDisabled)
                {
                    ShareBusyOverlay.BeginAnimation(UIElement.OpacityProperty,
                        new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140))
                        {
                            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                        });
                }
            }
            catch { }
        }

        /// <summary>更新「正在生成长图」的进度（0~100）。</summary>
        public void UpdateShareBusy(double percent)
        {
            try
            {
                double value = Math.Max(0, Math.Min(100, percent));
                if (ShareBusyBar != null) ShareBusyBar.Value = value;
                if (TxtShareBusyPercent != null) TxtShareBusyPercent.Text = $"{value:0}%";
            }
            catch { }
        }

        /// <summary>隐藏「正在生成长图」遮罩。</summary>
        public void HideShareBusy()
        {
            try
            {
                if (ShareBusyOverlay == null) return;
                AppBusy.Exit("share");
                ShareBusyOverlay.BeginAnimation(UIElement.OpacityProperty, null);
                ShareBusyOverlay.Visibility = Visibility.Collapsed;
            }
            catch { }
        }

        private void DrawCountConfirm_Click(object sender, RoutedEventArgs e)
        {
            string input = (TxtDrawCountInput.Text ?? "").Trim();
            if (int.TryParse(input, out int count) && count > 0 && count <= _drawCountMax)
            {
                SetDrawCountBusy(true);
                CloseDrawCountPanel(count, restoreButtons: false);
            }
            else
            {
                CustomMessageBox.Show(this,
                    LocalizationService.Format("Main.InvalidDrawCountFormat", _drawCountMax),
                    LocalizationService.Get("Main.Common.Hint"), MessageBoxButton.OK, MessageBoxImage.Warning);
                TxtDrawCountInput.Focus();
                TxtDrawCountInput.CaretIndex = TxtDrawCountInput.Text.Length;
            }
        }

        // ================================================================
        // 抽取继续
        // ================================================================
        private async void OnDrawResultPageContinueDraw(AppMessages.DrawResultPageContinueDraw msg)
        {
            if (msg == null) return;
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => OnDrawResultPageContinueDraw(msg)));
                return;
            }

            var session = DrawSession.Current;
            if (session == null || session.Pool == null || session.Pool.Items.Count == 0)
            {
                BtnHome_Click(this, new RoutedEventArgs());
                return;
            }

            int count = msg.DrawCount <= 0 ? 1 : msg.DrawCount;

            // 3.81.2-Snapshot-3：上限随无上限开关与历史记录状态变化
            int drawLimit = DrawFlowHelper.GetDrawCountLimit();
            if (count > drawLimit)
            {
                CustomMessageBox.Show(this,
                    LocalizationService.Format("Main.InvalidDrawCountFormat", drawLimit),
                    LocalizationService.Get("Main.Common.Hint"), MessageBoxButton.OK, MessageBoxImage.Warning);
                if (_pageCache.TryGetValue("DrawResultPage", out var resultPageObj)
                    && resultPageObj is DrawResultPage_UC resultPage)
                    resultPage.SetDrawButtonsVisible(true);
                return;
            }

            var drawTimer = System.Diagnostics.Stopwatch.StartNew();

            // ★与主页一致——超大数据量且关闭不重复抽取的普通卡池走独立批量路径
            // ★高级抽卡规则卡池仍走 PerformDraw，保留保底/状态机；3.81.2-Snapshot-2 起也允许 > 9999 次
            bool advancedRules = session.Engine.HasActiveGachaStrategy(session.Pool.Dir);
            bool unlimitedPath = App.UnlimitedDrawCount && !advancedRules && count > 9999 && session.NoRepeat == false;
            bool hugeDraw = App.UnlimitedDrawCount && count > 9999;
            if (hugeDraw) session.UseAnimation = false;

            RuntimeLog.Info($"继续抽取开始：卡池={session.Pool.UniqueName}，条目={session.Pool.ItemCount}，次数={count}，不重复={session.NoRepeat}，动画={session.UseAnimation}，展示模式={session.DisplayMode}");
            // 计算放后台；遮罩只在 ≥500 次时显示，避免少量抽取时闪一下
            bool heavyWork = count >= UiThresholds.BackgroundWorkMinCount;
            bool showBusy = count >= UiThresholds.LoadingOverlayMinCount;
            List<DrawResultData> results;
            try
            {
                if (unlimitedPath)
                {
                    ShowDrawBusy(LocalizationService.Get("Main.Draw.Busy"));
                    await Dispatcher.Yield(DispatcherPriority.Background);
                    results = await Task.Run(() => session.PerformDrawUnlimited(count));
                }
                else if (heavyWork)
                {
                    if (showBusy) ShowDrawBusy(LocalizationService.Get("Main.Draw.Busy"));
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
                // ★ async void 里 throw 会变成未处理异常，改为提示后返回
                RuntimeLog.Error(ex, $"继续抽取失败：卡池={session.Pool.UniqueName}，次数={count}");
                CustomMessageBox.Show(this,
                    LocalizationService.Format("Main.ContinueDrawFailedFormat", ex.Message),
                    LocalizationService.Get("Main.DrawFailedTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            finally
            {
                if (showBusy) HideDrawBusy();
            }

            RuntimeLog.Info($"继续抽取完成：结果={results.Count}，耗时={drawTimer.ElapsedMilliseconds}ms");
            if (results.Count == 0) return;

            session.LastDrawCount = count;
            session.RefreshDisplayMode();

            bool isOnAnimation = string.Equals(_currentPageKey, "DrawAnimation", StringComparison.OrdinalIgnoreCase);
            bool isOnResult = string.Equals(_currentPageKey, "DrawResultPage", StringComparison.OrdinalIgnoreCase);

            if (session.UseAnimation)
            {
                MessageBus.Publish(new AppMessages.OpenDrawAnimation(
                    results, session.Pool.Dir, count, session.Pers,
                    session.Highlight, session.DisplayMode, count == 1));
                if (!isOnAnimation) Navigate("DrawAnimation");
            }
            else
            {
                MessageBus.Publish(new AppMessages.OpenDrawResultPage(
                    results, session.Pool.Dir, count, session.Pers,
                    session.Highlight, session.DisplayMode,
                    unlimitedPath ? session.TotalDrawn : 0, App.IsHistoryDisabled));
                if (!isOnResult) Navigate("DrawResultPage");
            }
        }

        // ================================================================
        // 键盘
        // ================================================================
        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            // ★ 抽取 / 渲染 / 生成长图期间，键盘快捷键一律不处理（尤其 Esc 不能退回主页）
            if (AppBusy.IsBusy)
            {
                e.Handled = true;
                return;
            }

            // ★ 浮动界面打开时，按键交给 FloatingOverlay 处理，避免穿透到页面逻辑
            if (FloatingOverlay.IsOpen) return;

            if (DrawCountOverlay.Visibility == Visibility.Visible)
            {
                if (e.Key == Key.Escape)
                {
                    CloseDrawCountPanel(null, restoreButtons: true);
                    e.Handled = true;
                    return;
                }
                if (e.Key == Key.Enter)
                {
                    DrawCountConfirm_Click(this, new RoutedEventArgs());
                    e.Handled = true;
                    return;
                }
                return;
            }

            if (e.Key == Key.F12)
            {
                // ★ 任意界面都可以用 F12 临时显示 / 隐藏已隐藏的功能
                HandleF12();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Escape)
            {
                if (IsEditingInDataGrid()) return;
                if (_currentPage is IHandleEscape handler)
                {
                    if (handler.TryHandleEscape()) { e.Handled = true; return; }
                }
                HandleEscapeKey();
                e.Handled = true;
                return;
            }

            if (_currentPageKey == "Main")
            {
                if (_currentPage is MainPage_UC mainPage)
                {
                    // 3.81：Ctrl+F 聚焦卡池搜索框并全选
                    if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
                    {
                        if (mainPage.FocusPoolSearch()) { e.Handled = true; return; }
                    }

                    // 3.81：焦点在输入框里时，↑ / ↓ 只移动光标，绝不能把卡池切走
                    if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase)
                        return;

                    if (e.Key == Key.Up) { mainPage.SelectPrevPool(); e.Handled = true; return; }
                    if (e.Key == Key.Down) { mainPage.SelectNextPool(); e.Handled = true; return; }
                }
            }

            if (_currentPageKey == "History")
            {
                if (_currentPage is HistoryPage_UC historyPage)
                {
                    // 页码输入框获得焦点时，左右键交给文本框处理，不翻页
                    bool textBoxFocused = Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase;
                    if (!textBoxFocused && e.Key == Key.Left) { historyPage.GoToPrevPage(); e.Handled = true; return; }
                    if (!textBoxFocused && e.Key == Key.Right) { historyPage.GoToNextPage(); e.Handled = true; return; }
                }
            }

            if (_currentPageKey != "Options") { _cheatIndex = 0; return; }

            var optionsPage = _currentPage as OptionsPage_UC;
            if (optionsPage == null || !optionsPage.IsAboutVisible) { _cheatIndex = 0; return; }

            if (e.Key == _cheatCode[_cheatIndex])
            {
                _cheatIndex++;
                if (_cheatIndex == _cheatCode.Count)
                {
                    _cheatIndex = 0;
                    optionsPage.TriggerEasterEggExternal();
                }
            }
            else
            {
                _cheatIndex = 0;
                if (e.Key == _cheatCode[0]) _cheatIndex = 1;
            }
        }

        private void HandleF12()
        {
            if (!App.HasAnyHiddenOption) return;

            App.IsHiddenRevealed = !App.IsHiddenRevealed;

            // 先刷新界面，再给出提示，这样点掉提示时已经能看到变化
            MessageBus.Publish(new AppMessages.UiOptionsChanged());

            try
            {
                CustomMessageBox.Show(this,
                    App.IsHiddenRevealed
                        ? LocalizationService.Get("Main.F12.Revealed")
                        : LocalizationService.Get("Main.F12.Hidden"),
                    LocalizationService.Get("Main.F12.Title"),
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch { }
        }

        private static bool IsEditingInDataGrid()
        {
            try
            {
                var focused = Keyboard.FocusedElement as DependencyObject;
                while (focused != null)
                {
                    if (focused is DataGridCell cell) return cell.IsEditing;
                    if (focused is DataGrid) return false;
                    focused = (focused is Visual || focused is System.Windows.Media.Media3D.Visual3D)
                        ? VisualTreeHelper.GetParent(focused)
                        : LogicalTreeHelper.GetParent(focused);
                }
            }
            catch { }
            return false;
        }

        private void HandleEscapeKey()
        {
            if (_currentPageKey == "Main")
            {
                var r = CustomMessageBox.ShowCustom(this, LocalizationService.Get("Main.Exit.Confirm"), LocalizationService.Get("Main.Exit.Title"),
                    LocalizationService.Get("Main.Exit.Yes"), "\uF3B1", LocalizationService.Get("Main.Common.Cancel"), "\uE711", MessageBoxImage.Question);
                if (r == MessageBoxResult.Yes) this.Close();
                return;
            }
            BtnBack_Click(this, new RoutedEventArgs());
        }

        // ================================================================
        // 导航
        // ================================================================
        private void OnNavigateRequested(AppMessages.NavigateTo msg)
        {
            if (msg == null || string.IsNullOrEmpty(msg.PageKey)) return;
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => Navigate(msg.PageKey)));
                return;
            }
            Navigate(msg.PageKey);
        }

        private void OnNavigateBackRequested(AppMessages.NavigateBack msg)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => BtnBack_Click(this, new RoutedEventArgs())));
                return;
            }
            BtnBack_Click(this, new RoutedEventArgs());
        }

        private static PageEnterSource GetEnterSource(string fromKey)
        {
            if (fromKey == "Main") return PageEnterSource.Main;
            if (fromKey == "Options") return PageEnterSource.Options;
            return PageEnterSource.Other;
        }

        private void Navigate(string key, bool force = false)
        {
            if (string.IsNullOrEmpty(key)) return;
            // 3.82.1-Snapshot-2：页面懒加载 —— 首次导航时才创建
            var page = GetOrCreatePage(key);
            if (page == null) return;

            if (!string.Equals(_currentPageKey, key, StringComparison.Ordinal))
                RuntimeLog.Info($"页面导航：{_currentPageKey} -> {key}");

            if (_isSwitching)
            {
                _pendingNavKey = key;
                _pendingIsBack = _isGoingBack;
                return;
            }

            var oldPage = _currentPage;
            string fromKey = _currentPageKey;

            if (!force && oldPage == page)
            {
                MessageBus.Publish(new AppMessages.PageActivated(key));
                return;
            }

            if (!_skipLeaveCheck && oldPage != null && oldPage is IConfirmLeave confirm)
            {
                if (!confirm.CanLeave()) return;
            }

            bool isFromTransient = _transientPages.Contains(_currentPageKey);
            bool isToTransient = _transientPages.Contains(key);

            if (isToTransient && oldPage != null && _currentPageKey != key)
            {
                if (_drawFlowPages.Contains(key)) _parentPageCache[key] = "Main";
                else _parentPageCache[key] = _currentPageKey;
            }

            bool isBackward = _isGoingBack;

            if (!_isGoingBack && !isFromTransient && !isToTransient && oldPage != null && _currentPageKey != key)
            {
                if (_navStack.Count > 0 && _navStack.Peek() == key)
                {
                    _navStack.Pop();
                    isBackward = true;
                }
                else if (_navStack.Count == 0 || _navStack.Peek() != _currentPageKey)
                {
                    _navStack.Push(_currentPageKey);
                }
            }

            NavigationContext.CurrentSource = GetEnterSource(fromKey);
            _currentPageKey = key;
            UpdateWindowTitle();

            bool isFullscreenPage = (key == "Main") || (key == "DrawResultPage") || (key == "DrawAnimation")
                                    || (key == "Welcome");
            bool needShowTopBar = !isFullscreenPage && (TopBar.Visibility != Visibility.Visible);
            bool needHideTopBar = isFullscreenPage && (TopBar.Visibility == Visibility.Visible);

            if (key != "Main") TxtPageTitle.Text = GetPageTitle(key);

            SwitchPage(page, needShowTopBar, needHideTopBar, isBackward, () =>
            {
                if (key == "Main")
                {
                    RestoreMainPageDrawButtons();
                }
                UpdateCoverAudioForPage(key);
                MessageBus.Publish(new AppMessages.PageActivated(key));
            });
        }

        private void RestoreMainPageDrawButtons()
        {
            try
            {
                if (_pageCache.TryGetValue("Main", out var page) && page is MainPage_UC mp)
                {
                    mp.SetDrawButtonsVisible(true);
                }
            }
            catch { }
        }

        /// <summary>实验性功能开启时，封面音频跟着「对应卡池」走进这些页面。</summary>
        private static readonly string[] CoverAudioPages =
            { "History", "GachaReport", "DrawResultPage", "DrawAnimation" };

        private void UpdateCoverAudioForPage(string key)
        {
            try
            {
                // 实验性功能关闭 / 视频封面音频关闭：一律停止，回到旧行为
                if (!App.ExperimentalCoverAudio || !App.CoverVideoAudio)
                {
                    CoverAudioRelay.Stop();
                    return;
                }

                bool play = false;
                foreach (var k in CoverAudioPages)
                {
                    if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase)) { play = true; break; }
                }

                if (play)
                    CoverAudioRelay.PlayForPool(App.LastSelectedPoolDir ?? "");
                else if (!string.Equals(key, "Main", StringComparison.OrdinalIgnoreCase))
                    CoverAudioRelay.Stop(); // 主页自己会维护封面音频
            }
            catch { }
        }

        private void SwitchPage(UserControl newPage, bool needShowTopBar, bool needHideTopBar,
                                bool isBackward, Action onComplete)
        {
            var oldPage = _currentPage;
            // 3.33：切换期间在旧页面上盖一层与窗口同色的不透明遮罩，
            // 避免新页面滑入 / 淡入时透出旧页面的卡池列表（历史记录、编辑卡池等页面都出现过残影）。
            Border? switchMask = null;

            if (oldPage == null || !PageHost.Children.Contains(oldPage))
            {
                PageHost.Children.Clear();
                PageHost.Children.Add(newPage);
                newPage.Visibility = Visibility.Visible;
                newPage.Opacity = 1;

                if (needShowTopBar) PlayTopBarShowAnimation();
                if (needHideTopBar) PlayTopBarHideAnimation();

                if (newPage is IPageAnimation a) { try { a.PlayEnterAnimation(() => { }); } catch { } }

                _currentPage = newPage;
                onComplete?.Invoke();
                return;
            }

            if (App.IsAnimationDisabled)
            {
                // 动画禁用时不会走 PlayExitAnimation，必须在这里执行页面离开清理，
                // 否则结果页的百万级明细会一直挂在被缓存的页面实例上。
                if (oldPage is IPageLeaveAware leaveAwareDisabled)
                {
                    try { leaveAwareDisabled.OnPageLeave(); } catch { }
                }

                try { PageHost.Children.Remove(oldPage); } catch { }
                if (!PageHost.Children.Contains(newPage)) PageHost.Children.Add(newPage);
                newPage.Visibility = Visibility.Visible;
                newPage.Opacity = 1;
                newPage.RenderTransform = Transform.Identity;

                if (newPage is IPageAnimation newAnimSkip) { try { newAnimSkip.PlayEnterAnimation(() => { }); } catch { } }

                if (needShowTopBar)
                {
                    TopBar.Visibility = Visibility.Visible;
                    TopBar.Height = TopBarFullHeight;
                    TopBar.Opacity = 1;
                    if (TopBarBackdrop != null)
                    {
                        TopBarBackdrop.Visibility = Visibility.Visible;
                        TopBarBackdrop.Height = TopBarFullHeight;
                    }
                }
                if (needHideTopBar) CollapseTopBarInstant();

                _currentPage = newPage;
                onComplete?.Invoke();
                return;
            }

            _isSwitching = true;

            // 3.42：返回主界面时改成「旧页面先退场、主界面后进场」的串行流程，
            // 两者不同时可见，所以不需要不透明遮罩；主界面在退场动画结束前保持隐藏。
            bool returningToMain = newPage is MainPage_UC;

            if (!PageHost.Children.Contains(newPage)) PageHost.Children.Add(newPage);
            newPage.Visibility = returningToMain ? Visibility.Hidden : Visibility.Visible;
            newPage.Opacity = 1;

            if (!returningToMain)
            {
                try
                {
                    switchMask = new Border
                    {
                        Background = TryFindResource("Bg_FFFFFF") as Brush ?? Brushes.White,
                        IsHitTestVisible = false
                    };
                    Panel.SetZIndex(switchMask, 1);
                    PageHost.Children.Add(switchMask);
                }
                catch { }
            }

            try { Panel.SetZIndex(oldPage, 0); } catch { }
            try { Panel.SetZIndex(newPage, 2); } catch { }

            if (needShowTopBar) PlayTopBarShowAnimation();
            // 3.42：返回主界面时导航栏要先收起（在下面的串行流程里做），这里不再重复播放
            if (needHideTopBar && newPage is not MainPage_UC) PlayTopBarHideAnimation();

            int remaining = 2;
            bool cleaned = false;
            Action onBothDone = () =>
            {
                if (--remaining > 0) return;
                if (cleaned) return;
                cleaned = true;
                _switchWatchdog?.Stop();

                // 兜底：正常动画、看门狗超时与异常路径都从这里收尾，
                // 页面离开清理必须幂等，不能只依赖 PlayExitAnimation 的 Completed 回调。
                if (oldPage is IPageLeaveAware leaveAware)
                {
                    try { leaveAware.OnPageLeave(); } catch { }
                }

                try { PageHost.Children.Remove(oldPage); } catch { }
                if (switchMask != null)
                {
                    try { PageHost.Children.Remove(switchMask); } catch { }
                    switchMask = null;
                }

                // 清掉旧页面残留的透明度/位移，避免下次复用时带着上一次的动画状态
                try
                {
                    oldPage.Opacity = 1;
                    oldPage.RenderTransform = Transform.Identity;
                    oldPage.Visibility = Visibility.Visible;
                }
                catch { }

                // 兜底：串行流程若被看门狗强制收尾，主界面必须补上可见
                try { newPage.Visibility = Visibility.Visible; } catch { }

                // 子页面里可能还开着浮层（例如选择弹窗），离开时统一收掉
                try { if (FloatingOverlay.IsOpen) FloatingOverlay.CloseAll(); } catch { }

                _currentPage = newPage;
                _isSwitching = false;
                PageHost.IsHitTestVisible = true;

                if (!string.IsNullOrEmpty(_pendingNavKey))
                {
                    string next = _pendingNavKey;
                    bool wasBack = _pendingIsBack;
                    _pendingNavKey = null;
                    _pendingIsBack = false;

                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        _isGoingBack = wasBack;
                        try { Navigate(next); }
                        finally { _isGoingBack = false; }
                    }), DispatcherPriority.Background);
                    return;
                }

                onComplete?.Invoke();
            };

            // ★ 切换动画兜底：页面动画回调若因异常/控件卸载而丢失，remaining 永远凑不满，
            //   之后所有导航只会写进 _pendingNavKey，界面表现为「点哪都没反应」。
            _switchWatchdog?.Stop();
            _switchWatchdog = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
            _switchWatchdog.Tick += (s, e) =>
            {
                _switchWatchdog?.Stop();
                if (cleaned) return;
                RuntimeLog.Warn("页面切换超时，强制结束切换动画");
                onBothDone();
                onBothDone();
            };
            _switchWatchdog.Start();

            Action startEnter = () =>
            {
                // 3.44：旧页面已经淡出，这时才把导航栏的高度收掉 —— 主界面从顶部开始进场，
                // 不会再出现「先补空缺、再播退场」的跳动
                if (returningToMain && needHideTopBar) CollapseTopBarInstant();

                // 串行流程里主界面要等旧页面退场完才显示，否则会先完整闪一下
                try { newPage.Visibility = Visibility.Visible; } catch { }

                if (newPage is IPageAnimation newAnim)
                {
                    if (isBackward)
                    {
                        try { newAnim.PlayEnterAsReverseAnimation(onBothDone); }
                        catch
                        {
                            try { newAnim.PlayEnterAnimation(onBothDone); }
                            catch { onBothDone(); }
                        }
                    }
                    else
                    {
                        try { newAnim.PlayEnterAnimation(onBothDone); }
                        catch { onBothDone(); }
                    }
                }
                else onBothDone();
            };

            Action startExit = () =>
            {
                // 退出完成既算一次收尾，也要接着启动新页面进场（串行）
                Action afterExit = () =>
                {
                    onBothDone();
                    startEnter();
                };

                if (oldPage is IPageAnimation oldAnim)
                {
                    try { oldAnim.PlayExitAnimation(afterExit); }
                    catch { afterExit(); }
                }
                else afterExit();
            };

            // ★ 3.42：返回主界面时旧页面退场、主界面随后进场（串行）
            //   3.45：导航栏不再「先退」，而是和页面元素**同时**开始退出，并且整体加速。
            //   选项页：左页签向左淡出 + 右侧内容缩小淡出；其它页：整体向下淡出。
            //   无导航栏的页面（抽卡结果页等）直接让旧页面淡出，再进主界面。
            if (returningToMain)
            {
                // 导航栏与页面同时退场（导航栏背景由 TopBarBackdrop 兜住，上方不会露出断层）
                if (needHideTopBar) PlayTopBarSlideUp(TopBarFastHideDuration, null);
                startExit();
            }
            else
            {
                if (oldPage is IPageAnimation oldAnimParallel)
                {
                    try { oldAnimParallel.PlayExitAnimation(onBothDone); }
                    catch { onBothDone(); }
                }
                else onBothDone();

                startEnter();
            }
        }

        private void PlayTopBarShowAnimation()
        {
            // 3.45：高度**立刻**到位 —— 页面不会被导航栏的展开动画往下推，
            // 页签也就不会看起来「斜右下」进入；导航栏内容自己从上方滑入 + 淡入。
            TopBar.Visibility = Visibility.Visible;
            TopBar.BeginAnimation(FrameworkElement.HeightProperty, null);
            TopBar.BeginAnimation(UIElement.OpacityProperty, null);
            TopBar.Height = TopBarFullHeight;
            TopBar.Opacity = 1;

            try
            {
                if (TopBarBackdrop != null)
                {
                    TopBarBackdrop.BeginAnimation(FrameworkElement.HeightProperty, null);
                    TopBarBackdrop.Visibility = Visibility.Visible;
                    TopBarBackdrop.Height = TopBarFullHeight;
                }
            }
            catch { }

            if (TopBarTransform == null) return;

            TopBarTransform.BeginAnimation(TranslateTransform.YProperty, null);
            if (TopBarContent != null) TopBarContent.BeginAnimation(UIElement.OpacityProperty, null);

            if (App.IsAnimationDisabled)
            {
                TopBarTransform.Y = 0;
                if (TopBarContent != null) TopBarContent.Opacity = 1;
                return;
            }

            TopBarTransform.Y = -TopBarFullHeight;
            if (TopBarContent != null) TopBarContent.Opacity = 0;

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var slide = new DoubleAnimation(-TopBarFullHeight, 0, TopBarDuration) { EasingFunction = ease };
            TopBarTransform.BeginAnimation(TranslateTransform.YProperty, slide);

            if (TopBarContent != null)
            {
                var fade = new DoubleAnimation(0, 1, TopBarDuration) { EasingFunction = ease };
                TopBarContent.BeginAnimation(UIElement.OpacityProperty, fade);
            }
        }

        private void PlayTopBarHideAnimation(Action onComplete = null)
            => PlayTopBarHideAnimation(TopBarDuration, onComplete);

        /// <summary>3.42：可指定时长（返回主界面时用更快的 90 ms，与页面同时退场）。</summary>
        private void PlayTopBarHideAnimation(TimeSpan duration, Action onComplete)
        {
            if (App.IsAnimationDisabled)
            {
                CollapseTopBarInstant();
                onComplete?.Invoke();
                return;
            }

            var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
            double startH = TopBar.ActualHeight;
            double startOpa = TopBar.Opacity;

            var hAnim = new DoubleAnimation(startH, 0, duration) { EasingFunction = ease };
            var opacityAnim = new DoubleAnimation(startOpa, 0, duration) { EasingFunction = ease };

            opacityAnim.Completed += (s, e) =>
            {
                CollapseTopBarInstant();
                onComplete?.Invoke();
            };

            TopBar.BeginAnimation(FrameworkElement.HeightProperty, hAnim);
            TopBar.BeginAnimation(UIElement.OpacityProperty, opacityAnim);
        }

        /// <summary>
        /// 3.44：导航栏内容「上移 + 淡出」，**不改高度** —— 页面布局不动，
        /// 所以返回主界面时原页面不会先向上补空缺、再播退场动画（看起来是跳一下）。
        /// 3.45：背景与下边线由 TopBarBackdrop 兜住，导航栏滑出时上方不会露出断层。
        /// </summary>
        private void PlayTopBarSlideUp(TimeSpan duration, Action onComplete)
        {
            if (App.IsAnimationDisabled || TopBarTransform == null
                || TopBar.Visibility != Visibility.Visible)
            {
                onComplete?.Invoke();
                return;
            }

            try
            {
                if (TopBarContent != null) TopBarContent.BeginAnimation(UIElement.OpacityProperty, null);
                TopBarTransform.BeginAnimation(TranslateTransform.YProperty, null);

                var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
                double fromY = TopBarTransform.Y;
                double fromOpacity = TopBarContent != null ? TopBarContent.Opacity : 1;

                var slide = new DoubleAnimation(fromY, -TopBarFullHeight, duration)
                {
                    EasingFunction = ease,
                    FillBehavior = FillBehavior.HoldEnd
                };
                var fade = new DoubleAnimation(fromOpacity, 0, duration)
                {
                    EasingFunction = ease,
                    FillBehavior = FillBehavior.HoldEnd
                };

                fade.Completed += (s, e) => onComplete?.Invoke();

                TopBarTransform.BeginAnimation(TranslateTransform.YProperty, slide);
                if (TopBarContent != null)
                    TopBarContent.BeginAnimation(UIElement.OpacityProperty, fade);
            }
            catch { onComplete?.Invoke(); }
        }

        /// <summary>3.44：真正把导航栏高度收掉（旧页面淡出后再调用，主界面从顶部开始进场）。</summary>
        private void CollapseTopBarInstant()
        {
            try
            {
                TopBar.BeginAnimation(FrameworkElement.HeightProperty, null);
                TopBar.BeginAnimation(UIElement.OpacityProperty, null);
                if (TopBarTransform != null)
                {
                    TopBarTransform.BeginAnimation(TranslateTransform.YProperty, null);
                    TopBarTransform.Y = 0;
                }
                if (TopBarContent != null)
                {
                    TopBarContent.BeginAnimation(UIElement.OpacityProperty, null);
                    TopBarContent.Opacity = 1;
                }
                TopBar.Height = 0;
                TopBar.Opacity = 0;
                TopBar.Visibility = Visibility.Collapsed;

                if (TopBarBackdrop != null)
                {
                    TopBarBackdrop.BeginAnimation(FrameworkElement.HeightProperty, null);
                    TopBarBackdrop.Height = 0;
                    TopBarBackdrop.Visibility = Visibility.Collapsed;
                }

                TxtPageTitle.Text = "";
            }
            catch { }
        }

        private string GetPageTitle(string key)
        {
            switch (key)
            {
                case "Main": return LocalizationService.Get("Main.PageTitle.Main");
                case "Pool":
                    if (_pageCache.TryGetValue("Pool", out var poolPage) && poolPage is NewPoolPage_UC newPoolPage)
                        return newPoolPage.CurrentTitle;
                    return LocalizationService.Get("Main.PageTitle.PoolFallback");
                case "History": return LocalizationService.Get("Main.PageTitle.History");
                case "GachaReport": return LocalizationService.Get("Main.PageTitle.GachaReport");
                case "Options": return LocalizationService.Get("Main.PageTitle.Options");
                case "AdvancedGacha": return LocalizationService.Get("Main.PageTitle.AdvancedGacha");
                case "MultiSelect": return LocalizationService.Get("Main.PageTitle.MultiSelect");
                case "CelebrationUpSelector": return LocalizationService.Get("Main.PageTitle.CelebrationUpSelector");
                case "Personalization": return LocalizationService.Get("Main.PageTitle.Personalization");
                case "DrawResultPage": return LocalizationService.Get("Main.PageTitle.DrawResultPage");
                case "DrawAnimation": return LocalizationService.Get("Main.PageTitle.DrawAnimation");
                case "CoverEditor": return LocalizationService.Get("Main.PageTitle.CoverEditor");
                case "Welcome": return LocalizationService.Get("Main.PageTitle.Welcome");
                default: return "";
            }
        }

        // ================================================================
        // 窗口标题（选项 → 常规 → 外观 → 窗口标题）
        // ================================================================
        private DispatcherTimer _windowTitleTimer;

        /// <summary>按「窗口标题」模板刷新标题栏文本；模板为空时用默认标题。</summary>
        public void UpdateWindowTitle()
        {
            try
            {
                string format = App.WindowTitleFormat ?? "";
                string title = BuildWindowTitle(format);
                if (!string.Equals(Title, title, StringComparison.Ordinal)) Title = title;
                UpdateWindowTitleClock(format);
            }
            catch { }
        }

        private string BuildWindowTitle(string format)
        {
            bool isMainPage = string.Equals(_currentPageKey, "Main", StringComparison.Ordinal);
            string pageTitle = GetPageTitle(_currentPageKey);
            string poolName = isMainPage ? (App.LastSelectedPoolName ?? "") : "";
            string defaultTitle = LolChallenge.IsActive ? LolChallenge.Title : null;
            return WindowTitleFormatter.Format(format, WindowTitleFormatter.GetAppVersionText(),
                pageTitle, poolName, isMainPage, DateTime.Now, defaultTitle);
        }

        /// <summary>模板里含 {time} 时每秒刷新一次标题（不含就停掉计时器）。</summary>
        private void UpdateWindowTitleClock(string format)
        {
            bool needsClock = WindowTitleFormatter.NeedsClock(format);

            if (!needsClock)
            {
                if (_windowTitleTimer != null)
                {
                    _windowTitleTimer.Stop();
                    _windowTitleTimer = null;
                }
                return;
            }

            if (_windowTitleTimer != null) return;

            _windowTitleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _windowTitleTimer.Tick += (s, e) =>
            {
                try
                {
                    string title = BuildWindowTitle(App.WindowTitleFormat ?? "");
                    if (!string.Equals(Title, title, StringComparison.Ordinal)) Title = title;
                }
                catch { }
            };
            _windowTitleTimer.Start();
        }

        private void OnCurrentPoolChangedForTitle(AppMessages.CurrentPoolChanged msg)
        {
            UpdateWindowTitle();
        }

        private void OnLolChangedForTitle(AppMessages.LolChanged msg)
        {
            UpdateWindowTitle();
        }

        /// <summary>
        /// 当前卡池封面视频的音频状态变了：带声音时按设置临时静音背景音乐（不停止播放，
        /// 取消静音后能从原来的位置继续）。
        /// </summary>
        private void OnPoolCoverAudioChanged(AppMessages.PoolCoverAudioChanged msg)
        {
            try
            {
                Dispatcher.Invoke(new Action(() =>
                {
                    _coverAudioActive = msg.HasAudio;
                    UpdateMusicMuteState();
                }));
            }
            catch { }
        }

        private void OnPoolAudioSettingsChanged(AppMessages.PoolAudioSettingsChanged msg)
        {
            try
            {
                Dispatcher.Invoke(new Action(() =>
                {
                    // 3.76.10：实验性开关 / 视频封面音频变化时，当前页的封面音频立刻跟上
                    bool onCoverAudioPage = false;
                    foreach (var k in CoverAudioPages)
                    {
                        if (string.Equals(k, _currentPageKey, StringComparison.OrdinalIgnoreCase))
                        { onCoverAudioPage = true; break; }
                    }

                    if (onCoverAudioPage) UpdateCoverAudioForPage(_currentPageKey);
                    else if (!App.ExperimentalCoverAudio || !App.CoverVideoAudio) CoverAudioRelay.Stop();

                    UpdateMusicMuteState();
                }));
            }
            catch { }
        }

        private void OnPoolListChangedForTitle(AppMessages.PoolListChanged msg) => UpdateWindowTitle();

        private void OnUiOptionsChangedForTitle(AppMessages.UiOptionsChanged msg) => UpdateWindowTitle();

        private void BtnBack_Click(object sender, RoutedEventArgs e)
        {
            // 抽取 / 渲染 / 生成长图期间，用户主动切页一律拦下（程序内部的流程导航不受影响）
            if (AppBusy.IsBusy) return;

            if (_transientPages.Contains(_currentPageKey))
            {
                if (_parentPageCache.TryGetValue(_currentPageKey, out var parent)
                    && !string.IsNullOrEmpty(parent)
                    && _pageCache.ContainsKey(parent))
                {
                    if (_currentPage is IConfirmLeave confirmT && !confirmT.CanLeave()) return;

                    _isGoingBack = true;
                    _skipLeaveCheck = true;
                    try { Navigate(parent); }
                    finally { _skipLeaveCheck = false; _isGoingBack = false; }
                    return;
                }
            }

            if (_currentPage is IConfirmLeave confirm) { if (!confirm.CanLeave()) return; }

            _isGoingBack = true;
            _skipLeaveCheck = true;
            try
            {
                string target = (_navStack.Count > 0) ? _navStack.Pop() : "Main";
                Navigate(target);
            }
            finally
            {
                _skipLeaveCheck = false;
                _isGoingBack = false;
            }
        }

        private void BtnHome_Click(object sender, RoutedEventArgs e)
        {
            if (AppBusy.IsBusy) return;

            var keysToCheck = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (_currentPageKey != "Main" && seen.Add(_currentPageKey)) keysToCheck.Add(_currentPageKey);
            foreach (var k in _navStack) if (k != "Main" && seen.Add(k)) keysToCheck.Add(k);

            var unsaved = new List<string>();
            foreach (var k in keysToCheck)
            {
                if (_pageCache.TryGetValue(k, out var p) && p is IConfirmLeave c)
                {
                    if (c.HasUnsavedChanges())
                    {
                        string label = string.IsNullOrEmpty(c.UnsavedLabel) ? k : c.UnsavedLabel;
                        if (!unsaved.Contains(label)) unsaved.Add(label);
                    }
                }
            }

            if (unsaved.Count > 0)
            {
                string list = string.Join("\n", unsaved.Select(x => "  • " + x));
                var choice = CustomMessageBox.ShowUnsavedChanges(this,
                    LocalizationService.Get("Main.UnsavedPages.Header") + list +
                    LocalizationService.Get("Main.UnsavedPages.Footer"));
                if (choice != UnsavedChoice.Discard) return;
            }

            _navStack.Clear();
            _parentPageCache.Clear();
            _isGoingBack = true;
            _skipLeaveCheck = true;
            try { Navigate("Main"); }
            finally { _skipLeaveCheck = false; _isGoingBack = false; }
        }

        // ================================================================
        // 音乐
        // ================================================================
        private void OnMusicSettingsChanged(AppMessages.MusicSettingsChanged msg)
        {
            Dispatcher.Invoke(new Action(() =>
            {
                UpdateBackgroundMusic(App.LastMusicPath, App.IsMusicEnabled, App.MusicVolume, App.IsMuted);
                UpdateMusicMuteState();
            }));
        }

        private void UpdateMusicMuteState()
        {
            bool autoMute = App.MuteWhenUnfocused && (!_isAppActive || this.WindowState == WindowState.Minimized);
            // 卡池封面视频带声音、且允许播放视频音频时，背景音乐临时静音；
            // 「封面视频存在音频时静音背景音乐」关掉后两者可以同时播放
            bool duck = App.MuteMusicOnCoverAudio && App.CoverVideoAudio && _coverAudioActive;
            try { _musicPlayer.IsMuted = App.IsMuted || autoMute || duck; } catch { }
        }

        public void UpdateBackgroundMusic(string path, bool isEnabled, double volume, bool isMuted)
        {
            try { _musicPlayer.Volume = volume; } catch { }

            _musicPendingPath = path ?? "";
            _musicPendingEnabled = isEnabled;
            _musicPendingVolume = volume;
            _musicPendingMuted = isMuted;

            // 快速开关时避免多次 Open / Play 竞争：关闭时立即停止，开启做 120ms 防抖
            _musicShouldPlay = isEnabled && !string.IsNullOrEmpty(_musicPendingPath);

            if (!_musicShouldPlay)
            {
                // ★ 立即取消尚未执行的防抖播放，并静音兜底；
                //   这样刚开始缓冲/播放时点击关闭也能立刻停下来。
                try { _musicDebounce?.Stop(); } catch { }
                try
                {
                    _musicPlayer.Stop();
                    _musicPlayer.Close();
                    _loadedMusicFullPath = "";
                    _musicPlayer.IsMuted = true;
                }
                catch { }
                // 3.82.1-Snapshot-4：未启用 / 未选择 / --mute 启动 → 不等待背景音乐
                NotifyStartupMusicReady();
                return;
            }

            if (_musicDebounce == null)
            {
                _musicDebounce = new System.Windows.Threading.DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(120)
                };

                _musicDebounce.Tick += (s, e) =>
                {
                    _musicDebounce.Stop();
                    // ★ 使用当前待应用参数，而不是创建计时器时捕获的旧值
                    ApplyBackgroundMusic(_musicPendingPath, _musicPendingEnabled,
                        _musicPendingVolume, _musicPendingMuted);
                };
            }

            _musicDebounce.Stop();
            _musicDebounce.Start();
        }

        private void ApplyBackgroundMusic(string path, bool isEnabled, double volume, bool isMuted)
        {
            if (!_musicShouldPlay)
            {
                try { _musicPlayer.Stop(); } catch { }
                return;
            }

            try { _musicPlayer.Volume = volume; } catch { }

            string newPath = path ?? "";
            // 用户主动选了另一首（不是上一次自动切歌的目标）：清除自动切歌标记，失败时仍按主动选择处理
            if (!string.Equals(newPath, _autoAdvancePath, StringComparison.OrdinalIgnoreCase))
                _autoAdvancePath = "";

            bool pathChanged = !string.Equals(_currentMusicPath, newPath, StringComparison.OrdinalIgnoreCase);
            if (pathChanged) _musicErrorShown = false;
            _currentMusicPath = newPath;
            if (pathChanged)
                MessageBus.Publish(new AppMessages.CurrentMusicChanged(newPath));

            string fullPath = MusicLibrary.GetFullPath(App.ResourcesDir, newPath);
            if (string.IsNullOrWhiteSpace(fullPath) || !File.Exists(fullPath))
            {
                try { _musicPlayer.Stop(); } catch { }
                RuntimeLog.Warn("背景音乐文件不存在：" + newPath);
                // 3.82.1-Snapshot-4：音乐文件缺失按「无需等待音乐」处理，启动遮罩不因此卡住
                NotifyStartupMusicReady();
                if (IsAutoAdvanceFailure(newPath))
                {
                    MarkBrokenTrack(newPath);
                    SkipBrokenTrackAndContinue(newPath);
                    return;
                }
                ShowMusicError(LocalizationService.Format("Main.Music.MissingFormat", newPath, fullPath));
                return;
            }

            bool needResetSource = string.IsNullOrEmpty(_loadedMusicFullPath)
                || !string.Equals(_loadedMusicFullPath, fullPath, StringComparison.OrdinalIgnoreCase);

            if (needResetSource)
            {
                try
                {
                    _musicPlayer.Close();
                    _musicPlayer.Open(new Uri(fullPath, UriKind.Absolute));
                    _loadedMusicFullPath = fullPath;
                    RuntimeLog.Info("背景音乐加载：" + newPath);
                }
                catch (Exception ex)
                {
                    RuntimeLog.Error(ex, "背景音乐加载失败：" + newPath);
                    // 3.82.1-Snapshot-4：加载失败同样视为音乐已就绪，避免遮罩一直等
                    NotifyStartupMusicReady();
                    if (IsAutoAdvanceFailure(newPath))
                    {
                        MarkBrokenTrack(newPath);
                        SkipBrokenTrackAndContinue(newPath);
                        return;
                    }
                    ShowMusicError(LocalizationService.Format("Main.Music.LoadFailedFormat", newPath, ex.Message));
                    return;
                }
            }

            UpdateMusicMuteState();

            // ★ Open 是异步的：如果用户在打开过程中关闭了音乐，MediaOpened 不能再自动播放
            if (!_musicShouldPlay || !App.IsMusicEnabled) return;

            try { _musicPlayer.Play(); }
            catch (Exception ex)
            {
                // 3.82.1-Snapshot-4：播放失败不再等待，启动遮罩按实际状态放开
                NotifyStartupMusicReady();
                if (IsAutoAdvanceFailure(newPath))
                {
                    MarkBrokenTrack(newPath);
                    SkipBrokenTrackAndContinue(newPath);
                    return;
                }
                ShowMusicError(LocalizationService.Format("Main.Music.PlayFailedFormat", newPath, ex.Message));
            }
        }


        private void MusicPlayer_MediaOpened(object sender, EventArgs e)
        {
            // 3.82.1-Snapshot-4：背景音乐已打开 → 启动遮罩的最后一个完成项
            NotifyStartupMusicReady();
            if (App.EnableStartupProbe)
                RuntimeLog.Info($"[Startup] MediaOpened:music={RuntimeLog.Elapsed.TotalMilliseconds:0}ms");
            try { _musicPlayer.Volume = App.MusicVolume; } catch { }

            // 能打开就说明这首可以播放，结束自动切歌的「目标」标记
            _autoAdvancePath = "";

            // ★ 防止关闭音乐后，缓冲完成的 MediaOpened 又把声音播出来
            if (!_musicShouldPlay || !App.IsMusicEnabled) return;

            UpdateMusicMuteState();
            try { _musicPlayer.Play(); } catch { }
        }

        private void MusicPlayer_MediaFailed(object sender, ExceptionEventArgs e)
        {
            // 3.82.1-Snapshot-4：媒体打开失败 → 启动遮罩不再等待音乐
            NotifyStartupMusicReady();
            string reason = e?.ErrorException?.Message ?? LocalizationService.Get("Main.Music.UnknownError");
            string failed = _currentMusicPath;
            MarkBrokenTrack(failed);

            // 3.82.0-Snapshot-12：列表循环 / 随机播放自动切到这首时，跳过它继续下一首，不弹窗也不停止播放；
            // 只有用户主动选择的曲目失败才走错误提示。
            if (App.IsMusicEnabled && IsAutoAdvanceFailure(failed))
            {
                SkipBrokenTrackAndContinue(failed);
                return;
            }

            ShowMusicError(LocalizationService.Format("Main.Music.PlayErrorFormat", failed, reason));
        }

        private void MusicPlayer_MediaEnded(object sender, EventArgs e)
        {
            if (!_musicShouldPlay || !App.IsMusicEnabled) return;
            if (string.IsNullOrEmpty(_loadedMusicFullPath)) return;

            // 3.82.0-Snapshot-12：按播放模式找下一首可播放的曲目，自动跳过本次运行内失败过的曲目
            string next = MusicLibrary.GetNextPlayable(App.ResourcesDir, _currentMusicPath, App.MusicPlayMode, _brokenMusicTracks);

            if (string.IsNullOrEmpty(next))
            {
                // 列表里已经没有任何可播放的曲目：停止并提示一次（不再静默）
                HandleNoPlayableMusic();
                return;
            }

            if (string.Equals(next, _currentMusicPath, StringComparison.OrdinalIgnoreCase))
            {
                // 单曲循环，或列表里没有其它可切换的曲目：从头重播当前曲目
                try
                {
                    _musicPlayer.Stop();
                    _musicPlayer.Position = TimeSpan.Zero;
                    _musicPlayer.Play();
                    UpdateMusicMuteState();
                }
                catch { }
                return;
            }

            RuntimeLog.Info("背景音乐自动切换：" + next);
            App.LastMusicPath = next;
            App.SaveSettings();

            // 防抖计时器里可能还留着上一首的待应用路径，这里同步成新曲目
            _musicPendingPath = next;
            _autoAdvancePath = next;
            ApplyBackgroundMusic(next, App.IsMusicEnabled, App.MusicVolume, App.IsMuted);
        }

        // ================================================================
        // 3.82.0-Snapshot-12：自动切歌时跳过无法播放的曲目
        // ================================================================

        private bool IsAutoAdvanceFailure(string path)
        {
            return !string.IsNullOrEmpty(_autoAdvancePath)
                   && !string.IsNullOrEmpty(path)
                   && string.Equals(_autoAdvancePath, path, StringComparison.OrdinalIgnoreCase);
        }

        private void MarkBrokenTrack(string path)
        {
            string track = (path ?? "").Trim();
            if (track.Length == 0) return;
            if (_brokenMusicTracks.Add(track))
                RuntimeLog.Warn("背景音乐无法播放，本次运行内跳过：" + track);
        }

        /// <summary>自动切歌遇到坏曲目：记录后继续找下一首可播放的；有下一首时用顶部吐司提示已跳过，全不可播时停止并提示。</summary>
        private void SkipBrokenTrackAndContinue(string failedPath)
        {
            _autoAdvancePath = "";

            string next = MusicLibrary.GetNextPlayable(App.ResourcesDir, failedPath, App.MusicPlayMode, _brokenMusicTracks);
            if (string.IsNullOrEmpty(next)
                || string.Equals(next, failedPath, StringComparison.OrdinalIgnoreCase))
            {
                HandleNoPlayableMusic();
                return;
            }

            NotifySkippedTrack(failedPath);
            RuntimeLog.Info("背景音乐跳过无法播放的曲目，继续播放：" + next);
            App.LastMusicPath = next;
            App.SaveSettings();

            _musicPendingPath = next;
            _autoAdvancePath = next;
            ApplyBackgroundMusic(next, App.IsMusicEnabled, App.MusicVolume, App.IsMuted);
        }

        /// <summary>3.82.0-Snapshot-13：自动跳过无法播放的曲目时给出顶部吐司，不打断操作。</summary>
        private void NotifySkippedTrack(string failedPath)
        {
            try
            {
                string name = MusicLibrary.GetDisplayName(App.ResourcesDir, failedPath);
                if (string.IsNullOrWhiteSpace(name)) name = Path.GetFileName(failedPath ?? "");
                if (string.IsNullOrWhiteSpace(name)) name = LocalizationService.Get("Main.Music.UnknownError");
                ToastNotification.ShowWarning(this, LocalizationService.Format("Main.Music.SkippedFormat", name), 2800);
            }
            catch { }
        }

        /// <summary>列表内没有可播放曲目：停止播放、关闭背景音乐并给出不打断的顶部提示。</summary>
        private void HandleNoPlayableMusic()
        {
            RuntimeLog.Warn("背景音乐：播放列表中没有可播放的曲目");
            // 3.82.1-Snapshot-4：没有可播放曲目 → 启动遮罩不等待音乐
            NotifyStartupMusicReady();

            _autoAdvancePath = "";
            _musicShouldPlay = false;
            _musicPendingPath = "";
            _musicPendingEnabled = false;
            _musicPendingMuted = true;
            _currentMusicPath = "";
            _loadedMusicFullPath = "";
            try
            {
                _musicPlayer.Stop();
                _musicPlayer.Close();
                _musicPlayer.IsMuted = true;
            }
            catch { }

            App.ClearFailedMusic();
            MessageBus.Publish(new AppMessages.CurrentMusicChanged(""));
            MessageBus.Publish(new AppMessages.MusicSettingsChanged());

            ToastNotification.ShowWarning(this, LocalizationService.Get("Main.Music.NoPlayableHint"), 3600);
        }

        private void ShowMusicError(string message)
        {
            // 3.82.1-Snapshot-4：任何音乐错误都不阻塞启动遮罩
            NotifyStartupMusicReady();
            if (_musicErrorShown) return;
            _musicErrorShown = true;
            MarkBrokenTrack(_currentMusicPath);
            RuntimeLog.Error(message);

            try
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    // 3.82.0-Snapshot-11：播放失败（文件缺失 / 系统不支持该格式）后不再保留这首「正在播放」。
                    // ★ 先清理状态并广播，再弹提示：弹窗出现时选项页 / 播放列表已经不再显示这首实际播不出来的文件。
                    App.ClearFailedMusic();

                    _musicShouldPlay = false;
                    _musicPendingEnabled = false;
                    _musicPendingPath = "";
                    _musicPendingMuted = true;
                    _currentMusicPath = "";
                    _loadedMusicFullPath = "";
                    try
                    {
                        _musicPlayer.Stop();
                        _musicPlayer.Close();
                        _musicPlayer.IsMuted = true;
                    }
                    catch { }

                    MessageBus.Publish(new AppMessages.CurrentMusicChanged(""));
                    MessageBus.Publish(new AppMessages.MusicSettingsChanged());

                    CustomMessageBox.Show(this, message, LocalizationService.Get("Main.Music.ErrorTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    MessageBus.Publish(new AppMessages.NavigateTo("Options"));
                }), DispatcherPriority.Background);
            }
            catch { }
        }

        private void MainWindow_StateChanged(object sender, EventArgs e)
        {
            // 3.82.2-Snapshot-9：记录最近的非最小化状态，最小化后再关闭也能保留最大化状态。
            if (WindowState != WindowState.Minimized)
                _lastNonMinimizedWindowState = WindowState;

            // 3.34：最小化 / 还原同样不再暂停主界面封面（以前这里会调到 MainPage.SetActive）
            UpdateMusicMuteState();
        }
    }
}
