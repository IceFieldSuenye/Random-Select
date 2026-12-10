using System;
using System.Collections.Generic;

namespace RandomDrawer
{
    /// <summary>卡池列表排序键（3.81 已取消「按对象数」「按已抽次数」）。</summary>
    public enum PoolSortKey
    {
        Name = 0,
        LastUsed = 1,
        Modified = 2,
        Custom = 3
    }

    /// <summary>3.81：按「抽取记录时间」筛选（多选 = 并集；None = 不限）。</summary>
    [Flags]
    public enum PoolTimeFilter
    {
        None = 0,
        Today = 1,
        Yesterday = 2,
        Within7Days = 4,
        Within30Days = 8
    }

    /// <summary>抽卡规则筛选（多选 = 并集；原来的「仅启用高级规则」细分成了具体预设 + 普通抽取）。</summary>
    [Flags]
    public enum PoolRuleFilter
    {
        None = 0,
        StarRail = 1,
        BAOld = 2,
        BANew = 4,
        Plain = 8
    }

    /// <summary>卡池列表的搜索 / 排序 / 筛选条件。除搜索词外都可序列化到 settings.ini。</summary>
    public sealed class PoolListFilter
    {
        public string Query = "";
        public PoolSortKey SortKey = PoolSortKey.Name;
        public bool SortDescending;

        /// <summary>3.81：筛选总开关。关闭时忽略下面所有筛选条件（搜索词仍然生效）。</summary>
        public bool Enabled = true;

        public bool OnlyStarred;
        /// <summary>只看已加密。<see cref="OnlyUnlocked"/> 也为真时等价于「不限」。</summary>
        public bool OnlyLocked;
        /// <summary>只看未加密。两个都不勾 = 不限；两个都勾 = 也不限（两个状态都通过）。</summary>
        public bool OnlyUnlocked;
        public bool OnlyProbability;
        public PoolRuleFilter Rules = PoolRuleFilter.None;
        /// <summary>按抽取记录时间筛选（今天 / 昨天 / 7 天内 / 30 天内）。</summary>
        public PoolTimeFilter Time = PoolTimeFilter.None;
        /// <summary>按月份筛选（格式 yyyy-MM，如 2026-12），与 Time 之间是并集。</summary>
        public readonly List<string> Months = new List<string>();

        /// <summary>旧设置键 [UI] PoolFilterLocked 的兼容视图：0 不限 / 1 仅已加密 / 2 仅未加密。</summary>
        public int LockedMode
        {
            get => OnlyLocked && !OnlyUnlocked ? 1 : (!OnlyLocked && OnlyUnlocked ? 2 : 0);
            set
            {
                OnlyLocked = value == 1;
                OnlyUnlocked = value == 2;
            }
        }

        public bool HasQuery => !string.IsNullOrWhiteSpace(Query);

        public bool HasConditions =>
            HasQuery || OnlyStarred || OnlyLocked || OnlyUnlocked || OnlyProbability
            || Rules != PoolRuleFilter.None || Time != PoolTimeFilter.None || Months.Count > 0;

        /// <summary>3.81：复制筛选条件（不含搜索词，搜索由输入框实时控制）。</summary>
        public void CopyFrom(PoolListFilter other)
        {
            if (other == null) return;
            SortKey = other.SortKey;
            SortDescending = other.SortDescending;
            Enabled = other.Enabled;
            OnlyStarred = other.OnlyStarred;
            OnlyLocked = other.OnlyLocked;
            OnlyUnlocked = other.OnlyUnlocked;
            OnlyProbability = other.OnlyProbability;
            Rules = other.Rules;
            Time = other.Time;
            Months.Clear();
            Months.AddRange(other.Months);
        }

        public PoolListFilter Clone()
        {
            var copy = new PoolListFilter();
            copy.CopyFrom(this);
            copy.Query = Query;
            return copy;
        }

        /// <summary>清空筛选条件（含搜索词），不动排序。</summary>
        public void Reset()
        {
            Query = "";
            OnlyStarred = false;
            OnlyLocked = false;
            OnlyUnlocked = false;
            OnlyProbability = false;
            Rules = PoolRuleFilter.None;
            Time = PoolTimeFilter.None;
            Months.Clear();
        }
    }

    /// <summary>
    /// 卡池列表的过滤 + 排序：纯函数，不碰 UI、不读盘，可直接单测。
    /// </summary>
    public static class PoolListQuery
    {
        /// <summary>收藏置顶以外，按选定键排序。</summary>
        public static List<int> Apply(
            IReadOnlyList<PoolInfo> allPools,
            IReadOnlyDictionary<string, PoolListMeta> meta,
            PoolListFilter filter)
        {
            var result = new List<int>(allPools?.Count ?? 0);
            if (allPools == null || allPools.Count == 0) return result;

            filter ??= new PoolListFilter();

            var words = SplitQuery(filter.Query);

            for (int i = 0; i < allPools.Count; i++)
            {
                var pool = allPools[i];
                if (pool == null) continue;
                if (Matches(pool, PoolListMeta.Find(meta, pool.Dir), filter, words)) result.Add(i);
            }

            result.Sort((a, b) => Compare(a, b, allPools, meta, filter));
            return result;
        }

        /// <summary>搜索词是否命中（只看卡池显示名）。空串 / 全空白 = 命中。</summary>
        public static bool MatchesQuery(PoolInfo pool, string query)
        {
            var words = SplitQuery(query);
            if (words.Count == 0) return true;
            return MatchesWords(pool, words);
        }

        private static bool MatchesWords(PoolInfo pool, List<string> words)
        {
            // 只搜卡池显示名（Q1）——不去读卡池内容，锁定池也就不会「搜不到」
            string name = pool?.UniqueName ?? pool?.Name ?? "";
            foreach (string word in words)
            {
                if (name.IndexOf(word, StringComparison.CurrentCultureIgnoreCase) < 0) return false;
            }
            return true;
        }
        /// <summary>把搜索词拆成关键词（空格 / 全角空格分隔，全部命中才算命中）。</summary>
        public static List<string> SplitQuery(string query)
        {
            var words = new List<string>();
            if (string.IsNullOrWhiteSpace(query)) return words;

            foreach (string part in query.Split(new[] { ' ', '\t', '\u3000' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string word = part.Trim();
                if (word.Length > 0) words.Add(word);
            }
            return words;
        }

        private static bool Matches(PoolInfo pool, PoolListMeta meta, PoolListFilter filter, List<string> words)
        {
            if (words != null && words.Count > 0 && !MatchesWords(pool, words)) return false;

            // 3.81：筛选总开关关闭时，只保留搜索词过滤
            if (!filter.Enabled) return true;

            if (filter.OnlyStarred && (meta == null || !meta.Starred)) return false;

            // 两项都不勾 = 不限；只勾一项 = 只看那一项；两项都勾 = 不限（至少匹配一个勾选项）
            if (filter.OnlyLocked || filter.OnlyUnlocked)
            {
                bool pass = (filter.OnlyLocked && pool.IsLocked)
                            || (filter.OnlyUnlocked && !pool.IsLocked);
                if (!pass) return false;
            }

            if (filter.OnlyProbability && !pool.HasProbability) return false;

            if (filter.Rules != PoolRuleFilter.None && (RuleOf(meta) & filter.Rules) == 0) return false;

            if (!MatchesTime(meta, filter)) return false;

            return true;
        }

        /// <summary>meta.GachaPreset → 规则位。未启用 = 普通抽取。</summary>
        public static PoolRuleFilter RuleOf(PoolListMeta? meta)
        {
            if (meta == null || !meta.GachaEnabled) return PoolRuleFilter.Plain;

            switch (meta.GachaPreset)
            {
                case "崩坏：星穹铁道": return PoolRuleFilter.StarRail;
                case "蔚蓝档案（旧）": return PoolRuleFilter.BAOld;
                case "蔚蓝档案（新）": return PoolRuleFilter.BANew;
                default: return PoolRuleFilter.Plain;
            }
        }

        /// <summary>
        /// 3.81.1：卡池「最近使用」时间基准 —— 优先 pool_list.ini 的最近使用时间，
        /// 旧数据没有这个值时退回最近抽取时间，再退回创建 / 修改时间。
        /// </summary>
        public static DateTime BaseTimeOf(PoolListMeta meta)
        {
            if (meta == null) return DateTime.MinValue;

            // LastUsedTicks 由 DateTime.UtcNow.Ticks 写入，必须按 UTC 转本地，
            // 否则东八区会把「今天凌晨」算到前一天。
            if (meta.LastUsedTicks > 0) return UtcTicksToLocal(meta.LastUsedTicks);
            if (meta.LastDrawTicks > 0) return LocalTicks(meta.LastDrawTicks);
            if (meta.CreatedTicks > 0) return LocalTicks(meta.CreatedTicks);
            if (meta.DirWriteTicks > 0) return UtcTicksToLocal(meta.DirWriteTicks);
            return DateTime.MinValue;
        }

        private static DateTime LocalTicks(long ticks)
        {
            try { return new DateTime(ticks); }
            catch { return DateTime.MinValue; }
        }

        private static DateTime UtcTicksToLocal(long ticks)
        {
            try { return new DateTime(ticks, DateTimeKind.Utc).ToLocalTime(); }
            catch { return DateTime.MinValue; }
        }

        /// <summary>按时间筛选：今天 / 昨天 / 7 天内 / 30 天内 / 指定月份，全部选项之间取并集。</summary>
        public static bool MatchesTime(PoolListMeta? meta, PoolListFilter filter)
        {
            if (filter == null) return true;
            if (filter.Time == PoolTimeFilter.None && filter.Months.Count == 0) return true;
            if (meta == null) return false;

            DateTime baseTime = BaseTimeOf(meta);
            if (baseTime == DateTime.MinValue) return false;

            DateTime today = DateTime.Today;
            DateTime date = baseTime.Date;

            if ((filter.Time & PoolTimeFilter.Today) != 0 && date == today) return true;
            if ((filter.Time & PoolTimeFilter.Yesterday) != 0 && date == today.AddDays(-1)) return true;
            if ((filter.Time & PoolTimeFilter.Within7Days) != 0 && date >= today.AddDays(-6) && date <= today) return true;
            if ((filter.Time & PoolTimeFilter.Within30Days) != 0 && date >= today.AddDays(-29) && date <= today) return true;

            if (filter.Months.Count > 0)
            {
                string month = baseTime.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);
                if (filter.Months.Contains(month)) return true;
            }

            return false;
        }

        private static int Compare(
            int ia, int ib,
            IReadOnlyList<PoolInfo> allPools,
            IReadOnlyDictionary<string, PoolListMeta> meta,
            PoolListFilter filter)
        {
            if (ia == ib) return 0;

            var pa = allPools[ia];
            var pb = allPools[ib];
            var ma = PoolListMeta.Find(meta, pa.Dir);
            var mb = PoolListMeta.Find(meta, pb.Dir);

            string nameA = ma?.SortName ?? pa.Name ?? pa.UniqueName ?? "";
            string nameB = mb?.SortName ?? pb.Name ?? pb.UniqueName ?? "";

            // 收藏置顶：只对所有「非自定义」排序生效；升序 / 降序只作用于组内
            if (filter.SortKey != PoolSortKey.Custom)
            {
                bool starA = ma?.Starred ?? false;
                bool starB = mb?.Starred ?? false;
                if (starA != starB) return starA ? -1 : 1;
            }

            int primary = filter.SortKey switch
            {
                PoolSortKey.LastUsed => (ma?.LastUsedTicks ?? 0).CompareTo(mb?.LastUsedTicks ?? 0),
                PoolSortKey.Modified => (ma?.DirWriteTicks ?? 0).CompareTo(mb?.DirWriteTicks ?? 0),
                PoolSortKey.Custom => CompareCustom(ma, mb),
                _ => StringComparer.CurrentCulture.Compare(nameA, nameB),
            };

            if (primary != 0)
            {
                // 自定义顺序固定升序；其它键按用户选的升 / 降序
                if (filter.SortKey == PoolSortKey.Custom) return primary;
                return filter.SortDescending ? -primary : primary;
            }

            // 稳定性：同值（或同 Order）时按名称兜底，避免每次重排顺序抖动
            int byName = StringComparer.CurrentCulture.Compare(nameA, nameB);
            if (byName != 0) return byName;
            return ia.CompareTo(ib);
        }

        /// <summary>自定义顺序：有 Order（&gt;0）的按升序在前；Order == 0 的排在末尾、按名称。</summary>
        private static int CompareCustom(PoolListMeta? ma, PoolListMeta? mb)
        {
            int orderA = ma?.Order ?? 0;
            int orderB = mb?.Order ?? 0;

            bool hasA = orderA > 0;
            bool hasB = orderB > 0;
            if (hasA != hasB) return hasA ? -1 : 1;
            if (hasA && orderA != orderB) return orderA.CompareTo(orderB);
            return 0;
        }
    }
}
