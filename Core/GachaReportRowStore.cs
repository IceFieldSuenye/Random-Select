using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace RandomDrawer
{
    /// <summary>
    /// 抽取报告明细的磁盘行缓存（3.79.1-Snapshot-3）。
    ///
    /// 背景：高级抽卡规则下，一条历史记录就是一条报告明细（例如 7.7 万条 ★3）。
    /// 以前把全部明细放进内存并逐条创建 UI 元素，进入报告页时会长时间卡住窗口。
    /// 现在分析阶段边读边统计，同时把每条明细按行写入缓存文件；
    /// 页面按「可见范围」从文件读段渲染，内存里只保留当前窗口附近的几段。
    /// 文件格式：UTF-8，每行一条记录，Tab 分隔：
    ///   名称 \t 抽数 \t 累计 \t 是否UP(1/0) \t 附加信息 \t 颜色 \t 头像路径
    /// 字段内的 Tab / 换行转义为空格（名称与附加信息本身不会包含这些字符）。
    /// </summary>
    public static class GachaReportRowStore
    {
        private static string CacheDir =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Random Select", "report_cache");

        private static string FileFor(string poolDir)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(poolDir)) return "";

                string normalized = Path.GetFullPath(poolDir).ToLowerInvariant();
                using (var md5 = System.Security.Cryptography.MD5.Create())
                {
                    byte[] hash = md5.ComputeHash(Encoding.UTF8.GetBytes(normalized));
                    var sb = new StringBuilder();
                    foreach (byte b in hash) sb.Append(b.ToString("x2"));
                    return Path.Combine(CacheDir, sb.ToString() + ".rows");
                }
            }
            catch { return ""; }
        }

        /// <summary>该卡池的明细缓存文件路径（不存在时也返回路径，用于写入）。</summary>
        public static string GetPath(string poolDir) => FileFor(poolDir);

        /// <summary>删除某卡池的明细缓存（历史变化 / 语言切换时重建）。</summary>
        public static void Delete(string poolDir)
        {
            try
            {
                string path = FileFor(poolDir);
                if (!string.IsNullOrEmpty(path) && File.Exists(path)) File.Delete(path);
            }
            catch { }
        }

        public static string Escape(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            return value.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
        }

        public static void WriteLine(TextWriter writer, GachaReportEntry entry)
        {
            if (writer == null || entry == null) return;
            writer.WriteLine(
                Escape(entry.Name) + "\t" +
                entry.Pulls.ToString() + "\t" +
                entry.Cumulative.ToString() + "\t" +
                (entry.IsUp ? "1" : "0") + "\t" +
                Escape(entry.Detail) + "\t" +
                Escape(entry.ColorHex) + "\t" +
                Escape(entry.AvatarPath));
        }

        /// <summary>从第 startLine 行（0 起）开始读取最多 count 行。</summary>
        public static List<GachaReportEntry> ReadRange(string path, int startLine, int count)
        {
            var list = new List<GachaReportEntry>(Math.Min(256, Math.Max(0, count)));
            if (string.IsNullOrEmpty(path) || !File.Exists(path) || startLine < 0 || count <= 0) return list;

            try
            {
                using (var reader = new StreamReader(path, Encoding.UTF8))
                {
                    int index = 0;
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        if (index++ < startLine) continue;

                        var entry = Parse(line);
                        if (entry != null) list.Add(entry);

                        if (list.Count >= count) break;
                    }
                }
            }
            catch { }

            return list;
        }

        public static int CountLines(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return 0;

                int count = 0;
                using (var reader = new StreamReader(path, Encoding.UTF8))
                {
                    while (reader.ReadLine() != null) count++;
                }
                return count;
            }
            catch { return 0; }
        }

        private static GachaReportEntry Parse(string line)
        {
            try
            {
                if (string.IsNullOrEmpty(line)) return null;

                var parts = line.Split('\t');
                if (parts.Length < 4) return null;

                return new GachaReportEntry
                {
                    Name = parts[0],
                    Pulls = int.TryParse(parts[1], out int pulls) ? pulls : 0,
                    Cumulative = int.TryParse(parts[2], out int cumulative) ? cumulative : 0,
                    IsUp = parts[3] == "1",
                    Detail = parts.Length > 4 ? parts[4] : "",
                    ColorHex = parts.Length > 5 ? parts[5] : "",
                    AvatarPath = parts.Length > 6 ? parts[6] : ""
                };
            }
            catch { return null; }
        }
    }
}