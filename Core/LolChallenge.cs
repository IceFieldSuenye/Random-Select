using System;

namespace RandomDrawer
{
    /// <summary>
    /// 3.78.0-Snapshot-1：4 月 1 日的「特殊挑战」状态。
    ///
    /// 这里只保存「本次运行」的开关与完成状态，不碰界面；界面通过 LolChanged 消息刷新。
    /// 配置里的开关由 App 读写（[Experimental] SpecialChallenge），默认关闭。
    /// </summary>
    public static class LolChallenge
    {
        /// <summary>挑战激活时替换默认窗口标题。</summary>
        public static string Title => LocalizationService.Get("Main.Lol.Title");

        /// <summary>4 月 1 日启动时的顶部气泡文案。</summary>
        public static string NoticeText => LocalizationService.Get("Main.Lol.NoticeText");

        /// <summary>点「投降」后的提示文案。</summary>
        public static string SurrenderText => LocalizationService.Get("Main.Lol.SurrenderText");

        /// <summary>启动参数：主动触发本次挑战。</summary>
        public const string StartArgument = "--fool";

        private static bool _switchTouched;
        private static bool _persistedBeforeForced;
        private static bool _openOptionsRequested;

        /// <summary>本次启动日期是不是 4 月 1 日（启动时算一次，跨天不重算）。</summary>
        public static bool IsLolDay { get; private set; }

        /// <summary>是否由 --fool 主动触发。</summary>
        public static bool ForcedByArgument { get; private set; }

        /// <summary>当前生效的开关（--fool 会在本次运行强制打开）。</summary>
        public static bool Enabled { get; private set; }

        /// <summary>本次运行是否已经结束过挑战（投降或点中按钮）。</summary>
        public static bool HasCompletedThisRun { get; private set; }

        /// <summary>4 月 1 日或 --fool 启动：选项页要显示「？？？」卡片。</summary>
        public static bool IsAvailable => IsLolDay || ForcedByArgument;

        /// <summary>挑战是否真正在跑：日期/参数可用、开关打开、本次还没结束。</summary>
        public static bool IsActive => IsAvailable && Enabled && !HasCompletedThisRun;

        /// <summary>启动气泡是否已经弹过（每次运行最多一次）。</summary>
        public static bool NotificationShownThisRun { get; private set; }

        /// <summary>本次启动前配置里的原始值；--fool 未手动改开关时保存这个值。</summary>
        public static bool PersistedValue =>
            ForcedByArgument && !_switchTouched ? _persistedBeforeForced : Enabled;

        /// <summary>在解析启动参数、读取配置之前登记 --fool。</summary>
        public static void MarkForcedByArgument()
        {
            ForcedByArgument = true;
        }

        /// <summary>读取配置后同步开关；--fool 在用户没有手动改过时保持打开。</summary>
        public static void ApplySettingsFromIni(bool enabled)
        {
            _persistedBeforeForced = enabled;
            if (_switchTouched) return;
            Enabled = ForcedByArgument || enabled;
        }

        /// <summary>启动时算一次日期；配置已经读完，不能覆盖用户手动改过的开关。</summary>
        public static void InitializeForLaunch(DateTime now)
        {
            IsLolDay = now.Month == 4 && now.Day == 1;
            if (ForcedByArgument && !_switchTouched) Enabled = true;
        }

        /// <summary>用户在选项页切换开关。</summary>
        public static void SetEnabled(bool enabled)
        {
            _switchTouched = true;
            Enabled = enabled;
        }

        /// <summary>挑战结束：本次运行不再触发，开关保持持久化状态。</summary>
        public static void CompleteThisRun()
        {
            HasCompletedThisRun = true;
        }

        /// <summary>弹启动气泡之前调用；每次运行只返回一次 true。</summary>
        public static bool TryTakeLaunchNotice()
        {
            if (!IsAvailable || HasCompletedThisRun || NotificationShownThisRun) return false;
            NotificationShownThisRun = true;
            return true;
        }

        /// <summary>点击气泡后请求选项页切到「系统」并定位「？？？」卡片。</summary>
        public static void RequestOpenOptionsCard()
        {
            _openOptionsRequested = true;
        }

        /// <summary>选项页消费一次定位请求。</summary>
        public static bool ConsumeOpenOptionsCardRequest()
        {
            bool requested = _openOptionsRequested;
            _openOptionsRequested = false;
            return requested;
        }

        /// <summary>冒烟测试用：把静态状态恢复成初始值。</summary>
        public static void ResetForTests()
        {
            IsLolDay = false;
            ForcedByArgument = false;
            Enabled = false;
            HasCompletedThisRun = false;
            NotificationShownThisRun = false;
            _switchTouched = false;
            _persistedBeforeForced = false;
            _openOptionsRequested = false;
        }
    }
}