using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RandomDrawer
{
    /// <summary>抽取报告查询缓存（保存在 %APPDATA%\Random Select\report_cache）。</summary>
    /// <remarks>
    /// 3.79.1-Snapshot-3：以前只存历史记录的时间戳，每次进入报告页都要重新跑一遍统计分析。
    /// 现在把整份聚合结果（<see cref="GachaReportData"/>）序列化成 JSON 存下来，命中时直接读回，
    /// 几万条出金记录的卡池也能秒开。缓存仍然用历史时间戳 + 界面语言做签名，任何一项变化都会失效。
    /// </remarks>
    public static class ReportCache
    {
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            IncludeFields = true,
            WriteIndented = false
        };

        private sealed class CachePayload
        {
            public string Stamp { get; set; } = "";
            public GachaReportData Data { get; set; }
        }

        private static string CacheDir =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Random Select", "report_cache");

        private static string FileFor(string poolDir)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(poolDir)) return "";

                string normalized = Path.GetFullPath(poolDir).ToLowerInvariant();
                using (var md5 = MD5.Create())
                {
                    byte[] hash = md5.ComputeHash(Encoding.UTF8.GetBytes(normalized));
                    var sb = new StringBuilder();
                    foreach (byte b in hash) sb.Append(b.ToString("x2"));
                    return Path.Combine(CacheDir, sb + ".cache");
                }
            }
            catch { return ""; }
        }

        /// <summary>缓存是否仍然有效（历史记录自上次查询后没有变化）。</summary>
        public static bool HasCache(string poolDir)
        {
            try
            {
                string file = FileFor(poolDir);
                if (string.IsNullOrEmpty(file) || !File.Exists(file)) return false;

                // 3.77.0-snapshot-17：历史可能拆成多个分片，签名取全部分片的最新时间
                long ticks = HistoryFiles.GetLastWriteTicks(poolDir);
                if (ticks <= 0) return false;

                var payload = ReadPayload(file);
                return payload?.Data != null && string.Equals(payload.Stamp, Stamp(ticks), StringComparison.Ordinal);
            }
            catch { return false; }
        }

        /// <summary>读取缓存里的完整报告数据。命中时跳过统计分析。</summary>
        public static bool TryLoad(string poolDir, out GachaReportData data)
        {
            data = null;
            try
            {
                string file = FileFor(poolDir);
                if (string.IsNullOrEmpty(file) || !File.Exists(file)) return false;

                long ticks = HistoryFiles.GetLastWriteTicks(poolDir);
                if (ticks <= 0) return false;

                var payload = ReadPayload(file);
                if (payload == null || payload.Data == null) return false;
                if (!string.Equals(payload.Stamp, Stamp(ticks), StringComparison.Ordinal)) return false;

                var cached = payload.Data;
                // 3.82.0-Snapshot-1：报告数据结构新增按日统计，旧缓存不能复用
                // （JSON 里没有字段时 DataVersion 反序列化为 0，这里必须拒绝，否则折线图永远是空的）
                if (cached.DataVersion != GachaReportData.CurrentDataVersion) return false;
                // 明细行缓存文件被清理过：聚合数据还能用，但滚动时会缺行，直接判失效重新统计
                if (!cached.IsSimple)
                {
                    if (string.IsNullOrEmpty(cached.RowCacheFile) || !File.Exists(cached.RowCacheFile)) return false;
                    if (cached.TotalRows <= 0) return false;
                }

                if (cached.Entries == null) cached.Entries = new List<GachaReportEntry>();
                data = cached;
                return true;
            }
            catch { return false; }
        }

        /// <summary>
        /// 3.79.0：缓存签名包含语言代码，切换语言后旧缓存自动失效，避免报告串语言。
        /// 3.82.0-Snapshot-1：追加数据版本，升级后旧缓存（没有按日统计）自动作废。
        /// </summary>
        private static string Stamp(long ticks)
            => (ticks > 0 ? ticks.ToString() : "0")
               + "|" + LocalizationService.CurrentKey
               + "|v" + GachaReportData.CurrentDataVersion;

        private static CachePayload ReadPayload(string file)
        {
            try
            {
                string json = File.ReadAllText(file, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(json)) return null;
                if (!json.TrimStart().StartsWith("{", StringComparison.Ordinal)) return null;   // 旧版纯签名缓存
                return JsonSerializer.Deserialize<CachePayload>(json, JsonOptions);
            }
            catch { return null; }
        }

        public static void Save(string poolDir, GachaReportData data)
        {
            try
            {
                string file = FileFor(poolDir);
                if (string.IsNullOrEmpty(file) || data == null) return;

                long ticks = HistoryFiles.GetLastWriteTicks(poolDir);
                if (ticks <= 0) return;

                // 写盘前统一盖版本号：分析器已经写过一次，这里兜底防止旧数据被再次存档
                data.DataVersion = GachaReportData.CurrentDataVersion;

                var payload = new CachePayload { Stamp = Stamp(ticks), Data = data };
                string json = JsonSerializer.Serialize(payload, JsonOptions);

                Directory.CreateDirectory(CacheDir);
                File.WriteAllText(file, json, new UTF8Encoding(false));
            }
            catch { }
        }

        public static void ClearAll()
        {
            try
            {
                if (Directory.Exists(CacheDir)) Directory.Delete(CacheDir, true);
            }
            catch { }
        }

        public static bool HasAny()
        {
            try
            {
                return Directory.Exists(CacheDir)
                    && Directory.GetFiles(CacheDir, "*.cache").Length > 0;
            }
            catch { return false; }
        }
    }
}