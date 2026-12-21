using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;

namespace RandomDrawer
{
    // ============================================================
    // 抽取相关的数据模型
    // ============================================================

    public class DrawItem
    {
        public List<string> Fields { get; set; } = new List<string>();
        public string DisplayName => string.Join(" ", Fields);
        public double Probability { get; set; } = -1;
    }

    public class PoolInfo
    {
        public string Name { get; set; }
        public string UniqueName { get; set; }
        public string Dir { get; set; }
        public List<string> Headers { get; set; } = new List<string>();
        public List<DrawItem> Items { get; set; } = new List<DrawItem>();
        /// <summary>卡池条目数；允许未选中的卡池释放 Items 后仍能判断是否为空。</summary>
        public int ItemCount { get; set; }
        public string CoverPath { get; set; } = "";
        public bool HasProbability { get; set; } = false;
        public bool IsLocked { get; set; } = false;
        /// <summary>Format 2 受保护卡池但当前 Windows 用户没有本机内容密钥；需要密码或恢复文件解锁。</summary>
        public bool NeedsUnlock { get; set; } = false;

        // ★ FIX（问题1）：data.txt 内容的 SHA256 指纹。
        //   · 由 MainPage_UC.LoadSinglePoolFromDirStatic 计算并写入；
        //   · MainPage_UC.RefreshPoolsKeepingSelection 对比新旧指纹，
        //     若变化则重置 Engine.DrawnIndices 并刷新计数，
        //     让用户能直观看到"本次抽取次数：0"，说明数据已刷新。
        //   · 内容未变时保持不变，从而保留"不重复抽取"的进度。
        public string ContentHash { get; set; } = "";
    }

    public class GachaState
    {
        public int Pity5 { get; set; }
        public int Pity4 { get; set; }
        public bool Guaranteed5UP { get; set; }
        public bool Guaranteed4UP { get; set; }

        // ★ 3.76：蔚蓝档案（新）的「招募积分」。
        //   BAPoints = 自上次获得 UP3星以来的抽数；BASmallUsed = 本轮小保底是否已经触发过。
        //   获得（主）UP3星时两者一起清零，重新从头累计。
        public int BAPoints { get; set; }
        public bool BASmallUsed { get; set; }
    }

    // ============================================================
    // 抽取引擎
    // ============================================================

    public class DrawEngine
    {
        private readonly Random _random;

        public HashSet<int> DrawnIndices { get; } = new HashSet<int>();

        public DrawEngine()
        {
            _random = new Random();
        }

        public Random Random => _random;

        // ============================================================
        // 抽取入口
        // ============================================================

        public List<DrawItem> ExecuteDraw(int count, PoolInfo pool, bool noRepeat, Window owner)
        {
            var results = new List<DrawItem>();
            if (pool == null || pool.Items == null || pool.Items.Count == 0) return results;

            var gachaSettings = GetGachaSettings(pool.Dir);

            if (gachaSettings != null)
            {
                if (gachaSettings.PresetName == "蔚蓝档案（旧）")
                    results = PerformBADraw(pool, gachaSettings, count);
                else if (gachaSettings.PresetName == "蔚蓝档案（新）")
                    results = PerformBANewDraw(pool, gachaSettings, count);
                else
                {
                    var state = LoadGachaState(pool.Dir);
                    for (int i = 0; i < count; i++)
                    {
                        var picked = PerformSingleGachaPull(pool, gachaSettings, state);
                        if (picked != null) results.Add(picked);
                    }
                    SaveGachaState(pool.Dir, state);
                }
            }
            else
            {
                for (int i = 0; i < count; i++)
                {
                    List<DrawItem> availableItems;
                    if (noRepeat)
                        availableItems = pool.Items.Where((item, idx) => !DrawnIndices.Contains(idx)).ToList();
                    else
                        availableItems = pool.Items.ToList();

                    if (availableItems.Count == 0)
                    {
                        if (i == 0 && owner != null)
                        {
                            var resetDialog = new ResetPromptDialog(pool.Name) { Owner = owner };
                            if (resetDialog.ShowDialog() == true && resetDialog.IsReset)
                            {
                                DrawnIndices.Clear();
                                ResetGachaState(pool.Dir);
                            }
                        }
                        break;
                    }

                    DrawItem selectedItem;

                    // ★ 概率列语义：概率 <= 0（或非法值）的对象「不参与抽取」，
                    //   而不是像旧版那样因为「有一项 <= 0」就把整池退化成均匀随机。
                    //   只有「可抽项一个都没有」时才回退到均匀，避免死循环/抽不出东西。
                    List<DrawItem> drawable = availableItems;
                    if (pool.HasProbability)
                    {
                        var positive = availableItems
                            .Where(item => item.Probability > 0 && !double.IsNaN(item.Probability) && !double.IsInfinity(item.Probability))
                            .ToList();
                        if (positive.Count > 0) drawable = positive;
                    }

                    bool useWeighted = pool.HasProbability && !ReferenceEquals(drawable, availableItems);

                    if (useWeighted && drawable.Count > 0)
                    {
                        double totalWeight = drawable.Sum(item => item.Probability);
                        double r = _random.NextDouble() * totalWeight;
                        double cumulative = 0;
                        selectedItem = drawable.Last();
                        for (int j = 0; j < drawable.Count; j++)
                        {
                            cumulative += drawable[j].Probability;
                            if (r <= cumulative) { selectedItem = drawable[j]; break; }
                        }
                    }
                    else
                    {
                        // 均匀随机
                        selectedItem = drawable[_random.Next(drawable.Count)];
                    }

                    if (noRepeat)
                    {
                        int originalIndex = pool.Items.IndexOf(selectedItem);
                        DrawnIndices.Add(originalIndex);
                    }
                    results.Add(selectedItem);
                }
            }

            return results;
        }

        public void ResetDrawnIndices() => DrawnIndices.Clear();

        public int DrawnCount => DrawnIndices.Count;

        // ============================================================
        // 历史记录
        // ============================================================

        public void WriteDrawHistory(PoolInfo pool, List<DrawItem> results, string drawType)
        {
            if (App.IsHistoryDisabled) return;
            if (pool == null || results == null || results.Count == 0) return;

            // 3.77.0-snapshot-19：统一写入卡池目录下的 History 子文件夹，单个文件满 10 000 行自动分片；
            // 旧版本留在根目录的 history.txt 仍可读取，但不再追加。
            try
            {
                using (var writer = new HistoryStreamWriter(pool.Dir, drawType))
                {
                    foreach (var item in results)
                        writer.Write(string.Join("\t", item.Fields));
                }
            }
            catch { }
        }

        // ============================================================
        // 状态管理
        // ============================================================

        public GachaState LoadGachaState(string poolDir)
        {
            var s = new GachaState();
            string file = Path.Combine(poolDir, "gacha_state.ini");
            if (!File.Exists(file)) return s;
            try
            {
                int.TryParse(IniHelper.ReadValue("State", "Pity5", "0", file), out int p5); s.Pity5 = p5;
                int.TryParse(IniHelper.ReadValue("State", "Pity4", "0", file), out int p4); s.Pity4 = p4;
                s.Guaranteed5UP = IniHelper.ReadValue("State", "Guaranteed5UP", "0", file) == "1";
                s.Guaranteed4UP = IniHelper.ReadValue("State", "Guaranteed4UP", "0", file) == "1";
                int.TryParse(IniHelper.ReadValue("State", "BAPoints", "0", file), out int baPoints); s.BAPoints = baPoints < 0 ? 0 : baPoints;
                s.BASmallUsed = IniHelper.ReadValue("State", "BASmallUsed", "0", file) == "1";

                string settingsFile = Path.Combine(poolDir, "gacha_settings.ini");
                if (File.Exists(settingsFile))
                {
                    var gs = GachaSettings.LoadSettingsFromFile(settingsFile);
                    // ★ 蔚蓝档案（旧 / 新）的 Pity4 是「2 星保底计数」，语义和 5 星 / 4 星不同，
                    //   不能按 FiveStarPity / FourStarPity 去裁剪。
                    bool isBA = gs != null && (gs.PresetName == "蔚蓝档案（旧）" || gs.PresetName == "蔚蓝档案（新）");
                    if (gs != null && !isBA)
                    {
                        int fivePity = gs.FiveStarPity > 0 ? gs.FiveStarPity : 90;
                        int fourPity = gs.FourStarPity > 0 ? gs.FourStarPity : 10;
                        if (s.Pity5 < 0) s.Pity5 = 0;
                        if (s.Pity4 < 0) s.Pity4 = 0;
                        if (s.Pity5 >= fivePity) s.Pity5 = fivePity - 1;
                        if (s.Pity4 >= fourPity) s.Pity4 = fourPity - 1;
                    }
                }
            }
            catch { }
            return s;
        }

        public void SaveGachaState(string poolDir, GachaState s)
        {
            try
            {
                if (s.Pity5 < 0) s.Pity5 = 0;
                if (s.Pity4 < 0) s.Pity4 = 0;
                string file = Path.Combine(poolDir, "gacha_state.ini");
                IniHelper.WriteValue("State", "Pity5", s.Pity5.ToString(), file);
                IniHelper.WriteValue("State", "Pity4", s.Pity4.ToString(), file);
                IniHelper.WriteValue("State", "Guaranteed5UP", s.Guaranteed5UP ? "1" : "0", file);
                IniHelper.WriteValue("State", "Guaranteed4UP", s.Guaranteed4UP ? "1" : "0", file);
                IniHelper.WriteValue("State", "BAPoints", s.BAPoints < 0 ? "0" : s.BAPoints.ToString(), file);
                IniHelper.WriteValue("State", "BASmallUsed", s.BASmallUsed ? "1" : "0", file);
            }
            catch { }
        }

        public void ResetGachaState(string poolDir)
        {
            try
            {
                string file = Path.Combine(poolDir, "gacha_state.ini");
                if (File.Exists(file)) File.Delete(file);
            }
            catch { }
        }

        public GachaSettings GetGachaSettings(string poolDir)
        {
            try
            {
                string file = Path.Combine(poolDir, "gacha_settings.ini");
                if (!File.Exists(file)) return null;
                var s = GachaSettings.LoadSettingsFromFile(file);
                return (s != null && s.Enabled) ? s : null;
            }
            catch { return null; }
        }

        public bool HasActiveGachaStrategy(string poolDir)
        {
            try
            {
                string file = Path.Combine(poolDir, "gacha_settings.ini");
                if (!File.Exists(file)) return false;
                var s = GachaSettings.LoadSettingsFromFile(file);
                return s != null && s.Enabled;
            }
            catch { return false; }
        }

        // ============================================================
        // 辅助
        // ============================================================

        public static List<string> ParseUpObjectsString(string s)
        {
            if (string.IsNullOrEmpty(s)) return new List<string>();
            return s.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(x => x.Trim()).Where(x => !string.IsNullOrEmpty(x)).ToList();
        }

        private static bool CategoryEquals(string a, string b) => (a ?? "").Trim() == (b ?? "").Trim();

        /// <summary>
        /// 把「5星角色,5星光锥」这种多分类写法拆开。
        /// 群星跃迁 / 光锥活动跃迁的 5 星、4 星都跨分类，配置里允许用逗号、分号、顿号分隔。
        /// </summary>
        private static List<string> SplitCategories(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return new List<string>();

            return raw.Split(new[] { ',', '，', ';', '；', '、' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim())
                .Where(x => x.Length > 0)
                .ToList();
        }

        /// <summary>物品分类是否命中配置（支持多个分类）。</summary>
        private static bool CategoryMatches(string itemCategory, string settingsCategories)
        {
            foreach (var part in SplitCategories(settingsCategories))
                if (CategoryEquals(itemCategory, part)) return true;
            return false;
        }

        /// <summary>
        /// 出 UP 的相对概率：UP概率 / (UP概率 + 非UP概率)。
        /// 角色池 0.3/0.3 → 50%；光锥池 0.6/0.2 → 75%；没配 UP（群星跃迁）→ 0。
        /// </summary>
        private static double UpShare(double upProb, double nonUpProb)
        {
            double up = Math.Max(0, upProb);
            double nonUp = Math.Max(0, nonUpProb);
            double total = up + nonUp;
            if (total <= 0) return 0.5;
            return up / total;
        }

        // ============================================================
        // 高级抽卡：崩坏：星穹铁道
        // ============================================================

        private DrawItem PerformSingleGachaPull(PoolInfo pool, GachaSettings settings, GachaState state)
        {
            state.Pity5++;
            state.Pity4++;

            int fiveStarPityLimit = settings.FiveStarPity > 0 ? settings.FiveStarPity : 90;
            int fourStarPityLimit = settings.FourStarPity > 0 ? settings.FourStarPity : 10;

            double sumPercent = settings.FiveStarNonUpProb + settings.FiveStarUpProb
                              + settings.FourStarUpProb + settings.FourStarNonUpProb;
            if (sumPercent > 100.0) sumPercent = 100.0;

            double base5 = (settings.FiveStarNonUpProb + settings.FiveStarUpProb) / 100.0;
            if (base5 <= 0) base5 = 0.006;
            if (base5 > 1.0) base5 = 1.0;

            double current5 = base5;
            if (settings.SoftPityStart > 0 && state.Pity5 >= settings.SoftPityStart)
            {
                int extraPulls = state.Pity5 - settings.SoftPityStart + 1;
                current5 = base5 + extraPulls * settings.SoftPityIncrease;
                if (current5 > 1.0) current5 = 1.0;
            }

            bool isHardPity5 = state.Pity5 >= fiveStarPityLimit;
            if (isHardPity5) current5 = 1.0;

            double base4 = (settings.FourStarUpProb + settings.FourStarNonUpProb) / 100.0;
            if (base4 < 0) base4 = 0;
            if (base4 > 1.0) base4 = 1.0;

            double current4 = base4;
            if (current5 + current4 > 1.0) current4 = 1.0 - current5;
            if (current4 < 0) current4 = 0;

            bool isHardPity4 = state.Pity4 >= fourStarPityLimit;

            double roll = _random.NextDouble();

            if (isHardPity5 || roll < current5)
            {
                var picked5 = Pull5StarItem(pool, settings, state);
                if (picked5 == null)
                    picked5 = FallbackFindByStar(pool, 5, isGuaranteedUP: state.Guaranteed5UP,
                        upName: (settings.FiveStarUpObject ?? "").Trim());

                if (picked5 != null) { state.Pity5 = 0; state.Pity4 = 0; return picked5; }

                var fallbackAny = Pull3StarItem(pool, settings);
                if (fallbackAny != null) return fallbackAny;
                return pool.Items.Count > 0 ? pool.Items[_random.Next(pool.Items.Count)] : null;
            }

            if (isHardPity4 || roll < current5 + current4)
            {
                var picked4 = Pull4StarItem(pool, settings, state);
                if (picked4 == null) picked4 = FallbackFindByStar(pool, 4, isGuaranteedUP: state.Guaranteed4UP, upName: "");

                if (picked4 != null) { state.Pity4 = 0; return picked4; }

                var fallbackAny4 = Pull3StarItem(pool, settings);
                if (fallbackAny4 != null) return fallbackAny4;
                return pool.Items.Count > 0 ? pool.Items[_random.Next(pool.Items.Count)] : null;
            }

            var picked3 = Pull3StarItem(pool, settings);
            if (picked3 != null) return picked3;

            return pool.Items.Count > 0 ? pool.Items[_random.Next(pool.Items.Count)] : null;
        }

        private DrawItem Pull5StarItem(PoolInfo pool, GachaSettings settings, GachaState state)
        {
            var allCandidates = pool.Items.Where(it => it.Fields.Count >= 2 &&
                CategoryMatches(it.Fields[1], settings.FiveStarCategory)).ToList();
            if (allCandidates.Count == 0) return null;

            string upName = (settings.FiveStarUpObject ?? "").Trim();
            var upCandidates = string.IsNullOrEmpty(upName) ? new List<DrawItem>()
                : allCandidates.Where(it => it.Fields.Count > 0 &&
                    ((it.Fields[0] ?? "").Trim() == upName)).ToList();

            var nonUpCandidates = upCandidates.Count > 0
                ? allCandidates.Where(it => !upCandidates.Contains(it)).ToList()
                : allCandidates.ToList();

            if (state.Guaranteed5UP)
            {
                if (upCandidates.Count > 0) { state.Guaranteed5UP = false; return upCandidates[_random.Next(upCandidates.Count)]; }
                return null;
            }

            if (upCandidates.Count == 0)
            {
                if (nonUpCandidates.Count > 0) return nonUpCandidates[_random.Next(nonUpCandidates.Count)];
                return allCandidates[_random.Next(allCandidates.Count)];
            }

            // ★ 池里所有 5 星都是 UP 时没有「非 UP」可选：
            //   原先会走 nonUpCandidates[Next(0)] 直接抛 ArgumentOutOfRangeException，改为直接给 UP。
            if (nonUpCandidates.Count == 0)
            {
                state.Guaranteed5UP = false;
                return upCandidates[_random.Next(upCandidates.Count)];
            }

            // ★ UP 占比由概率决定：角色池 0.3/0.3 → 50%，光锥池 0.6/0.2 → 75%，群星跃迁（无 UP）→ 0%。
            double upShare5 = UpShare(settings.FiveStarUpProb, settings.FiveStarNonUpProb);
            if (_random.NextDouble() >= upShare5)
            { state.Guaranteed5UP = true; return nonUpCandidates[_random.Next(nonUpCandidates.Count)]; }
            else
            { state.Guaranteed5UP = false; return upCandidates[_random.Next(upCandidates.Count)]; }
        }

        private DrawItem Pull4StarItem(PoolInfo pool, GachaSettings settings, GachaState state)
        {
            var allCandidates = pool.Items.Where(it => it.Fields.Count >= 2 &&
                CategoryMatches(it.Fields[1], settings.FourStarCategory)).ToList();
            if (allCandidates.Count == 0) return null;

            var upObjectNames = ParseUpObjectsString(settings.FourStarUpObjects)
                .Select(x => (x ?? "").Trim()).Where(x => !string.IsNullOrEmpty(x)).ToList();

            var upCandidates = upObjectNames.Count == 0 ? new List<DrawItem>()
                : allCandidates.Where(it => it.Fields.Count > 0 &&
                    upObjectNames.Contains((it.Fields[0] ?? "").Trim())).ToList();

            var nonUpCandidates = upCandidates.Count > 0
                ? allCandidates.Where(it => !upCandidates.Contains(it)).ToList()
                : allCandidates.ToList();

            if (state.Guaranteed4UP)
            {
                if (upCandidates.Count > 0) { state.Guaranteed4UP = false; return upCandidates[_random.Next(upCandidates.Count)]; }
                return null;
            }

            if (upCandidates.Count == 0)
            {
                if (nonUpCandidates.Count > 0) return nonUpCandidates[_random.Next(nonUpCandidates.Count)];
                return allCandidates[_random.Next(allCandidates.Count)];
            }

            // ★ 同 Pull5StarItem：全部候选都是 UP 时避免对空集合取下标
            if (nonUpCandidates.Count == 0)
            {
                state.Guaranteed4UP = false;
                return upCandidates[_random.Next(upCandidates.Count)];
            }

            double upShare4 = UpShare(settings.FourStarUpProb, settings.FourStarNonUpProb);
            if (_random.NextDouble() >= upShare4)
            { state.Guaranteed4UP = true; return nonUpCandidates[_random.Next(nonUpCandidates.Count)]; }
            else
            { state.Guaranteed4UP = false; return upCandidates[_random.Next(upCandidates.Count)]; }
        }

        private DrawItem Pull3StarItem(PoolInfo pool, GachaSettings settings)
        {
            var candidates = pool.Items.Where(it =>
                it.Fields.Count >= 2 &&
                !CategoryMatches(it.Fields[1], settings.FiveStarCategory) &&
                !CategoryMatches(it.Fields[1], settings.FourStarCategory)).ToList();

            if (candidates.Count == 0) candidates = pool.Items.ToList();
            return candidates[_random.Next(candidates.Count)];
        }

        private DrawItem FallbackFindByStar(PoolInfo pool, int starLevel, bool isGuaranteedUP = false, string upName = "")
        {
            var all = new List<DrawItem>();
            var upOnly = new List<DrawItem>();
            upName = (upName ?? "").Trim();

            foreach (var item in pool.Items)
            {
                if (!IsStarLevel(item, starLevel)) continue;
                all.Add(item);
                if (!string.IsNullOrEmpty(upName) && item.Fields.Count > 0 &&
                    (item.Fields[0] ?? "").Trim() == upName)
                    upOnly.Add(item);
            }

            if (all.Count == 0) return null;
            if (isGuaranteedUP && upOnly.Count > 0) return upOnly[_random.Next(upOnly.Count)];
            return all[_random.Next(all.Count)];
        }

        private bool IsStarLevel(DrawItem item, int starLevel)
        {
            foreach (var f in item.Fields)
            {
                if (string.IsNullOrEmpty(f)) continue;

                int c1 = 0; foreach (char c in f) if (c == '⭐') c1++;
                if (c1 == starLevel) return true;

                int c2 = 0; foreach (char c in f) if (c == '★') c2++;
                if (c2 == starLevel) return true;

                if (f.Contains($"{starLevel}星")) return true;
                if (starLevel == 5 && (f.Contains("五星") || f.Contains("5星"))) return true;
                if (starLevel == 4 && (f.Contains("四星") || f.Contains("4星"))) return true;
                if (starLevel == 3 && (f.Contains("三星") || f.Contains("3星"))) return true;
                if (int.TryParse(f.Trim(), out int v) && v == starLevel) return true;
            }
            return false;
        }

        // ============================================================
        // 高级抽卡：蔚蓝档案（旧）
        // ============================================================

        private List<DrawItem> PerformBADraw(PoolInfo pool, GachaSettings settings, int count)
        {
            var results = new List<DrawItem>();
            var state = LoadGachaState(pool.Dir);

            var threeStarItems = pool.Items.Where(it => it.Fields.Count >= 2 &&
                CategoryEquals(it.Fields[1], settings.BA3StarCategory)).ToList();
            var twoStarItems = pool.Items.Where(it => it.Fields.Count >= 2 &&
                CategoryEquals(it.Fields[1], settings.BA2StarCategory)).ToList();
            var oneStarItems = pool.Items.Where(it => it.Fields.Count >= 2 &&
                !CategoryEquals(it.Fields[1], settings.BA3StarCategory) &&
                !CategoryEquals(it.Fields[1], settings.BA2StarCategory)).ToList();

            if (threeStarItems.Count == 0 || twoStarItems.Count == 0 || oneStarItems.Count == 0)
            {
                for (int i = 0; i < count; i++)
                    if (pool.Items.Count > 0) results.Add(pool.Items[_random.Next(pool.Items.Count)]);
                return results;
            }

            for (int i = 0; i < count; i++)
            {
                var picked = PerformBASinglePull(pool, settings, state,
                    threeStarItems, twoStarItems, oneStarItems);
                if (picked != null) results.Add(picked);
            }

            SaveGachaState(pool.Dir, state);
            return results;
        }

        private DrawItem PerformBASinglePull(PoolInfo pool, GachaSettings settings, GachaState state,
            List<DrawItem> threeStarItems, List<DrawItem> twoStarItems, List<DrawItem> oneStarItems)
        {
            if (threeStarItems == null || threeStarItems.Count == 0) return null;
            if (twoStarItems == null || twoStarItems.Count == 0) return null;
            if (oneStarItems == null) oneStarItems = new List<DrawItem>();

            state.Pity4++;
            int pityLimit = settings.BA2StarPity > 0 ? settings.BA2StarPity : 10;
            bool isPity = state.Pity4 >= pityLimit;

            double threeProb = settings.BA3StarProb;
            double twoProb = settings.BA2StarProb;
            if (threeProb < 0) threeProb = 0;
            if (twoProb < 0) twoProb = 0;
            if (threeProb + twoProb > 1.0)
            {
                double total = threeProb + twoProb;
                if (total > 0) { threeProb /= total; twoProb /= total; }
            }

            int starLevel;
            if (isPity)
            {
                double total = threeProb + twoProb;
                if (total <= 0) starLevel = 2;
                else { double r = _random.NextDouble() * total; starLevel = r < threeProb ? 3 : 2; }
            }
            else
            {
                double r = _random.NextDouble();
                if (r < threeProb) starLevel = 3;
                else if (r < threeProb + twoProb) starLevel = 2;
                else starLevel = 1;
            }

            DrawItem picked = null;
            if (starLevel == 3) { state.Pity4 = 0; picked = PullBA3Star(settings, threeStarItems); }
            else if (starLevel == 2) { state.Pity4 = 0; picked = PullBA2Star(settings, twoStarItems); }
            else picked = oneStarItems.Count > 0 ? oneStarItems[_random.Next(oneStarItems.Count)] : null;

            if (picked == null && pool.Items.Count > 0)
                picked = pool.Items[_random.Next(pool.Items.Count)];

            return picked;
        }

        private DrawItem PullBA3Star(GachaSettings settings, List<DrawItem> threeStarItems)
        {
            if (threeStarItems == null || threeStarItems.Count == 0) return null;
            string poolType = settings.BAPoolType;
            double totalThreeProb = settings.BA3StarProb;
            if (totalThreeProb <= 0) totalThreeProb = 0.03;

            if (poolType == "常驻招募") return threeStarItems[_random.Next(threeStarItems.Count)];
            else if (poolType == "限时招募")
            {
                double upProb = settings.BAUp3StarProb;
                if (upProb < 0) upProb = 0;
                if (upProb > totalThreeProb) upProb = totalThreeProb;

                double upConditionProb = totalThreeProb > 0 ? (upProb / totalThreeProb) : 0;
                var upItems = threeStarItems.Where(it => it.Fields.Count > 0 &&
                    (it.Fields[0] ?? "").Trim() == settings.BAUp3Star).ToList();
                var others = threeStarItems.Where(it => !upItems.Contains(it)).ToList();

                if (upItems.Count > 0 && _random.NextDouble() < upConditionProb)
                    return upItems[_random.Next(upItems.Count)];
                if (others.Count > 0) return others[_random.Next(others.Count)];
                return threeStarItems[_random.Next(threeStarItems.Count)];
            }
            else
            {
                double mainUpProb = settings.BAUp3StarProb;
                double subUpProb = settings.BASubUp3StarProb;
                if (mainUpProb < 0) mainUpProb = 0;
                if (subUpProb < 0) subUpProb = 0;
                if (mainUpProb + subUpProb > totalThreeProb)
                {
                    double sum = mainUpProb + subUpProb;
                    if (sum > 0)
                    {
                        mainUpProb = mainUpProb / sum * totalThreeProb;
                        subUpProb = subUpProb / sum * totalThreeProb;
                    }
                }

                double mainCondProb = totalThreeProb > 0 ? (mainUpProb / totalThreeProb) : 0;
                double subCondProb = totalThreeProb > 0 ? (subUpProb / totalThreeProb) : 0;

                var mainUpNames = ParseUpObjectsString(settings.BAMainUp3Stars);
                var subUpNames = ParseUpObjectsString(settings.BASubUp3Stars);

                var mainUps = threeStarItems.Where(it => it.Fields.Count > 0 &&
                    mainUpNames.Contains((it.Fields[0] ?? "").Trim())).ToList();
                var subUps = threeStarItems.Where(it => it.Fields.Count > 0 &&
                    subUpNames.Contains((it.Fields[0] ?? "").Trim())).ToList();
                var others = threeStarItems.Where(it => !mainUps.Contains(it) && !subUps.Contains(it)).ToList();

                double r = _random.NextDouble();
                if (mainUps.Count > 0 && r < mainCondProb) return mainUps[_random.Next(mainUps.Count)];
                if (subUps.Count > 0 && r < mainCondProb + subCondProb) return subUps[_random.Next(subUps.Count)];
                if (others.Count > 0) return others[_random.Next(others.Count)];
                return threeStarItems[_random.Next(threeStarItems.Count)];
            }
        }

        private DrawItem PullBA2Star(GachaSettings settings, List<DrawItem> twoStarItems)
        {
            if (twoStarItems == null || twoStarItems.Count == 0) return null;
            string poolType = settings.BAPoolType;

            if (poolType == "限时招募" && !string.IsNullOrEmpty(settings.BAUp2Star))
            {
                double totalTwoProb = settings.BA2StarProb;
                if (totalTwoProb <= 0) totalTwoProb = 0.185;

                double upProb = settings.BAUp2StarProb;
                if (upProb < 0) upProb = 0;
                if (upProb > totalTwoProb) upProb = totalTwoProb;

                double upCondProb = totalTwoProb > 0 ? (upProb / totalTwoProb) : 0;
                var upItems = twoStarItems.Where(it => it.Fields.Count > 0 &&
                    (it.Fields[0] ?? "").Trim() == settings.BAUp2Star).ToList();
                var others = twoStarItems.Where(it => !upItems.Contains(it)).ToList();

                if (upItems.Count > 0 && _random.NextDouble() < upCondProb)
                    return upItems[_random.Next(upItems.Count)];
                if (others.Count > 0) return others[_random.Next(others.Count)];
                return twoStarItems[_random.Next(twoStarItems.Count)];
            }
            return twoStarItems[_random.Next(twoStarItems.Count)];
        }

        // ============================================================
        // 高级抽卡：蔚蓝档案（新）—— 招募积分 / 小保底 / 大保底
        // ============================================================

        /// <summary>限时招募小保底：出 3 星时 50% 是 UP。</summary>
        private const double BA_SMALL_UP_SHARE = 0.50;

        /// <summary>庆典招募小保底：50% 主UP，0.9% 次UP，其余 49.1% 是其他 3 星。</summary>
        private const double BA_SMALL_MAIN_UP_SHARE = 0.50;
        private const double BA_SMALL_SUB_UP_SHARE = 0.009;

        private List<DrawItem> PerformBANewDraw(PoolInfo pool, GachaSettings settings, int count)
        {
            var results = new List<DrawItem>();
            var state = LoadGachaState(pool.Dir);

            var threeStarItems = pool.Items.Where(it => it.Fields.Count >= 2 &&
                CategoryEquals(it.Fields[1], settings.BA3StarCategory)).ToList();
            var twoStarItems = pool.Items.Where(it => it.Fields.Count >= 2 &&
                CategoryEquals(it.Fields[1], settings.BA2StarCategory)).ToList();
            var oneStarItems = pool.Items.Where(it => it.Fields.Count >= 2 &&
                !CategoryEquals(it.Fields[1], settings.BA3StarCategory) &&
                !CategoryEquals(it.Fields[1], settings.BA2StarCategory)).ToList();

            if (threeStarItems.Count == 0 || twoStarItems.Count == 0 || oneStarItems.Count == 0)
            {
                for (int i = 0; i < count; i++)
                    if (pool.Items.Count > 0) results.Add(pool.Items[_random.Next(pool.Items.Count)]);
                return results;
            }

            for (int i = 0; i < count; i++)
            {
                var picked = PerformBANewSinglePull(pool, settings, state,
                    threeStarItems, twoStarItems, oneStarItems);
                if (picked != null) results.Add(picked);
            }

            SaveGachaState(pool.Dir, state);
            return results;
        }

        private DrawItem PerformBANewSinglePull(PoolInfo pool, GachaSettings settings, GachaState state,
            List<DrawItem> threeStarItems, List<DrawItem> twoStarItems, List<DrawItem> oneStarItems)
        {
            if (threeStarItems == null || threeStarItems.Count == 0) return null;
            if (twoStarItems == null || twoStarItems.Count == 0) return null;
            if (oneStarItems == null) oneStarItems = new List<DrawItem>();

            state.BAPoints++;
            state.Pity4++;

            int smallPity = settings.BASmallPity > 0 ? settings.BASmallPity : 100;
            int bigPity = settings.BABigPity > 0 ? settings.BABigPity : 200;

            // ★ 大保底：积分满「大保底抽数」时必得（主）UP3星学生，随后积分清零。
            if (state.BAPoints >= bigPity)
            {
                var bigPick = PullBAMainUp3Star(settings, threeStarItems);
                if (bigPick != null)
                {
                    state.Pity4 = 0;
                    ResetBAPoints(state);
                    return bigPick;
                }
            }

            // ★ 小保底：本轮第一次达到「小保底抽数」时必得 3 星学生。
            //   限时 50% UP / 50% 其他；庆典 50% 主UP / 0.9% 次UP / 49.1% 其他。
            //   歪了不重置积分，只把「本轮小保底」标记为已用，之后按普通概率继续，
            //   直到自然出 UP 或走到大保底。
            if (!state.BASmallUsed && state.BAPoints >= smallPity)
            {
                var smallPick = PullBASmallPity3Star(settings, threeStarItems);
                if (smallPick != null)
                {
                    state.Pity4 = 0;
                    state.BASmallUsed = true;
                    if (IsBAUp3Star(smallPick, settings)) ResetBAPoints(state);
                    return smallPick;
                }
            }

            // 普通抽取：概率与「蔚蓝档案（旧）」完全一致，只是出 UP 后多一步重置积分。
            int pityLimit = settings.BA2StarPity > 0 ? settings.BA2StarPity : 10;
            bool isPity = state.Pity4 >= pityLimit;

            double threeProb = settings.BA3StarProb;
            double twoProb = settings.BA2StarProb;
            if (threeProb < 0) threeProb = 0;
            if (twoProb < 0) twoProb = 0;
            if (threeProb + twoProb > 1.0)
            {
                double totalProb = threeProb + twoProb;
                if (totalProb > 0) { threeProb /= totalProb; twoProb /= totalProb; }
            }

            int starLevel;
            if (isPity)
            {
                double totalProb = threeProb + twoProb;
                if (totalProb <= 0) starLevel = 2;
                else { double r = _random.NextDouble() * totalProb; starLevel = r < threeProb ? 3 : 2; }
            }
            else
            {
                double r = _random.NextDouble();
                if (r < threeProb) starLevel = 3;
                else if (r < threeProb + twoProb) starLevel = 2;
                else starLevel = 1;
            }

            DrawItem picked;
            if (starLevel == 3)
            {
                state.Pity4 = 0;
                picked = PullBA3Star(settings, threeStarItems);
                if (picked != null && IsBAUp3Star(picked, settings)) ResetBAPoints(state);
            }
            else if (starLevel == 2)
            {
                state.Pity4 = 0;
                picked = PullBA2Star(settings, twoStarItems);
            }
            else
            {
                picked = oneStarItems.Count > 0 ? oneStarItems[_random.Next(oneStarItems.Count)] : null;
            }

            if (picked == null && pool.Items.Count > 0)
                picked = pool.Items[_random.Next(pool.Items.Count)];

            return picked;
        }

        /// <summary>积分清零：获得（主）UP3星后，小保底与大保底一起重新从头计算。</summary>
        private static void ResetBAPoints(GachaState state)
        {
            state.BAPoints = 0;
            state.BASmallUsed = false;
        }

        /// <summary>大保底用：取（主）UP3星；没有配置 UP 时退回普通 3 星，保证一定有结果。</summary>
        private DrawItem PullBAMainUp3Star(GachaSettings settings, List<DrawItem> threeStarItems)
        {
            if (threeStarItems == null || threeStarItems.Count == 0) return null;

            var names = GetBAMainUpNames(settings);
            var upItems = names.Count == 0 ? new List<DrawItem>()
                : threeStarItems.Where(it => it.Fields.Count > 0 &&
                    names.Contains((it.Fields[0] ?? "").Trim())).ToList();

            if (upItems.Count > 0) return upItems[_random.Next(upItems.Count)];
            return PullBA3Star(settings, threeStarItems);
        }

        /// <summary>小保底用：必出 3 星，并按图上的固定比例分配 UP / 次UP / 其他。</summary>
        private DrawItem PullBASmallPity3Star(GachaSettings settings, List<DrawItem> threeStarItems)
        {
            if (threeStarItems == null || threeStarItems.Count == 0) return null;

            if (settings.BAPoolType == "庆典招募")
            {
                var mainNames = GetBAMainUpNames(settings);
                var subNames = ParseUpObjectsString(settings.BASubUp3Stars);

                var mainUps = mainNames.Count == 0 ? new List<DrawItem>()
                    : threeStarItems.Where(it => it.Fields.Count > 0 &&
                        mainNames.Contains((it.Fields[0] ?? "").Trim())).ToList();
                var subUps = subNames.Count == 0 ? new List<DrawItem>()
                    : threeStarItems.Where(it => it.Fields.Count > 0 &&
                        subNames.Contains((it.Fields[0] ?? "").Trim())).ToList();
                var others = threeStarItems.Where(it => !mainUps.Contains(it) && !subUps.Contains(it)).ToList();

                double r = _random.NextDouble();
                if (mainUps.Count > 0 && r < BA_SMALL_MAIN_UP_SHARE)
                    return mainUps[_random.Next(mainUps.Count)];
                // 没选次 UP 时，这 0.9% 自然并进「其他」，总和仍是 100%
                if (subUps.Count > 0 && r < BA_SMALL_MAIN_UP_SHARE + BA_SMALL_SUB_UP_SHARE)
                    return subUps[_random.Next(subUps.Count)];
                if (others.Count > 0) return others[_random.Next(others.Count)];
                return threeStarItems[_random.Next(threeStarItems.Count)];
            }

            // 限时招募：50% UP / 50% 其他
            string upName = (settings.BAUp3Star ?? "").Trim();
            var limitedUps = string.IsNullOrEmpty(upName) ? new List<DrawItem>()
                : threeStarItems.Where(it => it.Fields.Count > 0 &&
                    (it.Fields[0] ?? "").Trim() == upName).ToList();
            var nonUps = threeStarItems.Where(it => !limitedUps.Contains(it)).ToList();

            if (limitedUps.Count > 0 && _random.NextDouble() < BA_SMALL_UP_SHARE)
                return limitedUps[_random.Next(limitedUps.Count)];
            if (nonUps.Count > 0) return nonUps[_random.Next(nonUps.Count)];
            return threeStarItems[_random.Next(threeStarItems.Count)];
        }

        /// <summary>（主）UP3星名单：限时用 Up3Star，庆典用 MainUp3Stars（兼容旧字段）。</summary>
        private static List<string> GetBAMainUpNames(GachaSettings settings)
        {
            var names = new List<string>();
            if (settings == null) return names;

            if (settings.BAPoolType == "庆典招募")
            {
                names = ParseUpObjectsString(settings.BAMainUp3Stars);
                if (names.Count == 0 && !string.IsNullOrEmpty(settings.BAUp3Star))
                    names.Add(settings.BAUp3Star.Trim());
            }
            else if (!string.IsNullOrEmpty(settings.BAUp3Star))
            {
                names.Add(settings.BAUp3Star.Trim());
            }
            return names;
        }

        /// <summary>抽到的是否是（主）UP3星——只有它会把招募积分清零。</summary>
        private static bool IsBAUp3Star(DrawItem item, GachaSettings settings)
        {
            if (item == null || item.Fields.Count == 0) return false;
            string name = (item.Fields[0] ?? "").Trim();
            if (string.IsNullOrEmpty(name)) return false;

            if (settings.BAPoolType != "限时招募" && settings.BAPoolType != "庆典招募") return false;

            var mainUps = GetBAMainUpNames(settings);
            return mainUps.Count > 0 && mainUps.Contains(name);
        }
    }
}