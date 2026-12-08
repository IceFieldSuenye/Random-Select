using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace RandomDrawer
{
    /// <summary>单个卡池在「卡池目录级列表状态」里的条目。</summary>
    public struct PoolEntryState
    {
        public bool Starred;
        public int Order;
        public long LastUsedTicks;
    }

    /// <summary>
    /// 卡池目录级的列表状态（收藏 / 自定义顺序 / 最近使用）。
    /// 文件名 pool_list.ini，放在卡池搜索目录根部（如 SelectBox\pool_list.ini），每池一段、段名 = 池子目录名。
    /// **不随单个卡池复制或导出**——它是这台机器上这个卡池目录的显示状态。
    /// 注意：卡池自己的属性（不重复抽取 / 抽卡动画，以及以后封面浮层与备注）仍在池内 ui_state.ini。
    /// </summary>
    public static class PoolListState
    {
        public const string FileName = "pool_list.ini";

        /// <summary>卡池搜索目录 → 该目录下的 pool_list.ini。</summary>
        public static string FileFor(string searchDir)
        {
            if (string.IsNullOrWhiteSpace(searchDir)) return "";
            try { return Path.Combine(searchDir, FileName); }
            catch { return ""; }
        }

        /// <summary>每个卡池目录读一次：段名 → 该池状态。文件不存在时返回空表。</summary>
        public static Dictionary<string, PoolEntryState> Load(string searchDir)
        {
            var map = new Dictionary<string, PoolEntryState>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string file = FileFor(searchDir);
                if (string.IsNullOrEmpty(file) || !File.Exists(file)) return map;

                string[] lines;
                try { lines = File.ReadAllLines(file, Encoding.UTF8); }
                catch { return map; }

                string section = "";
                foreach (string raw in lines)
                {
                    string line = raw.Trim();
                    if (line.Length == 0) continue;
                    if (line.StartsWith(";") || line.StartsWith("#")) continue;

                    if (line.StartsWith("[") && line.EndsWith("]") && line.Length >= 2)
                    {
                        section = line.Substring(1, line.Length - 2);
                        continue;
                    }

                    if (section.Length == 0) continue;

                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;

                    string key = line.Substring(0, eq).Trim();
                    string value = line.Substring(eq + 1).Trim();

                    map.TryGetValue(section, out PoolEntryState entry);

                    if (key.Equals("Starred", StringComparison.OrdinalIgnoreCase))
                    {
                        entry.Starred = value == "1"
                            || value.Equals("true", StringComparison.OrdinalIgnoreCase)
                            || value.Equals("yes", StringComparison.OrdinalIgnoreCase)
                            || value.Equals("on", StringComparison.OrdinalIgnoreCase);
                    }
                    else if (key.Equals("Order", StringComparison.OrdinalIgnoreCase))
                    {
                        int.TryParse(value, out int order);
                        entry.Order = order;
                    }
                    else if (key.Equals("LastUsed", StringComparison.OrdinalIgnoreCase))
                    {
                        long.TryParse(value, out long ticks);
                        entry.LastUsedTicks = ticks;
                    }

                    map[section] = entry;
                }
            }
            catch { }

            return map;
        }

        /// <summary>收藏：单段单键写（原子写，保留其它段与其它键）。</summary>
        public static bool SetStarred(string searchDir, string poolFolder, bool value)
        {
            try
            {
                string file = FileFor(searchDir);
                if (string.IsNullOrEmpty(file) || string.IsNullOrEmpty(poolFolder)) return false;

                IniHelper.LastError = "";
                IniHelper.WriteValue(poolFolder, "Starred", value ? "true" : "false", file);
                return string.IsNullOrEmpty(IniHelper.LastError);
            }
            catch (Exception ex)
            {
                IniHelper.LastError = ex.Message;
                return false;
            }
        }

        /// <summary>最近使用时间：单段单键写。</summary>
        public static void SetLastUsed(string searchDir, string poolFolder, long ticks)
        {
            try
            {
                string file = FileFor(searchDir);
                if (string.IsNullOrEmpty(file) || string.IsNullOrEmpty(poolFolder)) return;
                IniHelper.WriteValue(poolFolder, "LastUsed", ticks.ToString(), file);
            }
            catch { }
        }

        /// <summary>
        /// 顺序：一次整文件重写（不要循环调 WriteValue —— 几百个池会读几百次文件）。
        /// 只改 Order 键，其它键（Starred / LastUsed / 将来新增的键）原样保留。
        /// </summary>
        public static bool SaveOrder(string searchDir, IReadOnlyDictionary<string, int> orders)
        {
            try
            {
                string file = FileFor(searchDir);
                if (string.IsNullOrEmpty(file) || orders == null) return false;

                var ini = IniFile.Load(file);

                foreach (var kv in orders)
                {
                    if (string.IsNullOrEmpty(kv.Key)) continue;
                    ini.Set(kv.Key, "Order", kv.Value.ToString());
                }

                ini.Save(file);
                return true;
            }
            catch (Exception ex)
            {
                IniHelper.LastError = ex.Message;
                return false;
            }
        }

        /// <summary>程序内重命名卡池时迁移段（旧目录名 → 新目录名），保留 Starred / Order / LastUsed。</summary>
        public static void RenameEntry(string searchDir, string oldFolder, string newFolder)
        {
            try
            {
                string file = FileFor(searchDir);
                if (string.IsNullOrEmpty(file) || string.IsNullOrEmpty(oldFolder) || string.IsNullOrEmpty(newFolder)) return;
                if (string.Equals(oldFolder, newFolder, StringComparison.OrdinalIgnoreCase)) return;
                if (!File.Exists(file)) return;

                var ini = IniFile.Load(file);
                if (!ini.HasSection(oldFolder)) return;

                ini.Rename(oldFolder, newFolder);
                ini.Save(file);
            }
            catch { }
        }

        // -----------------------------------------------------------------
        // 极简 INI（只为整文件重写用：保留段顺序与未知键）
        // -----------------------------------------------------------------
        private sealed class IniFile
        {
            private readonly List<string> _sections = new List<string>();
            private readonly Dictionary<string, List<KeyValuePair<string, string>>> _values =
                new Dictionary<string, List<KeyValuePair<string, string>>>(StringComparer.OrdinalIgnoreCase);

            public static IniFile Load(string path)
            {
                var ini = new IniFile();
                try
                {
                    if (!File.Exists(path)) return ini;

                    string section = "";
                    foreach (string raw in File.ReadAllLines(path, Encoding.UTF8))
                    {
                        string line = raw.Trim();
                        if (line.Length == 0) continue;
                        if (line.StartsWith(";") || line.StartsWith("#")) continue;

                        if (line.StartsWith("[") && line.EndsWith("]") && line.Length >= 2)
                        {
                            section = line.Substring(1, line.Length - 2);
                            if (!ini._values.ContainsKey(section))
                            {
                                ini._sections.Add(section);
                                ini._values[section] = new List<KeyValuePair<string, string>>();
                            }
                            continue;
                        }

                        if (section.Length == 0) continue;

                        int eq = line.IndexOf('=');
                        if (eq <= 0) continue;

                        string key = line.Substring(0, eq).Trim();
                        string value = line.Substring(eq + 1).Trim();
                        if (key.Length == 0) continue;

                        var list = ini._values[section];
                        int existing = list.FindIndex(p => p.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
                        if (existing >= 0) list[existing] = new KeyValuePair<string, string>(key, value);
                        else list.Add(new KeyValuePair<string, string>(key, value));
                    }
                }
                catch { }
                return ini;
            }

            public bool HasSection(string section) => _values.ContainsKey(section);

            public void Set(string section, string key, string value)
            {
                if (!_values.TryGetValue(section, out var list))
                {
                    list = new List<KeyValuePair<string, string>>();
                    _values[section] = list;
                    _sections.Add(section);
                }

                int existing = list.FindIndex(p => p.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
                if (existing >= 0) list[existing] = new KeyValuePair<string, string>(key, value);
                else list.Add(new KeyValuePair<string, string>(key, value));
            }

            public void Rename(string oldSection, string newSection)
            {
                if (!_values.TryGetValue(oldSection, out var list)) return;

                // 目标段已存在时合并（把旧段的键搬过去，同名键以旧段为准）
                if (_values.TryGetValue(newSection, out var target))
                {
                    foreach (var kv in list)
                    {
                        int existing = target.FindIndex(p => p.Key.Equals(kv.Key, StringComparison.OrdinalIgnoreCase));
                        if (existing >= 0) target[existing] = kv;
                        else target.Add(kv);
                    }
                    _values.Remove(oldSection);
                    int idx = _sections.FindIndex(s => s.Equals(oldSection, StringComparison.OrdinalIgnoreCase));
                    if (idx >= 0) _sections.RemoveAt(idx);
                    return;
                }

                _values[newSection] = list;
                _values.Remove(oldSection);
                int pos = _sections.FindIndex(s => s.Equals(oldSection, StringComparison.OrdinalIgnoreCase));
                if (pos >= 0) _sections[pos] = newSection;
                else _sections.Add(newSection);
            }

            public void Save(string path)
            {
                var sb = new StringBuilder();
                sb.Append("; Random Select 卡池列表状态（收藏 / 自定义顺序 / 最近使用）\r\n");
                sb.Append("; 本文件属于「卡池目录」，不随单个卡池复制或导出。\r\n");

                foreach (string section in _sections)
                {
                    if (!_values.TryGetValue(section, out var list) || list.Count == 0) continue;

                    sb.Append("\r\n[").Append(section).Append("]\r\n");
                    foreach (var kv in list)
                        sb.Append(kv.Key).Append('=').Append(kv.Value).Append("\r\n");
                }

                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);

                byte[] bytes = new UTF8Encoding(false).GetBytes(sb.ToString());

                string tmp = path + ".tmp";
                try
                {
                    File.WriteAllBytes(tmp, bytes);
                    if (File.Exists(path)) File.Replace(tmp, path, null);
                    else File.Move(tmp, path);
                }
                catch
                {
                    try { File.WriteAllBytes(path, bytes); } catch { }
                }
            }
        }
    }
}
