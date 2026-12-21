using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace RandomDrawer
{
    public partial class App : Application
    {
        public static string BaseDir = AppDomain.CurrentDomain.BaseDirectory;

        /// <summary>配置目录/配置文件的读写错误（为空表示正常）。</summary>
        public static string ConfigInitError = null;

        /// <summary>本次启动读取卡池/资源目录时发现的问题（由主窗口统一提示）。</summary>
        public static readonly List<string> StartupErrors = new List<string>();

        private static string _lastLoggedConfigSignature;

        public static string AppDataDir = EnsureAppDataDir();

        /// <summary>
        /// 配置文件路径。默认 %APPDATA%\Random Select\settings.ini；
        /// 冒烟测试用 RS_SETTINGS_FILE 指到 Test\ 下，避免改动用户真实配置
        /// （和 ReportShareCache 的 RS_CACHE_DIR 是同一套隔离思路）。
        /// </summary>
        public static string SettingsFile = ResolveSettingsFile();

        private static string ResolveSettingsFile()
        {
            try
            {
                string overridePath = Environment.GetEnvironmentVariable("RS_SETTINGS_FILE");
                if (!string.IsNullOrWhiteSpace(overridePath)) return overridePath;
            }
            catch { }
            return Path.Combine(AppDataDir, "settings.ini");
        }

        /// <summary>
        /// 配置目录：%APPDATA%\Random Select（新版本只使用此目录，不再兼容旧版的 Radom Select）。
        /// 目录不存在时自动创建，配置文件随后自动生成。
        /// </summary>
        private static string EnsureAppDataDir()
        {
            string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string configDir = Path.Combine(roaming, "Random Select");

            try
            {
                if (!Directory.Exists(configDir))
                    Directory.CreateDirectory(configDir);
            }
            catch (Exception ex)
            {
                ConfigInitError = ex.Message;
            }

            return configDir;
        }
        public static List<string> SearchDirectories = new List<string>();
        public static string ResourcesDir = Path.Combine(BaseDir, "Resources");
        public static string ScreenshotDir = "";

        public static string LastSelectedPoolName = "";
        public static string LastSelectedPoolDir = "";

        public static bool IsNoRepeat = true;
        public static bool IsHistoryDisabled = false;
        public static bool IsAnimationDisabled = false;

        /// <summary>
        /// 3.82.0-Snapshot-5：常规卡池抽取报告的显示方式（报告页顶部两档切换）。
        /// rank = 抽取次数统计（条纹条）、share = 抽取次数占比（圆环图）。
        /// 只对未启用高级抽卡规则的卡池生效；高级报告始终显示明细，不显示该切换。
        /// </summary>
        public static string ReportChartMode = "rank";

        // ------------------------------------------------------------------
        // 3.81：卡池列表的排序 / 筛选（本机全局设置）
        // 注意：收藏 / 自定义顺序 / 最近使用是「卡池目录」级的列表状态，
        //      存在 <卡池目录>\pool_list.ini 里，不在这里。
        // ------------------------------------------------------------------
        public static string PoolSortKey = "name";          // name / lastused / modified / custom
        public static bool PoolSortDescending = false;
        public static bool PoolFilterStarred = false;
        /// <summary>3.81：筛选总开关（关闭时忽略所有筛选条件，搜索词仍生效）。</summary>
        public static bool PoolFilterEnabled = true;
        public static int PoolFilterLocked = 0;             // 0 不限 / 1 仅已加密 / 2 仅未加密
        public static bool PoolFilterProbability = false;
        public static string PoolFilterRules = "";          // starrail / baold / banew / plain，用 + 连接
        /// <summary>3.81：抽取记录时间筛选（today / yesterday / 7d / 30d，用 + 连接）。</summary>
        public static string PoolFilterTime = "";
        /// <summary>3.81：按月份筛选（yyyy-MM，多个用 ; 连接）。</summary>
        public static string PoolFilterMonths = "";
        /// <summary>切到自定义排序时是否还要提示「会取消收藏置顶」；false = 用户勾过「不再提示」。</summary>
        public static bool CustomOrderStarTip = true;

        /// <summary>
        /// 窗口标题模板（选项 → 常规 → 外观 → 窗口标题）。
        /// 支持 {version} {time} {date} {pool} {page}，留空则用默认标题「随机抽取器」。
        /// 展开逻辑在 <see cref="WindowTitleFormatter"/>。
        /// </summary>
        public static string WindowTitleFormat = "";

        /// <summary>
        /// 3.82.2-Snapshot-7：记忆窗口大小（选项 → 常规 → 外观）。
        /// 开启时在关闭程序时记录窗口尺寸并在下次启动恢复；
        /// 关闭时使用自定义尺寸（WindowSizeCustomWidth / WindowSizeCustomHeight）。
        /// 只记录尺寸，不记录窗口位置。
        /// </summary>
        public static bool WindowSizeMemory = true;
        public static double WindowSizeLastWidth = 0;
        public static double WindowSizeLastHeight = 0;
        public static double WindowSizeCustomWidth = 1000;
        public static double WindowSizeCustomHeight = 700;
        /// <summary>3.82.2-Snapshot-9：上次关闭时窗口是否为最大化（仅在记忆开启时记录 / 恢复）。</summary>
        public static bool WindowSizeLastMaximized = false;

        /// <summary>3.79.0-Snapshot-7：界面语言自称与地区（唯一标识 = Language + Region），默认简体中文/中国大陆。</summary>
        public static string LanguageName = "简体中文";
        public static string LanguageRegion = "中国大陆";

        /// <summary>3.79.0-Snapshot-5：替代语言（当前语言缺条目 / 读不了时用它补全，必须完整）。</summary>
        public static string FallbackLanguageName = "简体中文";
        public static string FallbackLanguageRegion = "中国大陆";

        /// <summary>
        /// 3.79.0-Snapshot-5：已询问过的语言文件（路径 → mtime|size 签名），持久化到 settings.ini，
        /// 避免「发现新的语言文件」弹窗每次启动都重复出现。
        /// </summary>
        public static readonly Dictionary<string, string> SeenLanguageFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// 真实系统构建号。兼容模式与 manifest 都会影响 Environment.OSVersion，
        /// 因此优先读取注册表里的 CurrentBuildNumber。
        /// </summary>
        public static readonly int WindowsBuild = DetectWindowsBuild();

        /// <summary>最低支持的系统构建号：Windows 10 1809（17763）。</summary>
        public const int MinimumSupportedWindowsBuild = 17763;

        /// <summary>系统版本号的可读名称。</summary>
        public static string WindowsDisplayName => DescribeWindows(WindowsBuild);

        /// <summary>
        /// 是否为低配设备（虚拟机常见）：2 核及以下，或可用内存不足 6 GB。
        /// 低配时默认「加载速度优先」、按更低分辨率生成报告图 / PDF，避免内存被吃满。
        /// </summary>
        public static readonly bool IsLowEndDevice = DetectLowEndDevice();

        /// <summary>
        /// 低性能模式（省内存）：默认按设备自动判断，用户可在「选项 → 系统」里手动开关。
        /// 开启后报告图 / PDF 分辨率更低、背景模糊工作宽度更小、缓存更少。
        /// </summary>
        public static bool LowEndMode = IsLowEndDevice;

        /// <summary>
        /// 用户是否主动设置过「低性能模式」（配置文件里存在 UI/LowEndMode）。
        /// 欢迎页据此决定是否勾选：没主动设置过就一律不勾，避免首次运行被自动打开。
        /// </summary>
        public static bool LowEndModeExplicitlySet = false;

        /// <summary>卡池封面视频带声音时，是否自动静音背景音乐（选项 → 常规 → 声音）。</summary>
        public static bool MuteMusicOnCoverAudio = true;

        /// <summary>
        /// 是否播放封面视频自带的音频（选项 → 常规 → 声音 → 视频封面音频）。
        /// 3.76.10：默认关闭——多轮调试后「封面视频音频」判定为实验性功能，未开启实验性功能时一律不播放。
        /// </summary>
        public static bool CoverVideoAudio = false;

        /// <summary>
        /// 3.76.10：实验性功能「启用封面为视频的自带音频」（选项 → 系统 → 实验性功能，默认关闭）。
        /// 未开启时：不播放封面视频自带的音频，选项里的两个音频开关隐藏。
        /// </summary>
        public static bool ExperimentalCoverAudio = false;

        /// <summary>
        /// 3.77.0-snapshot-17：实验性功能「无上限抽取次数」（选项 → 系统 → 实验性功能，默认关闭）。
        /// 开启后抽取次数上限提升到 1,000,000（含高级规则卡池）；
        /// 普通卡池在关闭「不重复抽取」时改走独立批量路径，高级规则卡池仍走原有状态机。
        /// 3.81.2-Snapshot-2：输入超过 1,000,000 次会被拒绝；大次数抽取不播逐条动画。
        /// </summary>
        public static bool UnlimitedDrawCount = false;

        /// <summary>
        /// 3.78.0-Snapshot-1：4 月 1 日「特殊挑战」开关（选项 → 系统 → ？？？，默认关闭）。
        /// 是否真正触发还要看 LolChallenge.IsLolDay 与本次运行是否已经结束。
        /// </summary>
        public static bool SpecialChallenge = false;

        /// <summary>
        /// 3.76.10：编辑封面保存带音频的视频时，「保存后不会采用其音频」的提示是否已被用户勾选「不再提示」。
        /// </summary>
        public static bool CoverAudioNoticeDismissed = false;

        /// <summary>
        /// 3.77.0-snapshot-7：选择「使用原封面缩略图」时「批注会一起合成进缩略图」的提示是否已被用户勾选「不再提示」。
        /// </summary>
        public static bool ThumbOverlayNoticeDismissed = false;

        /// <summary>
        /// 是否显示欢迎页：首次运行（找不到配置文件）或用户在「选项 → 系统」里打开了「启动时显示欢迎页」。
        /// 欢迎页点「开始使用」后会自动关掉。
        /// </summary>
        public static bool ShowWelcome = false;

        private static bool DetectLowEndDevice()
        {
            try
            {
                // 排障用：RS_LOW_END=1 可强制按低配处理（虚拟机 / 远程桌面复现问题）
                if (Environment.GetEnvironmentVariable("RS_LOW_END") == "1") return true;

                if (Environment.ProcessorCount <= 2) return true;

                long available = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
                if (available > 0 && available <= 6L * 1024 * 1024 * 1024) return true;
            }
            catch { }
            return false;
        }

        /// <summary>
        /// 图标统一使用的字体。固定使用 Windows 自带字体的回退列表，不再检测字形、
        /// 不做兼容模式替换，也不写任何检测日志。
        /// </summary>
        public static readonly FontFamily IconFontFamily =
            new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

        public static string LastMusicPath = "";
        public static bool IsMusicEnabled = false;
        public static double MusicVolume = 0.5;
        public static bool IsMuted = false;

        /// <summary>3.82.0-Snapshot-9：背景音乐播放模式（单曲循环 / 列表循环 / 随机播放）。</summary>
        public static MusicPlayMode MusicPlayMode = RandomDrawer.MusicPlayMode.SingleLoop;

        /// <summary>
        /// 3.82.0-Snapshot-11：本次运行内是否发生过背景音乐播放失败（文件缺失 / 系统不支持该格式）。
        /// 失败后「正在播放」行隐藏，直到用户重新选择曲目或再次开启背景音乐；不写入配置。
        /// </summary>
        public static bool MusicPlaybackFailed = false;

        /// <summary>
        /// 播放失败后的状态清理：关闭背景音乐、清空当前曲目并标记本次运行已失败，然后保存配置。
        /// 主窗口在媒体加载 / 播放失败时调用；界面据此隐藏「正在播放」。
        /// </summary>
        public static void ClearFailedMusic()
        {
            IsMusicEnabled = false;
            LastMusicPath = "";
            MusicPlaybackFailed = true;
            SaveSettings();
        }

        /// <summary>3.77.0-snapshot-4：命令行带 --mute 时静音启动。</summary>
        public static bool MuteOnStartup = false;
        /// <summary>静音启动时记下用户原始设置，保存配置时还原，保证「仅本次生效」。</summary>
        private static bool _musicEnabledBeforeMute;
        private static bool _isMutedBeforeMute;
        /// <summary>用户在选项页手动动过背景音乐开关后，--mute 不再覆盖配置。</summary>
        public static bool MusicSettingsTouched = false;

        /// <summary>失去焦点（最小化 / 切到其它窗口）时是否静音背景音乐。</summary>
        public static bool MuteWhenUnfocused = true;

        public static double SoundEffectVolume = 0.5;
        public static bool IsSoundEffectMuted = false;

        // ★ 功能隐藏（保存到 %appdata%）
        public static bool HideProbabilityOption = false;
        public static bool HideAdvancedGacha = false;
        public static bool HideEditPool = false;
        public static bool HideOptionSection = false;
        /// <summary>3.77.0-snapshot-21：隐藏「实验性功能」卡片，同时收起帮助页里的实验性功能说明。</summary>
        public static bool HideExperimental = false;
        /// <summary>视觉呈现模式：流畅优先 / 加载速度优先。</summary>
        public enum RenderPreferenceKind { Smooth = 0, Fast = 1 }

        /// <summary>当前视觉呈现模式（默认流畅优先）。</summary>
        public static RenderPreferenceKind RenderPreference = RenderPreferenceKind.Smooth;

        /// <summary>主界面底部布局：简洁（新方案）/ 具体（旧方案）。</summary>
        public enum MainPageLayoutKind { Compact = 0, Detailed = 1 }

        /// <summary>当前主页布局（3.64 起默认「简洁」）。</summary>
        public static MainPageLayoutKind MainPageLayout = MainPageLayoutKind.Compact;

        public static bool HideGachaReport = false;

        /// <summary>true = Windows 11 风格右键菜单；false = 旧版经典菜单。</summary>
        public static bool UseModernContextMenu = true;

        /// <summary>
        /// 主界面背景模糊（全局效果，选项 → 常规 → 外观）。
        /// 开启后把当前选中卡池的封面原图模糊后铺在主界面背景上；
        /// 视频 / GIF 封面会按当前画面实时重新取帧模糊。
        /// </summary>
        public static bool MainBackgroundBlur = false;

        /// <summary>主界面背景模糊强度（0~100，对应 ImageBlurUtil.MaxRadius）。</summary>
        public static double MainBackgroundBlurRadius = 45;

        /// <summary>3.82.1：视频封面背景的渲染方式（内部回退开关，不暴露到界面）。</summary>
        public enum BlurRenderModeKind { Gpu = 0, Cpu30 = 1 }

        /// <summary>
        /// 3.82.1：GPU 合成（默认）/ 30fps 抓帧兜底。
        /// 写入 settings.ini [UI] BlurRenderMode；用户反馈异常时可通过配置文件切回 cpu30。
        /// </summary>
        public static BlurRenderModeKind BlurRenderMode = BlurRenderModeKind.Gpu;

        /// <summary>3.82.1：背景与封面的同步探针（默认关闭，RS_BLUR_SYNC_PROBE=1 开启）。</summary>
        public static readonly bool LogBlurSyncProbe =
            Environment.GetEnvironmentVariable("RS_BLUR_SYNC_PROBE") == "1";

        /// <summary>3.82.1：启动埋点（[Startup] 前缀日志）。正式版默认关闭，排查时设 RS_STARTUP_PROBE=1 开启。</summary>
        public static readonly bool EnableStartupProbe =
            Environment.GetEnvironmentVariable("RS_STARTUP_PROBE") == "1";

        /// <summary>3.82.1-Snapshot-4：启动遮罩（settings.ini [UI] StartupOverlay，默认开启；置 false 完全不显示）。</summary>
        public static bool StartupOverlayEnabled = true;

        /// <summary>3.82.1：是否处于远程桌面会话 —— 该环境下 VideoDrawing 可能不出画面，背景走抓帧兜底。</summary>
        public static bool IsRemoteSession
        {
            get
            {
                try { return GetSystemMetrics(SmRemoteSession) != 0; }
                catch { return false; }
            }
        }

        private const int SmRemoteSession = 0x1000;

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int nIndex);

        /// <summary>从哪个页面进入抽取报告（确定后返回该页面）。</summary>
        public static string GachaReportReturnPage = "Main";

        // ★ F12 临时显示/隐藏（不保存）
        public static bool IsHiddenRevealed = false;

        // ★ 有效可见性（结合 F12 临时显示）
        public static bool IsProbabilityVisible => !HideProbabilityOption || IsHiddenRevealed;
        public static bool IsAdvancedVisible => !HideAdvancedGacha || IsHiddenRevealed;
        public static bool IsEditPoolVisible => !HideEditPool || IsHiddenRevealed;
        public static bool IsOptionSectionVisible => !HideOptionSection || IsHiddenRevealed;
        public static bool IsGachaReportVisible => !HideGachaReport || IsHiddenRevealed;
        public static bool IsExperimentalVisible => !HideExperimental || IsHiddenRevealed;

        /// <summary>是否有任何隐藏项（用于 F12 判断是否有效）。</summary>
        public static bool HasAnyHiddenOption =>
            HideProbabilityOption || HideAdvancedGacha || HideEditPool || HideOptionSection || HideGachaReport || HideExperimental;

        private static Mutex _mutex;

        /// <summary>设备评估信息只在日志里写一次。</summary>
        private static bool _deviceInfoLogged;

        // 3.82.1：配置文件缓存戳 —— 内容没变化时 LoadSettings 直接返回（启动期省下 2 次整文件读）
        private static DateTime _settingsFileWriteUtc = DateTime.MinValue;
        private static long _settingsFileLength = -1;
        private static bool _settingsLoadedOnce;

        /// <summary>
        /// 是否为冒烟测试进程（tests\SmokeTest 会设置 RS_SMOKE_TEST=1）。
        /// 测试要能反复创建主窗口，必须跳过单实例互斥体，否则用户正开着程序时测试会直接退出。
        /// </summary>
        internal static readonly bool IsSmokeTest =
            Environment.GetEnvironmentVariable("RS_SMOKE_TEST") == "1";

        private static void TextInput_Loaded(object sender, RoutedEventArgs e)
        {
            // 3.37：RichTextBox 自带一套系统右键菜单（ContextMenu 不是 null），必须显式替换
            if (sender is RichTextBox rich)
            {
                if (rich.ContextMenu is not ThemedTextContextMenu)
                    rich.ContextMenu = new ThemedTextContextMenu();
                return;
            }

            if (sender is Control control && control.ContextMenu == null)
                control.ContextMenu = new ThemedTextContextMenu();
        }

        private static void ToolTip_Opening(object sender, ToolTipEventArgs e)
        {
            // 按需求统一关闭所有浮动提示，避免遮挡按钮/界面
            e.Handled = true;
        }

        /// <summary>任何控件拿到键盘焦点时都去掉焦点虚线框（需求：界面上不出现这类虚线）。</summary>
        private static void FrameworkElement_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (sender is FrameworkElement element)
            {
                try { element.FocusVisualStyle = null; } catch { }
            }
        }
        private static void ComboBox_Loaded(object sender, RoutedEventArgs e)
        {
            if (sender is ComboBox combo)
            {
                try { combo.ApplyTemplate(); } catch { }
                combo.DropDownOpened -= ComboBox_DropDownOpened;
                combo.DropDownOpened += ComboBox_DropDownOpened;
                SetComboPopupAnimation(combo);
            }
        }

        private static void ComboBox_DropDownOpened(object sender, EventArgs e)
        {
            if (sender is not ComboBox combo) return;
            SetComboPopupAnimation(combo);
            UpdateComboPopupCorner(combo);
        }

        private static void SetComboPopupAnimation(ComboBox combo)
        {
            try
            {
                if (combo.Template.FindName("PART_Popup", combo) is Popup popup)
                    popup.PopupAnimation = IsAnimationDisabled ? PopupAnimation.None : PopupAnimation.Fade;
            }
            catch { }
        }

        /// <summary>
        /// 下拉列表比下拉框更宽时，右上角也要圆角，否则会露出一个直角缺口。
        /// 与下拉框同宽时保持上沿平直，和下拉框贴合。
        /// </summary>
        private static void UpdateComboPopupCorner(ComboBox combo)
        {
            if (combo == null) return;
            try
            {
                combo.Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        if (combo.Template?.FindName("PART_Popup", combo) is not Popup popup) return;
                        if (popup.Child is not Border border) return;

                        ApplyComboPopupCorner(border, combo);
                        border.SizeChanged -= ComboPopupBorder_SizeChanged;
                        border.SizeChanged += ComboPopupBorder_SizeChanged;
                    }
                    catch { }
                }), System.Windows.Threading.DispatcherPriority.Loaded);
            }
            catch { }
        }

        private static void ComboPopupBorder_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (sender is Border border && border.TemplatedParent is ComboBox combo)
                ApplyComboPopupCorner(border, combo);
        }

        private static void ApplyComboPopupCorner(Border border, ComboBox combo)
        {
            if (border == null || combo == null) return;
            bool widerThanBox = border.ActualWidth > combo.ActualWidth + 0.5;
            border.CornerRadius = widerThanBox
                ? new CornerRadius(0, 8, 8, 8)
                : new CornerRadius(0, 0, 8, 8);
        }

        private static void ContextMenu_Opened(object sender, RoutedEventArgs e)
        {
            if (!IsAnimationDisabled || sender is not ContextMenu menu) return;

            // ContextMenu 本身没有 PopupAnimation 属性，关闭其内部 Popup 的动画
            DependencyObject node = menu;
            while (node != null)
            {
                if (node is Popup popup)
                {
                    popup.PopupAnimation = PopupAnimation.None;
                    break;
                }
                node = VisualTreeHelper.GetParent(node);
            }
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            try
            {
                RuntimeLog.StartSession(System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString());
                RuntimeLog.Info("系统识别：" + WindowsDisplayName);
            }
            catch { }

            // 3.77.0-snapshot-4：--mute 静音启动（仅本次生效，见 LoadSettings / SaveSettings）
            try
            {
                if (e != null && e.Args != null)
                {
                    foreach (string arg in e.Args)
                    {
                        if (string.Equals(arg, "--mute", StringComparison.OrdinalIgnoreCase))
                        {
                            MuteOnStartup = true;
                            break;
                        }
                    }
                }
            }
            catch { }
            if (MuteOnStartup) RuntimeLog.Info("启动参数 --mute：本次运行静音启动");

            EventManager.RegisterClassHandler(typeof(TextBox), FrameworkElement.LoadedEvent,
                new RoutedEventHandler(TextInput_Loaded));
            // 3.37：RichTextBox（封面编辑页的文本框）以前没挂到主题菜单，右键弹的是系统白底菜单
            EventManager.RegisterClassHandler(typeof(RichTextBox), FrameworkElement.LoadedEvent,
                new RoutedEventHandler(TextInput_Loaded));
            EventManager.RegisterClassHandler(typeof(PasswordBox), FrameworkElement.LoadedEvent,
                new RoutedEventHandler(TextInput_Loaded));
            // 移除所有原生悬浮提示（ToolTip）
            EventManager.RegisterClassHandler(typeof(FrameworkElement), ToolTipService.ToolTipOpeningEvent,
                new ToolTipEventHandler(ToolTip_Opening));
            EventManager.RegisterClassHandler(typeof(ComboBox), FrameworkElement.LoadedEvent,
                new RoutedEventHandler(ComboBox_Loaded));
            EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent,
                new RoutedEventHandler(ContextMenu_Opened));

            // ★ 全局去掉键盘焦点虚线框：模板里的默认 FocusVisualStyle 不受 App 资源覆盖影响，
            //   这里在元素获得键盘焦点时直接把它清空（设置一次后该元素永久为 null）。
            EventManager.RegisterClassHandler(typeof(FrameworkElement), FrameworkElement.GotKeyboardFocusEvent,
                new KeyboardFocusChangedEventHandler(FrameworkElement_GotKeyboardFocus), true);

            try
            {
                AppDomain.CurrentDomain.UnhandledException += (s, args) =>
                    RuntimeLog.Error(args.ExceptionObject as Exception, "未处理的异常");
                DispatcherUnhandledException += (s, args) =>
                    RuntimeLog.Error(args.Exception, "UI 线程未处理的异常");
                System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (s, args) =>
                {
                    RuntimeLog.Error(args.Exception, "未观察的任务异常");
                    args.SetObserved();
                };
            }
            catch { }

            bool createdNew;
            try { _mutex = new Mutex(true, "RandomDrawer_SingleInstance_Mutex_v3", out createdNew); }
            catch { createdNew = true; }

            // ★ 冒烟测试（tests\SmokeTest）会设置 RS_SMOKE_TEST=1：
            //   跳过单实例检查，免得用户正开着程序时测试进程被互斥体直接踢掉。
            if (!IsSmokeTest && !createdNew)
            {
                // ★ 已有实例在运行：把它带到前台，然后安静退出
                SingleInstance.BroadcastActivate();
                Environment.Exit(0);
                return;
            }

            // ★ 图标字体固定使用 Windows 自带字体的回退列表，不做检测、不写检测日志
            try { System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance); } catch { }

            // ★ 配置文件：能读就用；缺失/为空则立即生成；生成失败要明确报错
            try
            {
                if (!Directory.Exists(AppDataDir)) Directory.CreateDirectory(AppDataDir);
            }
            catch (Exception ex) { ConfigInitError = ex.Message; }

            try { LoadSettings(); }
            catch (Exception ex) { ConfigInitError = ex.Message; }

            // 内容解密缓存只应在当前会话存活；上一次异常退出遗留的明文副本在启动时清理。
            try { PoolContentStore.CleanupStaleSessionCaches(); } catch { }

            // 配置读完后才算日期；跨天运行不重新触发。
            try { LolChallenge.InitializeForLaunch(DateTime.Now); } catch { }

            bool configReady = false;
            try
            {
                configReady = File.Exists(SettingsFile) && new FileInfo(SettingsFile).Length > 0;
                if (!configReady)
                {
                    SaveSettings();
                    configReady = File.Exists(SettingsFile) && new FileInfo(SettingsFile).Length > 0;
                }
            }
            catch (Exception ex) { ConfigInitError = ex.Message; }

            if (!configReady)
            {
                try
                {
                    MessageBox.Show(
                        LocalizationService.Format("App.Error.ConfigBodyFormat", SettingsFile,
                            !string.IsNullOrEmpty(ConfigInitError) ? ConfigInitError
                            : (!string.IsNullOrEmpty(IniHelper.LastError) ? IniHelper.LastError : LocalizationService.Get("App.Error.UnknownWriteNoPermission"))),
                        LocalizationService.Get("App.Error.ConfigTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                catch { }
            }
            // ★ 全局主题（浅色 / 深色 / 跟随系统），必须在主窗口创建前初始化
            try { ThemeManager.Initialize(); } catch { }

            // 3.79.0：界面语言（中文基准 + 当前语言字典），必须在主窗口创建前完成，
            // 页面里的 {DynamicResource 语言ID} 才能在加载时直接拿到文本。
            try { LocalizationService.Initialize(LanguageName, LanguageRegion); } catch (Exception ex) { RuntimeLog.Error(ex, "初始化语言失败"); }

            try
            {
                base.OnStartup(e);
                var mainWindow = new MainWindow();
                this.MainWindow = mainWindow;
                mainWindow.Show();
            }
            catch (Exception ex)
            {
                MessageBox.Show(LocalizationService.Format("App.Error.InitFailedFormat", ex.ToString()), LocalizationService.Get("App.Error.Title"), MessageBoxButton.OK, MessageBoxImage.Error);
                Environment.Exit(1);
            }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try
            {
                var p = System.Diagnostics.Process.GetCurrentProcess();
                RuntimeLog.EndSession($"工作集={p.WorkingSet64 / 1024 / 1024}MB，私有内存={p.PrivateMemorySize64 / 1024 / 1024}MB");
            }
            catch { }
            try { SaveSettings(); } catch { }
            try { PoolContentStore.CleanupCurrentSessionCache(); } catch { }
            try { _mutex?.ReleaseMutex(); } catch { }
            try { _mutex?.Dispose(); } catch { }
            _mutex = null;
            base.OnExit(e);
        }

        public static bool IsValidDirectoryPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            foreach (char c in path) { if (c == '\uFFFD' || c == '?') return false; }
            try
            {
                var invalid = Path.GetInvalidPathChars();
                foreach (char c in path) { if (Array.IndexOf(invalid, c) >= 0) return false; }
                string full = Path.GetFullPath(path);
                if (string.IsNullOrEmpty(full)) return false;
                if (!Path.IsPathRooted(full)) return false;
                return true;
            }
            catch { return false; }
        }

        public static bool IsDirectoryWritable(string dir, bool createIfMissing = true)
        {
            if (!IsValidDirectoryPath(dir)) return false;
            try
            {
                if (!Directory.Exists(dir))
                {
                    if (!createIfMissing)
                    {
                        // ★ 启动检查/默认路径探测时不创建目录：
                        //   只检查最近一个已存在的父目录是否可写。
                        string parent = Path.GetDirectoryName(dir);
                        while (!string.IsNullOrEmpty(parent) && !Directory.Exists(parent))
                        {
                            string next = Path.GetDirectoryName(parent);
                            if (string.IsNullOrEmpty(next) || string.Equals(next, parent, StringComparison.OrdinalIgnoreCase))
                                break;
                            parent = next;
                        }
                        if (string.IsNullOrEmpty(parent) || !Directory.Exists(parent)) return false;
                        return CanWriteToDirectory(parent);
                    }

                    Directory.CreateDirectory(dir);
                }

                return CanWriteToDirectory(dir);
            }
            catch { return false; }
        }

        private static bool CanWriteToDirectory(string dir)
        {
            try
            {
                string testFile = Path.Combine(dir, ".write_test_" + Guid.NewGuid().ToString("N"));
                File.WriteAllText(testFile, "test");
                File.Delete(testFile);
                return true;
            }
            catch { return false; }
        }

        public static string GetFallbackResourcesDir()
        {
            string p = Path.Combine(AppDataDir, "Resources");
            try { if (!Directory.Exists(p)) Directory.CreateDirectory(p); } catch { }
            return p;
        }

        public static string GetDefaultScreenshotDir()
        {
            try
            {
                string pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
                if (!string.IsNullOrEmpty(pictures))
                    return Path.Combine(pictures, "Saved Pictures");
            }
            catch { }
            return Path.Combine(AppDataDir, "Reports");
        }

        public static string GetFallbackPoolDir()
        {
            string p = Path.Combine(AppDataDir, "SelectBox");
            try { if (!Directory.Exists(p)) Directory.CreateDirectory(p); } catch { }
            return p;
        }

        /// <summary>
        /// 读取真实系统构建号。兼容模式与 manifest 都会影响 Environment.OSVersion，
        /// 因此优先使用注册表；注册表不可用时退回 Environment.OSVersion。
        /// </summary>
        private static int DetectWindowsBuild()
        {
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    string buildText = key?.GetValue("CurrentBuildNumber")?.ToString();
                    if (int.TryParse(buildText, out int build) && build > 0) return build;
                }
            }
            catch { }

            try { return Environment.OSVersion.Version.Build; }
            catch { return 0; }
        }

        /// <summary>把构建号转成可读的系统名称；低于最低支持版本时统一显示为不受支持。</summary>
        private static string DescribeWindows(int build)
        {
            if (build <= 0) return LocalizationService.Get("App.Error.OS.Unknown");
            if (build < MinimumSupportedWindowsBuild)
                return LocalizationService.Format("App.Error.OS.UnsupportedFormat", build);
            if (build < 22000) return $"Windows 10（Build {build}）";
            return $"Windows 11（Build {build}）";
        }

        /// <summary>解析窗口尺寸的配置值；非法值一律回退。</summary>
        private static double ParseWindowSize(string text, double fallback)
        {
            if (!double.TryParse(text, out double value)) return fallback;
            if (double.IsNaN(value) || double.IsInfinity(value) || value < 0) return fallback;
            return value;
        }

        public static void LoadSettings()
        {
            var startupWatch = System.Diagnostics.Stopwatch.StartNew();
            // 3.82.1：启动期 LoadSettings 会被调用 3 次；配置文件没变化就不再重复读 58 次
            try
            {
                var probe = new FileInfo(SettingsFile);
                if (_settingsLoadedOnce && probe.Exists
                    && probe.LastWriteTimeUtc == _settingsFileWriteUtc
                    && probe.Length == _settingsFileLength)
                    return;
            }
            catch { }

            try
            {
                if (!Directory.Exists(AppDataDir)) Directory.CreateDirectory(AppDataDir);
                // 首次运行（还没有配置文件）→ 先走欢迎页，引导建目录 / 选性能
                bool hadSettingsFile = false;
                try { hadSettingsFile = File.Exists(SettingsFile); } catch { }
                StartupErrors.Clear();

                string dirsStr = IniHelper.ReadValue("Paths", "SearchDirectories", "", SettingsFile);
                SearchDirectories.Clear();
                if (!string.IsNullOrEmpty(dirsStr))
                {
                    var raw = dirsStr.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries).ToList();
                    foreach (var d in raw)
                        if (IsValidDirectoryPath(d)) SearchDirectories.Add(d.Trim());
                }

                if (SearchDirectories.Count == 0)
                {
                    // ★ 只使用默认路径，不在启动时创建目录
                    SearchDirectories.Add(Path.Combine(BaseDir, "SelectBox"));
                }

                string resDir = IniHelper.ReadValue("Paths", "ResourceDir", null, SettingsFile);
                // 3.74.1：没存过这一项才用默认目录；用户主动清空的（存成空值）就保持「未设置」，
                // 不再自动变回 程序目录\Resources
                if (resDir == null) resDir = Path.Combine(BaseDir, "Resources");
                ResourcesDir = (resDir ?? "").Trim();
                if (ResourcesDir.Length > 0 && !IsValidDirectoryPath(ResourcesDir))
                    ResourcesDir = "";
                // ★ 资源目录同样只记录路径；真正创建发生在用户导入音频并选择保存位置时

                string screenshotDir = IniHelper.ReadValue("Paths", "ScreenshotDir", "", SettingsFile);
                ScreenshotDir = string.IsNullOrWhiteSpace(screenshotDir)
                    ? GetDefaultScreenshotDir()
                    : screenshotDir.Trim();

                LastSelectedPoolName = IniHelper.ReadValue("State", "LastSelectedPool", "", SettingsFile);
                LastSelectedPoolDir = IniHelper.ReadValue("State", "LastSelectedPoolDir", "", SettingsFile);
                IsNoRepeat = IniHelper.ReadBool("State", "IsNoRepeat", true, SettingsFile);
                IsHistoryDisabled = IniHelper.ReadBool("State", "IsHistoryDisabled", false, SettingsFile);
                IsAnimationDisabled = IniHelper.ReadBool("State", "IsAnimationDisabled", false, SettingsFile);

                LastMusicPath = IniHelper.ReadValue("Music", "MusicPath", "", SettingsFile);
                IsMusicEnabled = IniHelper.ReadBool("Music", "EnableMusic", false, SettingsFile);
                IsMuted = IniHelper.ReadBool("Music", "IsMuted", false, SettingsFile);
                MusicPlayMode = MusicLibrary.ParseMode(IniHelper.ReadValue("Music", "PlayMode", "single", SettingsFile));
                MuteWhenUnfocused = IniHelper.ReadBool("Music", "MuteWhenUnfocused", true, SettingsFile);
                // ★ 解析失败时回落到默认 50，而不是静默变成 0（0 = 静音，用户会以为「没声音」）
                if (!double.TryParse(IniHelper.ReadValue("Music", "Volume", "50", SettingsFile), out double vol))
                    vol = 50;
                MusicVolume = vol / 100.0;
                // ★ 与音效音量一致：必须夹紧到 [0,1]，否则 MediaPlayer.Volume 会抛异常被吞掉
                if (MusicVolume < 0) MusicVolume = 0;
                if (MusicVolume > 1) MusicVolume = 1;

                double.TryParse(IniHelper.ReadValue("Music", "SoundEffectVolume", "50", SettingsFile), out double sev);
                SoundEffectVolume = sev / 100.0;
                if (SoundEffectVolume < 0) SoundEffectVolume = 0;
                if (SoundEffectVolume > 1) SoundEffectVolume = 1;

                IsSoundEffectMuted = IniHelper.ReadBool("Music", "SoundEffectMuted", false, SettingsFile);

                // 卡池音频：封面视频有声音时是否静音背景音乐
                MuteMusicOnCoverAudio = IniHelper.ReadBool("Music", "MuteMusicOnCoverAudio", true, SettingsFile);
                // 3.76.10：「封面视频音频」默认关闭，只有开启实验性功能后才可能为 true
                ExperimentalCoverAudio = IniHelper.ReadBool("Experimental", "CoverVideoAudio", false, SettingsFile);
                UnlimitedDrawCount = IniHelper.ReadBool("Experimental", "UnlimitedDrawCount", false, SettingsFile);
                SpecialChallenge = IniHelper.ReadBool("Experimental", "SpecialChallenge", false, SettingsFile);
                LolChallenge.ApplySettingsFromIni(SpecialChallenge);
                CoverAudioNoticeDismissed = IniHelper.ReadBool("UI", "CoverAudioNoticeDismissed", false, SettingsFile);
                ThumbOverlayNoticeDismissed = IniHelper.ReadBool("UI", "ThumbOverlayNoticeDismissed", false, SettingsFile);
                // 3.82.1-Snapshot-4：启动遮罩回退开关（默认开启，异常时可在配置文件里关掉）
                StartupOverlayEnabled = IniHelper.ReadBool("UI", "StartupOverlay", true, SettingsFile);
                CoverVideoAudio = ExperimentalCoverAudio
                    && IniHelper.ReadBool("Music", "CoverVideoAudio", false, SettingsFile);

                // 3.77.0-snapshot-4：--mute 启动参数 —— 本次运行静音、背景音乐按关闭处理，
                // 但配置文件里的值先记下来，SaveSettings 时还原，下次启动仍然是用户原来的设置。
                if (MuteOnStartup && !MusicSettingsTouched)
                {
                    _musicEnabledBeforeMute = IsMusicEnabled;
                    _isMutedBeforeMute = IsMuted;
                    IsMusicEnabled = false;
                    IsMuted = true;
                }

                // ★ 功能隐藏
                HideProbabilityOption = IniHelper.ReadBool("UI", "HideProbabilityOption", false, SettingsFile);
                HideAdvancedGacha = IniHelper.ReadBool("UI", "HideAdvancedGacha", false, SettingsFile);
                HideEditPool = IniHelper.ReadBool("UI", "HideEditPool", false, SettingsFile);
                HideOptionSection = IniHelper.ReadBool("UI", "HideOptionSection", false, SettingsFile);
                HideGachaReport = IniHelper.ReadBool("UI", "HideGachaReport", false, SettingsFile);
                HideExperimental = IniHelper.ReadBool("UI", "HideExperimental", false, SettingsFile);
            try
            {
                // 低配模式：配置里没存过就按设备自动判断（虚拟机 / 2 核 4G 默认开启）；
                // LowEndModeExplicitlySet 让欢迎页能区分「用户选过」和「设备默认」。
                string lowEndRaw = IniHelper.ReadValue("UI", "LowEndMode", "", SettingsFile);
                LowEndModeExplicitlySet = !string.IsNullOrWhiteSpace(lowEndRaw);
                LowEndMode = IniHelper.ReadBool("UI", "LowEndMode", IsLowEndDevice, SettingsFile);

                // 欢迎页：默认只在首次运行时出现。也允许在 settings.ini 里手动写
                // [UI] ShowWelcome=true（或旧写法 [State]）强制显示——
                // 以前这里只判断配置文件是否存在，手改的 true 会被直接忽略。
                string welcomeUi = IniHelper.ReadValue("UI", "ShowWelcome", "", SettingsFile);
                string welcomeState = IniHelper.ReadValue("State", "ShowWelcome", "", SettingsFile);
                if (!string.IsNullOrWhiteSpace(welcomeUi))
                    ShowWelcome = IniHelper.ReadBool("UI", "ShowWelcome", false, SettingsFile);
                else if (!string.IsNullOrWhiteSpace(welcomeState))
                    ShowWelcome = IniHelper.ReadBool("State", "ShowWelcome", false, SettingsFile);
                else
                    ShowWelcome = !hadSettingsFile;

                // 没存过该项时按设备能力给默认值：低配默认「加载速度优先」，普通设备默认「流畅优先」
                string renderPref = IniHelper.ReadValue("UI", "RenderPreference", "", SettingsFile);
                if (string.IsNullOrWhiteSpace(renderPref))
                    RenderPreference = LowEndMode ? RenderPreferenceKind.Fast : RenderPreferenceKind.Smooth;
                else
                    RenderPreference = string.Equals(renderPref.Trim(), "fast", StringComparison.OrdinalIgnoreCase)
                        ? RenderPreferenceKind.Fast
                        : RenderPreferenceKind.Smooth;

                // 主页布局：简洁（新）/ 具体（旧），默认简洁；没存过或值不认识都按简洁
                string layout = IniHelper.ReadValue("UI", "MainPageLayout", "compact", SettingsFile);
                MainPageLayout = string.Equals((layout ?? "").Trim(), "detailed", StringComparison.OrdinalIgnoreCase)
                    ? MainPageLayoutKind.Detailed
                    : MainPageLayoutKind.Compact;
            }
            catch { RenderPreference = LowEndMode ? RenderPreferenceKind.Fast : RenderPreferenceKind.Smooth; }
                UseModernContextMenu = IniHelper.ReadValue("UI", "ContextMenuStyle", "modern", SettingsFile) != "legacy";

                // 3.81：卡池列表排序 / 筛选（每个键独立兜底，坏值一律回落默认）
                try
                {
                    PoolSortKey = IniHelper.ReadValue("UI", "PoolSortKey", "name", SettingsFile) ?? "name";
                    PoolSortDescending = IniHelper.ReadBool("UI", "PoolSortDesc", false, SettingsFile);
                    PoolFilterStarred = IniHelper.ReadBool("UI", "PoolFilterStarred", false, SettingsFile);
                    PoolFilterEnabled = IniHelper.ReadBool("UI", "PoolFilterEnabled", true, SettingsFile);

                    int.TryParse(IniHelper.ReadValue("UI", "PoolFilterLocked", "0", SettingsFile), out int lockedMode);
                    PoolFilterLocked = Math.Max(0, Math.Min(2, lockedMode));

                    PoolFilterProbability = IniHelper.ReadBool("UI", "PoolFilterProbability", false, SettingsFile);
                    PoolFilterRules = IniHelper.ReadValue("UI", "PoolFilterRules", "", SettingsFile) ?? "";
                    PoolFilterTime = IniHelper.ReadValue("UI", "PoolFilterTime", "", SettingsFile) ?? "";
                    PoolFilterMonths = IniHelper.ReadValue("UI", "PoolFilterMonths", "", SettingsFile) ?? "";
                    CustomOrderStarTip = IniHelper.ReadBool("UI", "CustomOrderStarTip", true, SettingsFile);
                }
                catch { }

                // 3.82.0-Snapshot-5：常规报告的显示方式（rank / share；旧配置的 list 一律回落 rank）
                string reportMode = IniHelper.ReadValue("UI", "ReportChartMode", "rank", SettingsFile) ?? "rank";
                reportMode = reportMode.Trim().ToLowerInvariant();
                ReportChartMode = reportMode == "share" ? "share" : "rank";

                MainBackgroundBlur = IniHelper.ReadBool("UI", "MainBackgroundBlur", false, SettingsFile);
                if (!double.TryParse(IniHelper.ReadValue("UI", "MainBackgroundBlurRadius", "45", SettingsFile), out MainBackgroundBlurRadius))
                    MainBackgroundBlurRadius = 45;
                if (double.IsNaN(MainBackgroundBlurRadius) || double.IsInfinity(MainBackgroundBlurRadius)) MainBackgroundBlurRadius = 45;
                // 3.75.1：0 = 不模糊，允许存 0
                MainBackgroundBlurRadius = Math.Max(0, Math.Min(100, MainBackgroundBlurRadius));

                // 3.82.1：背景渲染方式（内部回退开关，默认 GPU 合成）
                BlurRenderMode = string.Equals(
                    (IniHelper.ReadValue("UI", "BlurRenderMode", "gpu", SettingsFile) ?? "").Trim(),
                    "cpu30", StringComparison.OrdinalIgnoreCase)
                    ? BlurRenderModeKind.Cpu30
                    : BlurRenderModeKind.Gpu;
                WindowTitleFormat = IniHelper.ReadValue("UI", "WindowTitle", "", SettingsFile) ?? "";

                // 3.82.2-Snapshot-7：记忆窗口大小 / 自定义窗口尺寸。
                try
                {
                    WindowSizeMemory = IniHelper.ReadBool("UI", "WindowSizeMemory", true, SettingsFile);
                    WindowSizeLastWidth = ParseWindowSize(
                        IniHelper.ReadValue("UI", "WindowSizeLastWidth", "0", SettingsFile), 0);
                    WindowSizeLastHeight = ParseWindowSize(
                        IniHelper.ReadValue("UI", "WindowSizeLastHeight", "0", SettingsFile), 0);
                    WindowSizeCustomWidth = Math.Max(300, Math.Min(10000, ParseWindowSize(
                        IniHelper.ReadValue("UI", "WindowSizeCustomWidth", "1000", SettingsFile), 1000)));
                    WindowSizeCustomHeight = Math.Max(200, Math.Min(10000, ParseWindowSize(
                        IniHelper.ReadValue("UI", "WindowSizeCustomHeight", "700", SettingsFile), 700)));
                    WindowSizeLastMaximized = IniHelper.ReadBool("UI", "WindowSizeLastMaximized", false, SettingsFile);
                }
                catch
                {
                    WindowSizeMemory = true;
                    WindowSizeLastWidth = 0;
                    WindowSizeLastHeight = 0;
                    WindowSizeCustomWidth = 1000;
                    WindowSizeCustomHeight = 700;
                    WindowSizeLastMaximized = false;
                }
                // 3.79.0-Snapshot-7：界面语言（语言自称 + 地区，唯一标识 = Language + Region）
                LanguageName = IniHelper.ReadValue("UI", "Language", "简体中文", SettingsFile) ?? "简体中文";
                LanguageRegion = IniHelper.ReadValue("UI", "LanguageRegion", "中国大陆", SettingsFile) ?? "中国大陆";
                // 3.79.0-Snapshot-5：替代语言 + 已询问过的语言文件（避免重复弹「发现新语言」）
                FallbackLanguageName = IniHelper.ReadValue("UI", "FallbackLanguage", "简体中文", SettingsFile) ?? "简体中文";
                FallbackLanguageRegion = IniHelper.ReadValue("UI", "FallbackLanguageRegion", "中国大陆", SettingsFile) ?? "中国大陆";
                LocalizationService.FileChoices.Clear();
                string choicesRaw = IniHelper.ReadValue("UI", "LanguageFileChoices", "", SettingsFile) ?? "";
                foreach (var pair in choicesRaw.Split(';', StringSplitOptions.RemoveEmptyEntries))
                {
                    int eq = pair.IndexOf('=');
                    if (eq <= 0 || eq >= pair.Length - 1) continue;
                    try
                    {
                        string key = Uri.UnescapeDataString(pair.Substring(0, eq));
                        string path = Uri.UnescapeDataString(pair.Substring(eq + 1));
                        if (key.Length > 0 && path.Length > 0) LocalizationService.FileChoices[key] = path;
                    }
                    catch { }
                }
                SeenLanguageFiles.Clear();
                string seenRaw = IniHelper.ReadValue("UI", "SeenLanguageFiles", "", SettingsFile) ?? "";
                foreach (var pair in seenRaw.Split(';', StringSplitOptions.RemoveEmptyEntries))
                {
                    int bar = pair.LastIndexOf('|');
                    if (bar <= 0 || bar >= pair.Length - 1) continue;
                    SeenLanguageFiles[pair.Substring(0, bar)] = pair.Substring(bar + 1);
                }

            // diagnostic: RS_TITLE_TAG lets a test build stamp its title, so a stale exe is obvious
            // format: <app name> <version> <tag>
            var titleTag = Environment.GetEnvironmentVariable("RS_TITLE_TAG");
            if (!string.IsNullOrWhiteSpace(titleTag))
                WindowTitleFormat = WindowTitleFormatter.DefaultTitle + " {version} " + titleTag.Trim();
                // F12 临时显示状态不保存，每次启动重置
                IsHiddenRevealed = false;

                string configSignature = string.Join(" | ", SearchDirectories) + "|" + ResourcesDir + "|" + ScreenshotDir
                + "|" + ThemeManager.Mode + "|" + UseModernContextMenu + "|" + LastSelectedPoolName;
            if (!string.Equals(configSignature, _lastLoggedConfigSignature, StringComparison.Ordinal))
            {
                _lastLoggedConfigSignature = configSignature;
                RuntimeLog.Info($"配置加载：卡池目录={string.Join(" | ", SearchDirectories)}；资源目录={ResourcesDir}；截图目录={ScreenshotDir}；主题={ThemeManager.Mode}；右键菜单={(UseModernContextMenu ? "现代" : "经典")}；最近卡池={LastSelectedPoolName}");
            }

                if (!_deviceInfoLogged)
                {
                    _deviceInfoLogged = true;
                    try
                    {
                        long availableMb = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024 * 1024);
                        RuntimeLog.Info($"设备评估：{Environment.ProcessorCount} 核，可用内存 {availableMb} MB，低配={IsLowEndDevice}");
                    }
                    catch { }
                }
                CollectStartupErrors();

                try
                {
                    var probe = new FileInfo(SettingsFile);
                    _settingsFileWriteUtc = probe.Exists ? probe.LastWriteTimeUtc : DateTime.MinValue;
                    _settingsFileLength = probe.Exists ? probe.Length : -1;
                    _settingsLoadedOnce = true;
                }
                catch { }

                startupWatch.Stop();
                if (EnableStartupProbe)
                    RuntimeLog.Info($"[Startup] LoadSettings={startupWatch.ElapsedMilliseconds}ms");
            }
            catch (Exception ex)
            {
                RuntimeLog.Error(ex, "LoadSettings 失败");
                System.Diagnostics.Debug.WriteLine("LoadSettings Error: " + ex.Message);
            }
        }

        /// <summary>启动时只检查并记录问题，不创建任何目录。</summary>
        private static void CollectStartupErrors()
        {
            try
            {
                foreach (var dir in SearchDirectories)
                {
                    if (!Directory.Exists(dir))
                    {
                        // 首次启动或目录尚未创建：不弹窗，创建卡池 / 导入资源后再生成
                        continue;
                    }

                    if (!IsDirectoryWritable(dir, createIfMissing: false))
                    {
                        AddStartupError(LocalizationService.Format("App.Error.Startup.PoolDirReadWriteFormat", dir));
                        continue;
                    }

                    try { Directory.EnumerateDirectories(dir).Take(1).ToList(); }
                    catch (Exception ex) { AddStartupError(LocalizationService.Format("App.Error.Startup.PoolDirReadFailedFormat", dir, ex.Message)); }
                }

                if (!Directory.Exists(ResourcesDir))
                {
                    // 资源目录在首次导入音频时自动创建，不在启动阶段报错
                }
                else
                {
                    if (!IsDirectoryWritable(ResourcesDir, createIfMissing: false))
                        AddStartupError(LocalizationService.Format("App.Error.Startup.ResDirReadWriteFormat", ResourcesDir));

                    try { Directory.EnumerateFiles(ResourcesDir, "*", SearchOption.TopDirectoryOnly).Take(1).ToList(); }
                    catch (Exception ex) { AddStartupError(LocalizationService.Format("App.Error.Startup.ResDirReadFailedFormat", ResourcesDir, ex.Message)); }
                }

                if (Directory.Exists(ResourcesDir) && !string.IsNullOrEmpty(LastMusicPath))
                {
                    string fullMusicPath = Path.IsPathRooted(LastMusicPath)
                        ? LastMusicPath
                        : Path.Combine(ResourcesDir, LastMusicPath);
                    if (!File.Exists(fullMusicPath))
                        AddStartupError(LocalizationService.Format("App.Error.Startup.MusicMissingFormat", fullMusicPath));
                }
            }
            catch (Exception ex)
            {
                AddStartupError(LocalizationService.Format("App.Error.Startup.GenericFormat", ex.Message));
            }
        }

        private static void AddStartupError(string message)
        {
            if (string.IsNullOrWhiteSpace(message)) return;
            RuntimeLog.Error(message);
            if (!StartupErrors.Contains(message)) StartupErrors.Add(message);
        }

        public static void SaveSettings()
        {
            var saveWatch = System.Diagnostics.Stopwatch.StartNew();
            // 3.82.1：整段保存合并为一次读 + 一次写（原先每个键都整文件读改写 + File.Replace）
            IniHelper.BeginBatch(SettingsFile);
            try
            {
                RuntimeLog.Info("保存设置");
                if (!Directory.Exists(AppDataDir)) Directory.CreateDirectory(AppDataDir);

                SearchDirectories = SearchDirectories
                    .Where(d => IsValidDirectoryPath(d))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                if (SearchDirectories.Count == 0)
                {
                    // ★ 保存默认路径即可，不在这里创建目录
                    SearchDirectories.Add(Path.Combine(BaseDir, "SelectBox"));
                }

                // 3.74.1：允许「未设置资源目录」——用户清空后保持空，不再自动填回默认目录
                if (!string.IsNullOrWhiteSpace(ResourcesDir) && !IsValidDirectoryPath(ResourcesDir))
                    ResourcesDir = Path.Combine(BaseDir, "Resources");
                if (string.IsNullOrWhiteSpace(ScreenshotDir))
                    ScreenshotDir = GetDefaultScreenshotDir();

                IniHelper.WriteValue("Paths", "SearchDirectories", string.Join(";", SearchDirectories), SettingsFile);
                IniHelper.WriteValue("Paths", "ResourceDir", ResourcesDir, SettingsFile);
                IniHelper.WriteValue("Paths", "ScreenshotDir", ScreenshotDir, SettingsFile);
                IniHelper.WriteBool("UI", "LowEndMode", LowEndMode, SettingsFile);
                IniHelper.WriteValue("State", "LastSelectedPool", LastSelectedPoolName ?? "", SettingsFile);
                IniHelper.WriteValue("State", "LastSelectedPoolDir", LastSelectedPoolDir ?? "", SettingsFile);
                IniHelper.WriteBool("State", "IsNoRepeat", IsNoRepeat, SettingsFile);
                IniHelper.WriteBool("State", "IsHistoryDisabled", IsHistoryDisabled, SettingsFile);
                IniHelper.WriteBool("State", "IsAnimationDisabled", IsAnimationDisabled, SettingsFile);
                IniHelper.WriteValue("Music", "MusicPath", LastMusicPath ?? "", SettingsFile);
                IniHelper.WriteValue("Music", "PlayMode", MusicLibrary.ModeToValue(MusicPlayMode), SettingsFile);

                // 3.77.0-snapshot-4：--mute 只影响本次运行，写配置时把用户原来的开关还原回去
                bool musicEnabledToSave = IsMusicEnabled;
                bool mutedToSave = IsMuted;
                if (MuteOnStartup && !MusicSettingsTouched)
                {
                    musicEnabledToSave = _musicEnabledBeforeMute;
                    mutedToSave = _isMutedBeforeMute;
                }

                IniHelper.WriteBool("Music", "EnableMusic", musicEnabledToSave, SettingsFile);
                IniHelper.WriteBool("Music", "IsMuted", mutedToSave, SettingsFile);
            IniHelper.WriteBool("Music", "MuteWhenUnfocused", MuteWhenUnfocused, SettingsFile);
                IniHelper.WriteValue("Music", "Volume", ((int)(MusicVolume * 100)).ToString(), SettingsFile);
                IniHelper.WriteValue("Music", "SoundEffectVolume", ((int)(SoundEffectVolume * 100)).ToString(), SettingsFile);
                IniHelper.WriteBool("Music", "SoundEffectMuted", IsSoundEffectMuted, SettingsFile);
                IniHelper.WriteBool("Music", "MuteMusicOnCoverAudio", MuteMusicOnCoverAudio, SettingsFile);
                IniHelper.WriteBool("Experimental", "CoverVideoAudio", ExperimentalCoverAudio, SettingsFile);
                IniHelper.WriteBool("Experimental", "UnlimitedDrawCount", UnlimitedDrawCount, SettingsFile);
                SpecialChallenge = LolChallenge.PersistedValue;
                IniHelper.WriteBool("Experimental", "SpecialChallenge", SpecialChallenge, SettingsFile);
                IniHelper.WriteBool("UI", "CoverAudioNoticeDismissed", CoverAudioNoticeDismissed, SettingsFile);
                IniHelper.WriteBool("UI", "ThumbOverlayNoticeDismissed", ThumbOverlayNoticeDismissed, SettingsFile);
                IniHelper.WriteBool("Music", "CoverVideoAudio", CoverVideoAudio, SettingsFile);

                // ★ 功能隐藏
                IniHelper.WriteBool("UI", "HideProbabilityOption", HideProbabilityOption, SettingsFile);
                IniHelper.WriteBool("UI", "HideAdvancedGacha", HideAdvancedGacha, SettingsFile);
                IniHelper.WriteBool("UI", "HideEditPool", HideEditPool, SettingsFile);
                IniHelper.WriteBool("UI", "HideOptionSection", HideOptionSection, SettingsFile);
            IniHelper.WriteBool("UI", "HideGachaReport", HideGachaReport, SettingsFile);
            IniHelper.WriteBool("UI", "HideExperimental", HideExperimental, SettingsFile);
            try
            {
                IniHelper.WriteValue("UI", "RenderPreference",
                    RenderPreference == RenderPreferenceKind.Fast ? "fast" : "smooth", SettingsFile);
                IniHelper.WriteValue("UI", "MainPageLayout",
                    MainPageLayout == MainPageLayoutKind.Detailed ? "detailed" : "compact", SettingsFile);
            }
            catch { }
                IniHelper.WriteValue("UI", "ContextMenuStyle", UseModernContextMenu ? "modern" : "legacy", SettingsFile);

                // 3.81：卡池列表排序 / 筛选
                try
                {
                    IniHelper.WriteValue("UI", "PoolSortKey", string.IsNullOrWhiteSpace(PoolSortKey) ? "name" : PoolSortKey, SettingsFile);
                    IniHelper.WriteBool("UI", "PoolSortDesc", PoolSortDescending, SettingsFile);
                    IniHelper.WriteBool("UI", "PoolFilterStarred", PoolFilterStarred, SettingsFile);
                    IniHelper.WriteBool("UI", "PoolFilterEnabled", PoolFilterEnabled, SettingsFile);
                    IniHelper.WriteValue("UI", "PoolFilterLocked",
                        Math.Max(0, Math.Min(2, PoolFilterLocked)).ToString(), SettingsFile);
                    IniHelper.WriteBool("UI", "PoolFilterProbability", PoolFilterProbability, SettingsFile);
                    IniHelper.WriteValue("UI", "PoolFilterRules", PoolFilterRules ?? "", SettingsFile);
                    IniHelper.WriteValue("UI", "PoolFilterTime", PoolFilterTime ?? "", SettingsFile);
                    IniHelper.WriteValue("UI", "PoolFilterMonths", PoolFilterMonths ?? "", SettingsFile);
                    IniHelper.WriteBool("UI", "CustomOrderStarTip", CustomOrderStarTip, SettingsFile);
                }
                catch { }
                // 3.82.0-Snapshot-5：常规报告显示方式（rank / share）
                IniHelper.WriteValue("UI", "ReportChartMode", ReportChartMode == "share" ? "share" : "rank", SettingsFile);
                IniHelper.WriteValue("UI", "Language", LanguageName ?? "简体中文", SettingsFile);
                IniHelper.WriteValue("UI", "LanguageRegion", LanguageRegion ?? "中国大陆", SettingsFile);
                IniHelper.WriteValue("UI", "FallbackLanguage", FallbackLanguageName ?? "简体中文", SettingsFile);
                IniHelper.WriteValue("UI", "FallbackLanguageRegion", FallbackLanguageRegion ?? "中国大陆", SettingsFile);
                var sbChoices = new System.Text.StringBuilder();
                foreach (var kv in LocalizationService.FileChoices)
                {
                    if (sbChoices.Length > 0) sbChoices.Append(';');
                    sbChoices.Append(Uri.EscapeDataString(kv.Key)).Append('=').Append(Uri.EscapeDataString(kv.Value));
                }
                IniHelper.WriteValue("UI", "LanguageFileChoices", sbChoices.ToString(), SettingsFile);
                var sbSeen = new System.Text.StringBuilder();
                foreach (var kv in SeenLanguageFiles)
                {
                    if (sbSeen.Length > 0) sbSeen.Append(';');
                    sbSeen.Append(kv.Key).Append('|').Append(kv.Value);
                }
                IniHelper.WriteValue("UI", "SeenLanguageFiles", sbSeen.ToString(), SettingsFile);
                IniHelper.WriteBool("UI", "MainBackgroundBlur", MainBackgroundBlur, SettingsFile);
                IniHelper.WriteValue("UI", "MainBackgroundBlurRadius",
                    ((int)Math.Round(Math.Max(0, Math.Min(100, MainBackgroundBlurRadius)))).ToString(), SettingsFile);
                IniHelper.WriteValue("UI", "BlurRenderMode",
                    BlurRenderMode == BlurRenderModeKind.Cpu30 ? "cpu30" : "gpu", SettingsFile);
                IniHelper.WriteValue("UI", "WindowTitle", WindowTitleFormat ?? "", SettingsFile);
                // 3.82.2-Snapshot-7：记忆窗口大小 / 自定义窗口尺寸。
                IniHelper.WriteBool("UI", "WindowSizeMemory", WindowSizeMemory, SettingsFile);
                IniHelper.WriteValue("UI", "WindowSizeLastWidth",
                    ((int)Math.Round(Math.Max(0, WindowSizeLastWidth))).ToString(), SettingsFile);
                IniHelper.WriteValue("UI", "WindowSizeLastHeight",
                    ((int)Math.Round(Math.Max(0, WindowSizeLastHeight))).ToString(), SettingsFile);
                IniHelper.WriteValue("UI", "WindowSizeCustomWidth",
                    ((int)Math.Round(Math.Max(300, WindowSizeCustomWidth))).ToString(), SettingsFile);
                IniHelper.WriteValue("UI", "WindowSizeCustomHeight",
                    ((int)Math.Round(Math.Max(200, WindowSizeCustomHeight))).ToString(), SettingsFile);
                IniHelper.WriteBool("UI", "WindowSizeLastMaximized", WindowSizeLastMaximized, SettingsFile);
                // 3.74.1：欢迎页只有第一次（或手动写 ShowWelcome=true）才出现；用户点「开始使用」后
                // 这里会把 false 落盘，避免下次启动又被弹出
                IniHelper.WriteBool("UI", "ShowWelcome", ShowWelcome, SettingsFile);
            }
            catch (Exception ex)
            {
                ConfigInitError = ex.Message;
                RuntimeLog.Error(ex, "SaveSettings 失败");
                System.Diagnostics.Debug.WriteLine("SaveSettings Error: " + ex.Message);
            }
            finally
            {
                // 3.82.1：批次结束才真正写盘，耗时口径包含写盘
                IniHelper.EndBatch();
                saveWatch.Stop();
                if (EnableStartupProbe)
                    RuntimeLog.Info($"[Startup] SaveSettings={saveWatch.ElapsedMilliseconds}ms");
            }
        }
    }
}
