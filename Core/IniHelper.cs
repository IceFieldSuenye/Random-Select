using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace RandomDrawer
{
    /// <summary>
    /// 纯 C# 实现的 INI 读写（UTF-8 编码，支持中文路径和值）
    /// </summary>
    public static class IniHelper
    {
        /// <summary>最近一次写入失败的原因（为空表示成功）。</summary>
        public static string LastError = "";

        public static string ReadValue(string section, string key, string defaultValue, string filePath)
        {
            if (!File.Exists(filePath)) return defaultValue;

            try
            {
                if (!TryReadAllLines(filePath, out string[] lines, out _)) return defaultValue;
                string currentSection = "";
                foreach (var rawLine in lines)
                {
                    string line = rawLine.Trim();
                    if (string.IsNullOrEmpty(line)) continue;
                    if (line.StartsWith(";") || line.StartsWith("#")) continue;

                    if (line.StartsWith("[") && line.EndsWith("]"))
                    {
                        currentSection = line.Substring(1, line.Length - 2).Trim();
                        continue;
                    }

                    int eqIndex = line.IndexOf('=');
                    if (eqIndex < 0) continue;

                    string k = line.Substring(0, eqIndex).Trim();
                    string v = line.Substring(eqIndex + 1).Trim();

                    if (currentSection.Equals(section, StringComparison.OrdinalIgnoreCase) &&
                        k.Equals(key, StringComparison.OrdinalIgnoreCase))
                    {
                        return v;
                    }
                }
            }
            catch { }
            return defaultValue;
        }

        /// <summary>
        /// 读取布尔配置：兼容旧版本的 1 / 0，也接受 true / false、yes / no、on / off。
        /// 新版本统一写成 true / false（配置文件里更直观）。
        /// </summary>
        public static bool ReadBool(string section, string key, bool defaultValue, string filePath)
        {
            string raw = (ReadValue(section, key, "", filePath) ?? "").Trim();
            if (raw.Length == 0) return defaultValue;

            if (raw == "1"
                || raw.Equals("true", StringComparison.OrdinalIgnoreCase)
                || raw.Equals("yes", StringComparison.OrdinalIgnoreCase)
                || raw.Equals("on", StringComparison.OrdinalIgnoreCase))
                return true;

            if (raw == "0"
                || raw.Equals("false", StringComparison.OrdinalIgnoreCase)
                || raw.Equals("no", StringComparison.OrdinalIgnoreCase)
                || raw.Equals("off", StringComparison.OrdinalIgnoreCase))
                return false;

            return defaultValue;
        }

        /// <summary>写入布尔配置：统一写 true / false。</summary>
        public static void WriteBool(string section, string key, bool value, string filePath)
        {
            WriteValue(section, key, value ? "true" : "false", filePath);
        }

        /// <summary>写入单个键：整文件读 → 改 → 写。批量修改请用 <see cref="BeginBatch"/> / <see cref="WriteMany"/>。</summary>
        public static void WriteValue(string section, string key, string value, string filePath)
        {
            // 3.82.1：批次模式期间只改内存，由 EndBatch 统一落盘
            if (_batchLines != null && string.Equals(_batchPath, filePath, StringComparison.OrdinalIgnoreCase))
            {
                try { ApplyValue(_batchLines, section, key, value ?? ""); }
                catch (Exception ex) { LastError = ex.Message; }
                return;
            }

            WriteMany(filePath, new[] { (section, key, value ?? "") });
        }

        /// <summary>
        /// 3.82.1：批量写入 —— 一次读文件、逐条修改、一次写盘。
        /// 原先每个键都整文件读 + 临时文件 + File.Replace，启动期 50 多个键要写 100 多次。
        /// </summary>
        public static void WriteMany(string filePath, IEnumerable<(string Section, string Key, string Value)> values)
        {
            try
            {
                EnsureDirectory(filePath);

                var lines = new List<string>();
                if (File.Exists(filePath))
                {
                    if (!TryReadAllLines(filePath, out string[] existing, out string readError))
                    {
                        LastError = readError;
                        return;
                    }
                    lines.AddRange(existing);
                }

                foreach (var item in values)
                {
                    if (item.Section == null || item.Key == null) continue;
                    ApplyValue(lines, item.Section, item.Key, item.Value ?? "");
                }

                WriteLinesAtomic(filePath, lines);
            }
            catch (Exception ex) { LastError = ex.Message; }
        }

        /// <summary>3.82.1：开始批次 —— 之后的 WriteValue 只改内存，直到 EndBatch 一次落盘。</summary>
        public static void BeginBatch(string filePath)
        {
            if (_batchLines != null && string.Equals(_batchPath, filePath, StringComparison.OrdinalIgnoreCase)) return;

            EndBatch();
            try
            {
                EnsureDirectory(filePath);

                var lines = new List<string>();
                if (File.Exists(filePath))
                {
                    if (!TryReadAllLines(filePath, out string[] existing, out string readError))
                    {
                        _batchLines = null;
                        _batchPath = null;
                        LastError = readError;
                        return;
                    }
                    lines.AddRange(existing);
                }

                _batchLines = lines;
                _batchPath = filePath;
            }
            catch (Exception ex)
            {
                _batchLines = null;
                _batchPath = null;
                LastError = ex.Message;
            }
        }

        /// <summary>3.82.1：结束批次并一次落盘。</summary>
        public static void EndBatch()
        {
            var lines = _batchLines;
            var path = _batchPath;
            _batchLines = null;
            _batchPath = null;

            if (lines == null || string.IsNullOrEmpty(path)) return;
            WriteLinesAtomic(path, lines);
        }

        private static List<string> _batchLines;
        private static string _batchPath;

        private static void EnsureDirectory(string filePath)
        {
            string dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);
        }

        /// <summary>把一条键值写进内存里的行集合：有则替换，没有则插在所属段的末尾；段不存在就新建。</summary>
        private static void ApplyValue(List<string> lines, string section, string key, string value)
        {
            string currentSection = "";
            bool sectionFound = false;
            int keyLine = -1;
            int insertAt = -1;

            for (int i = 0; i < lines.Count; i++)
            {
                string line = lines[i].Trim();
                if (string.IsNullOrEmpty(line)) continue;

                if (line.StartsWith("[") && line.EndsWith("]"))
                {
                    // 已经离开目标 section，且段内没找到这个键 → 插在段内最后一条之后
                    if (sectionFound && keyLine < 0) break;
                    currentSection = line.Substring(1, line.Length - 2).Trim();
                    if (currentSection.Equals(section, StringComparison.OrdinalIgnoreCase))
                    {
                        sectionFound = true;
                        insertAt = i + 1;
                    }
                    continue;
                }

                if (currentSection.Equals(section, StringComparison.OrdinalIgnoreCase))
                {
                    int eqIndex = line.IndexOf('=');
                    if (eqIndex >= 0
                        && line.Substring(0, eqIndex).Trim().Equals(key, StringComparison.OrdinalIgnoreCase))
                    {
                        keyLine = i;
                        break;
                    }
                    insertAt = i + 1;
                }
            }

            if (keyLine >= 0)
            {
                lines[keyLine] = $"{key}={value}";
                return;
            }

            if (sectionFound)
            {
                int at = insertAt >= 0 && insertAt <= lines.Count ? insertAt : lines.Count;
                lines.Insert(at, $"{key}={value}");
                return;
            }

            if (lines.Count > 0 && !string.IsNullOrEmpty(lines[lines.Count - 1].Trim()))
                lines.Add("");
            lines.Add($"[{section}]");
            lines.Add($"{key}={value}");
        }

        private static void WriteLinesAtomic(string filePath, List<string> lines)
        {
            string text = lines.Count == 0
                ? ""
                : string.Join(Environment.NewLine, lines) + Environment.NewLine;
            if (!PoolContentStore.TryWriteAllText(filePath, text, out string detail))
                LastError = detail;
        }

        private static bool TryReadAllLines(string filePath, out string[] lines, out string detail)
        {
            lines = Array.Empty<string>();
            detail = "";
            if (!PoolContentStore.TryReadAllText(filePath, out string text, out detail))
                return false;

            var result = new List<string>();
            using var reader = new StringReader(text);
            string? line;
            while ((line = reader.ReadLine()) != null)
                result.Add(line);
            lines = result.ToArray();
            return true;
        }
    }
}
