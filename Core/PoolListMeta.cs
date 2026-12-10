using System;
using System.Collections.Generic;
using System.IO;

namespace RandomDrawer
{
    /// <summary>
    /// 卡池列表要用的派生信息：扫描阶段一次性算好并缓存，之后排序 / 筛选 / 星标 / 卡片装配都从这里取，
    /// 不再「每张卡片读 4~7 次盘」。
    /// 注意：<see cref="PoolInfo"/> 不加字段——它是抽取引擎的核心模型，会被扫描缓存共享同一实例。
    /// </summary>
    public sealed class PoolListMeta
    {
        /// <summary>归一化后的目录（缓存 key）。</summary>
        public string Dir = "";
        /// <summary>显示名（UniqueName，可能带 [2] 去重后缀）。</summary>
        public string Name = "";
        /// <summary>排序用名称（去掉 [2] 后缀的原始 Name）。</summary>
        public string SortName = "";

        public int ItemCount;
        public bool IsLocked;
        public bool HasProbability;

        /// <summary>gacha_settings.ini 里 Enabled 是否为真。</summary>
        public bool GachaEnabled;
        /// <summary>高级抽卡预设名（中文原始值；显示时走 LocalizationService.PresetDisplayName）。</summary>
        public string GachaPreset = "";

        /// <summary>本次已抽（只对当前卡池有意义：抽取引擎只有一个 DrawnIndices 实例）。</summary>
        public int DrawnCount;
        /// <summary>历史记录累计条数。</summary>
        public long TotalDraws;
        /// <summary>最近一次抽取时间（本地 ticks；0 = 没有记录 / 已被用户清除）。</summary>
        public long LastDrawTicks;
        /// <summary>卡池创建时间（本地 ticks；没有抽取记录时按它归类）。</summary>
        public long CreatedTicks;

        /// <summary>目录或封面的最后写入时间（UTC ticks；按修改时间排序用）。</summary>
        public long DirWriteTicks;
        /// <summary>最近一次使用时间（pool_list.ini 的 LastUsed，UTC ticks）。</summary>
        public long LastUsedTicks;

        /// <summary>cover_thumb.txt 的文件戳（缩略图卡片是否需要重建）。</summary>
        public long ThumbStamp;

        /// <summary>自定义顺序（pool_list.ini 的 Order；0 = 未排序，排在末尾）。</summary>
        public int Order;
        /// <summary>收藏标记（pool_list.ini 的 Starred）。</summary>
        public bool Starred;

        /// <summary>统一 key：全路径、小写。</summary>
        public static string KeyOf(string dir)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(dir)) return "";
                return Path.GetFullPath(dir).ToLowerInvariant();
            }
            catch { return (dir ?? "").ToLowerInvariant(); }
        }

        /// <summary>目录 → 元数据。后台线程调用（只做文件读取，不碰 UI）。</summary>
        public static Dictionary<string, PoolListMeta> BuildAll(IReadOnlyList<PoolInfo> pools)
        {
            var map = new Dictionary<string, PoolListMeta>(StringComparer.OrdinalIgnoreCase);
            if (pools == null) return map;

            // 每个「卡池目录」只读一次 pool_list.ini，目录下所有池共享这份结果
            var stateBySearchDir = new Dictionary<string, Dictionary<string, PoolEntryState>>(StringComparer.OrdinalIgnoreCase);

            foreach (var pool in pools)
            {
                if (pool == null || string.IsNullOrEmpty(pool.Dir)) continue;

                var meta = new PoolListMeta
                {
                    Dir = pool.Dir,
                    Name = pool.UniqueName ?? pool.Name ?? "",
                    SortName = string.IsNullOrWhiteSpace(pool.Name) ? (pool.UniqueName ?? "") : pool.Name,
                    ItemCount = pool.ItemCount,
                    IsLocked = pool.IsLocked,
                    HasProbability = pool.HasProbability,
                };

                try
                {
                    var thumb = PoolCover.ReadThumbMetaOnce(pool.Dir);
                    meta.ThumbStamp = thumb.Stamp;
                }
                catch { }

                try
                {
                    string gachaFile = Path.Combine(pool.Dir, "gacha_settings.ini");
                    if (File.Exists(gachaFile))
                    {
                        var gs = GachaSettings.LoadSettingsFromFile(gachaFile);
                        if (gs != null && gs.Enabled)
                        {
                            meta.GachaEnabled = true;
                            meta.GachaPreset = gs.PresetName ?? "";
                        }
                    }
                }
                catch { }

                try { meta.TotalDraws = HistoryFiles.CountTotalLines(pool.Dir); }
                catch { meta.TotalDraws = 0; }

                try
                {
                    var last = HistoryFiles.GetLastRecordTime(pool.Dir);
                    if (last.HasValue) meta.LastDrawTicks = last.Value.Ticks;
                }
                catch { meta.LastDrawTicks = 0; }

                meta.CreatedTicks = GetCreationTicks(pool.Dir);

                meta.DirWriteTicks = ComputeWriteTicks(pool.Dir);

                try
                {
                    string searchDir = Path.GetDirectoryName(pool.Dir) ?? "";
                    string folder = Path.GetFileName(pool.Dir);
                    if (searchDir.Length > 0 && folder.Length > 0)
                    {
                        if (!stateBySearchDir.TryGetValue(searchDir, out var states))
                        {
                            states = PoolListState.Load(searchDir);
                            stateBySearchDir[searchDir] = states;
                        }

                        if (states.TryGetValue(folder, out var entry))
                        {
                            meta.Starred = entry.Starred;
                            meta.Order = entry.Order;
                            meta.LastUsedTicks = entry.LastUsedTicks;
                        }
                    }
                }
                catch { }

                map[KeyOf(pool.Dir)] = meta;
            }

            return map;
        }

        /// <summary>卡池创建时间：优先目录创建时间，其次 data.txt 创建时间，最后退回写入时间。</summary>
        private static long GetCreationTicks(string poolDir)
        {
            try
            {
                var di = new DirectoryInfo(poolDir);
                if (di.Exists) return di.CreationTime.Ticks;
            }
            catch { }

            try
            {
                var fi = new FileInfo(Path.Combine(poolDir, "data.txt"));
                if (fi.Exists) return fi.CreationTime.Ticks;
            }
            catch { }

            return ComputeWriteTicks(poolDir);
        }

        private static long ComputeWriteTicks(string poolDir)        {
            long ticks = 0;
            try
            {
                var di = new DirectoryInfo(poolDir);
                if (di.Exists) ticks = di.LastWriteTimeUtc.Ticks;
            }
            catch { }

            try
            {
                var covers = PoolCover.GetCoverFiles(poolDir);
                foreach (string cover in covers)
                {
                    try
                    {
                        var fi = new FileInfo(cover);
                        if (fi.Exists && fi.LastWriteTimeUtc.Ticks > ticks) ticks = fi.LastWriteTimeUtc.Ticks;
                    }
                    catch { }
                }
            }
            catch { }

            try
            {
                var data = new FileInfo(Path.Combine(poolDir, "data.txt"));
                if (data.Exists && data.LastWriteTimeUtc.Ticks > ticks) ticks = data.LastWriteTimeUtc.Ticks;
            }
            catch { }

            return ticks;
        }

        /// <summary>从字典里按目录取元数据；取不到时返回 null（调用方按 0 兜底，不要抛异常）。</summary>
        public static PoolListMeta? Find(IReadOnlyDictionary<string, PoolListMeta> map, string dir)
        {
            if (map == null || string.IsNullOrEmpty(dir)) return null;
            return map.TryGetValue(KeyOf(dir), out var meta) ? meta : null;
        }
    }
}
