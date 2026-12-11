using System;
using System.Windows;

namespace RandomDrawer
{
    /// <summary>
    /// 抽取流程中的通用校验与交互辅助。
    /// </summary>
    public static class DrawFlowHelper
    {
        /// <summary>
        /// 3.81.2-Snapshot-3：开启「无上限抽取」且禁用历史记录时的输入次数上限（1,000,000）。
        /// 禁用历史时没有落盘记录，超过该值的抽取无法保留，因此直接拒绝。
        /// 启用历史记录时仍允许旧版的 2,147,483,647 次（见 <see cref="GetDrawCountLimit"/>）。
        /// </summary>
        public const int MaxUnlimitedDrawCount = UnlimitedDrawEngine.MaxKeptResults;

        /// <summary>
        /// 当前单次抽取上限：
        /// · 未开启「无上限抽取」→ 9,999；
        /// · 开启 + 禁用历史记录 → 1,000,000；
        /// · 开启 + 启用历史记录 → int.MaxValue（旧版上限，2,147,483,647）。
        /// </summary>
        public static int GetDrawCountLimit()
        {
            if (!App.UnlimitedDrawCount) return 9999;
            return App.IsHistoryDisabled ? MaxUnlimitedDrawCount : int.MaxValue;
        }
        /// <summary>
        /// 检查"不重复抽取"下剩余可抽取对象数量，并在越界时进行交互。
        ///
        /// · noRepeat=false 或启用了高级规则 → 直接返回 requestedCount；
        /// · remaining ≤ 0 → 弹"已抽完"，用户选"是"则重置并返回 pool.Items.Count，否则返回 null；
        /// · requestedCount &gt; remaining → 弹"超过可抽取数量"，用户选"继续抽取"则返回 remaining，否则返回 null。
        /// </summary>
        /// <returns>返回 null 表示用户取消；否则返回实际应抽取的数量。</returns>
        public static int? CheckAndAdjustCount(
            Window owner, PoolInfo pool, DrawEngine engine, bool noRepeat, int requestedCount)
        {
            if (pool == null || engine == null) return requestedCount;
            if (!noRepeat) return requestedCount;

            // 高级规则激活时不重复抽取无意义
            try
            {
                if (engine.HasActiveGachaStrategy(pool.Dir)) return requestedCount;
            }
            catch { }

            int remaining = pool.Items.Count - engine.DrawnCount;

            if (remaining <= 0)
            {
                var r = CustomMessageBox.Show(owner,
                    LocalizationService.Get("DrawFlow.ExhaustedBody"),
                    LocalizationService.Get("DrawFlow.ExhaustedTitle"),
                    MessageBoxButton.YesNo, MessageBoxImage.Question, yesText: LocalizationService.Get("DrawFlow.Reset"), noText: LocalizationService.Get("Dialogs.Common.Cancel"), yesIcon: "\uE72C");

                if (r != MessageBoxResult.Yes) return null;

                engine.ResetDrawnIndices();
                engine.ResetGachaState(pool.Dir);
                remaining = pool.Items.Count;
            }

            if (requestedCount > remaining)
            {
                var r = CustomMessageBox.ShowCustom(owner,
                    LocalizationService.Format("DrawFlow.OverLimitFormat", requestedCount, remaining),
                    LocalizationService.Get("DrawFlow.OverLimitTitle"),
                    LocalizationService.Get("DrawFlow.Continue"), "\uE72A",
                    LocalizationService.Get("Dialogs.Common.Cancel"), "\uE711",
                    MessageBoxImage.Warning);

                if (r != MessageBoxResult.Yes) return null;

                return remaining;
            }

            return requestedCount;
        }

        /// <summary>
        /// 3.81.2-Snapshot-1：历史记录禁用且抽取次数超过内存明细上限时，需要先提示。
        /// 纯判定，供 UI 与冒烟测试共用。
        /// </summary>
        public static bool ShouldWarnHistoryOverflow(bool historyDisabled, int count)
            => historyDisabled && count > MaxUnlimitedDrawCount;

        /// <summary>
        /// 3.81.2-Snapshot-1：历史禁用且超过 100 万次时，提示“超出部分与离开后的明细无法恢复”。
        /// 返回 false 表示用户取消。
        /// </summary>
        public static bool ConfirmHistoryDisabledOverflow(Window owner, int count)
        {
            if (!ShouldWarnHistoryOverflow(App.IsHistoryDisabled, count)) return true;

            var result = CustomMessageBox.ShowCustom(
                owner,
                LocalizationService.Format(
                    "DrawFlow.HistoryOverflowFormat", count, MaxUnlimitedDrawCount),
                LocalizationService.Get("DrawFlow.HistoryOverflowTitle"),
                LocalizationService.Get("DrawFlow.HistoryOverflowContinue"), "\uE72A",
                LocalizationService.Get("Dialogs.Common.Cancel"), "\uE711",
                MessageBoxImage.Warning);

            return result == MessageBoxResult.Yes;
        }
    }
}
