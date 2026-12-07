using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows;

namespace RandomDrawer
{
    /// <summary>语言文件元信息（来自 .lang 的 [Language] 段）。</summary>
    public sealed class LanguageInfo
    {
        /// <summary>语言自称，如「简体中文」「English」；不随界面语言变化。</summary>
        public string Name { get; set; } = "";

        /// <summary>地区文本，如「中国大陆」「US」；可为空（空也视为一个独立取值）。</summary>
        public string Region { get; set; } = "";

        public string Author { get; set; } = "";
        public string Version { get; set; } = "";
        public string Direction { get; set; } = "LTR";
        public string FilePath { get; set; } = "";

        /// <summary>嵌入资源里的文件名（如 zh-CN），仅 <see cref="IsEmbedded"/> 时使用。</summary>
        public string EmbeddedPathName { get; set; } = "";

        public bool IsBuiltIn { get; set; }
        public bool IsEmbedded { get; set; }
        public bool IsReadable { get; set; } = true;
        public int StringCount { get; set; }

        /// <summary>相对中文基准缺失的条目数（0 表示完整）。</summary>
        public int MissingCount { get; set; }

        /// <summary>是否完整：可读且覆盖中文基准的全部条目（只有完整语言才能当替代语言）。</summary>
        public bool IsComplete => IsReadable && MissingCount == 0;

        /// <summary>唯一标识：Language + Region 文本组合（Region 为空也算一个独立取值）。</summary>
        public string Key => LocalizationService.LanguageKey(Name, Region);

        /// <summary>选项下拉框里显示的名字：语言自名 + 地区，如「简体中文(中国大陆)」「English(US)」。</summary>
        public string DisplayName
        {
            get
            {
                string name = string.IsNullOrWhiteSpace(Name) ? "?" : Name;
                return string.IsNullOrWhiteSpace(Region) ? name : name + "(" + Region + ")";
            }
        }
    }

    /// <summary>同一门语言（Language + Region 相同）在目录里对应多个文件时的分组。</summary>
    public sealed class LanguageGroup
    {
        public string Key { get; set; } = "";
        public string DisplayName { get; set; } = "";
        public List<LanguageInfo> Files { get; set; } = new List<LanguageInfo>();
        public LanguageInfo? Active { get; set; }
    }

    /// <summary>
    /// 3.79.0 多语言：命名空间 ID → 文本的运行时服务。
    /// <para>
    /// 语言文件的唯一标识是 [Language] 段里的 Language + Region 文本组合（不再有 Code 字段）。
    /// 内置语言文件放在 exe 同目录的 Resource\*.lang（同时嵌入程序集，文件缺失时用嵌入副本兜底）；
    /// 用户语言文件放在「用户设置的资源目录」（settings.ini [Paths] ResourceDir）的 *.lang。
    /// 中文（简体中文/中国大陆）是基准：界面上所有 ID 都必须在中文文件里有条目；其他语言缺的条目自动补全。
    /// </para>
    /// </summary>
    public static class LocalizationService
    {
        public const string DefaultName = "简体中文";
        public const string DefaultRegion = "中国大陆";
        public const string EnglishName = "English";
        public const string EnglishRegion = "US";

        /// <summary>语言唯一标识：Language + Region（用不可见分隔符，避免名称里含分隔符时冲突）。</summary>
        public static string LanguageKey(string? name, string? region) => (name ?? "").Trim() + "\u0001" + (region ?? "").Trim();

        public static string DefaultKey => LanguageKey(DefaultName, DefaultRegion);
        public static string EnglishKey => LanguageKey(EnglishName, EnglishRegion);

        /// <summary>当前语言唯一标识（Language + Region）。</summary>
        public static string CurrentKey { get; private set; } = DefaultKey;

        /// <summary>替代语言唯一标识——当前语言文件不完整时用它的条目补全；必须完整。</summary>
        public static string FallbackKey { get; set; } = DefaultKey;

        /// <summary>可选语言列表（同组只保留当前生效的一个文件）。</summary>
        public static readonly List<LanguageInfo> Languages = new List<LanguageInfo>();

        /// <summary>语言卡片里需要让用户选择「哪个文件生效」的组（同 Language+Region 多个文件）。</summary>
        public static readonly List<LanguageGroup> DuplicateGroups = new List<LanguageGroup>();

        /// <summary>用户对重复组的选择：唯一标识 → 文件完整路径（持久化在 settings.ini [UI] LanguageFileChoices）。</summary>
        public static readonly Dictionary<string, string> FileChoices = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>语言切换完成后触发（UI 层据此重建页面 / 刷新标题）。</summary>
        public static event Action? LanguageChanged;

        /// <summary>当前语言缺多少条（已用中文/替代语言补全），用于「语言」卡片显示提示。</summary>
        public static int MissingCount => _missing.Count;

        /// <summary>当前语言条目（找不到时返回 null）。</summary>
        public static LanguageInfo? CurrentLanguage => FindByKey(CurrentKey);

        private static readonly Dictionary<string, string> _current = new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, string> _fallback = new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, string> _fallbackLanguage = new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly HashSet<string> _missing = new HashSet<string>(StringComparer.Ordinal);
        private static ResourceDictionary? _activeDictionary;

        public static string BuiltInDir => Path.Combine(App.BaseDir, "Resource");

        public static string ExternalDir => App.ResourcesDir ?? "";

        // ================================================================
        // 初始化 / 切换
        // ================================================================

        /// <summary>启动时调用：加载中文基准、扫描可用语言、应用指定语言（不触发 UI 重建事件）。</summary>
        public static void Initialize(string? name, string? region)
        {
            _fallback.Clear();
            _current.Clear();
            _missing.Clear();

            string zhPath = Path.Combine(BuiltInDir, "zh-CN.lang");
            if (!ReadLanguageFile(zhPath, _fallback, out _))
                ReadEmbeddedLanguage("zh-CN", _fallback, out _);

            Scan();
            string key = LanguageKey(name, region);
            if (string.IsNullOrWhiteSpace((name ?? "").Trim()) && string.IsNullOrWhiteSpace((region ?? "").Trim()))
                key = DefaultKey;
            SetLanguage(key, raiseEvent: false);
        }

        /// <summary>
        /// 切换语言并立即生效：重新加载字典 → 替换 Application 资源字典（DynamicResource 自动刷新）
        /// → 触发 <see cref="LanguageChanged"/> 让代码里写死的文本重建。
        /// </summary>
        public static void SetLanguage(string key, bool raiseEvent = true)
        {
            if (string.IsNullOrWhiteSpace(key)) key = DefaultKey;

            var info = FindByKey(key);
            var dict = new Dictionary<string, string>(StringComparer.Ordinal);
            bool loaded = false;
            string resolvedKey = key;
            if (info != null && info.IsReadable)
                loaded = LoadInto(info, dict);

            // 指定语言文件读不到 / 不存在：英文系统 → en-US 兜底，其余 → 中文。
            if (!loaded)
            {
                string fallbackKey = ResolveFallbackKey();
                if (!string.Equals(fallbackKey, DefaultKey, StringComparison.Ordinal))
                {
                    var fb = FindByKey(fallbackKey);
                    if (fb != null && fb.IsReadable)
                    {
                        loaded = LoadInto(fb, dict);
                        if (loaded) resolvedKey = fallbackKey;
                    }
                }
                if (!loaded)
                {
                    foreach (var kv in _fallback) dict[kv.Key] = kv.Value;
                    resolvedKey = DefaultKey;
                }
                RuntimeLog.Info($"语言文件不可用，回退到 {DisplayNameOf(resolvedKey)}");
            }

            // 替代语言：仅当与当前语言不同且完整时加载（用于补全当前语言的缺失条目）
            _fallbackLanguage.Clear();
            if (!string.Equals(FallbackKey, resolvedKey, StringComparison.Ordinal))
            {
                var alt = FindByKey(FallbackKey);
                if (alt != null && alt.IsReadable && alt.IsComplete)
                    LoadInto(alt, _fallbackLanguage);
                else if (alt != null)
                    RuntimeLog.Info($"替代语言不可用或不完整，已忽略：{alt.DisplayName}");
            }

            _current.Clear();
            // 先铺中文基准，再用替代语言覆盖，最后用当前语言覆盖
            foreach (var kv in _fallback) _current[kv.Key] = kv.Value;
            foreach (var kv in _fallbackLanguage) _current[kv.Key] = kv.Value;
            foreach (var kv in dict) _current[kv.Key] = kv.Value;

            CurrentKey = resolvedKey;
            _missing.Clear();
            // 计算缺失数：当前语言文件里没有、靠中文基准/替代语言补全的条目
            if (!string.Equals(resolvedKey, DefaultKey, StringComparison.Ordinal))
            {
                foreach (var k in _current.Keys)
                    if (!dict.ContainsKey(k)) _missing.Add(k);
            }

            ApplyDictionaryToResources();
            if (raiseEvent) LanguageChanged?.Invoke();
        }

        /// <summary>
        /// 设置替代语言。成功返回 null，失败返回本地化错误文本。
        /// 替代语言必须完整（覆盖中文基准全部条目）；中文本身是基准，直接允许。
        /// </summary>
        public static string? SetFallbackLanguage(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) key = DefaultKey;
            var info = FindByKey(key);
            if (info == null) return Get("Options.Language.FallbackMissing");
            if (!info.IsReadable) return Get("Options.Language.FallbackUnreadable");
            if (!string.Equals(key, DefaultKey, StringComparison.Ordinal))
            {
                int missing = CountMissing(key);
                if (missing > 0)
                    return Format("Options.Language.FallbackIncompleteFormat", info.DisplayName, missing);
            }

            FallbackKey = key;
            // 重新合成当前字典（缺失条目改用替代语言），并刷新界面
            SetLanguage(CurrentKey, raiseEvent: true);
            return null;
        }

        /// <summary>统计指定语言相对中文基准缺失的条目数（不存在 / 不可读返回 -1）。</summary>
        public static int CountMissing(string key)
        {
            var info = FindByKey(key);
            if (info == null || !info.IsReadable) return -1;
            var dict = new Dictionary<string, string>(StringComparer.Ordinal);
            LoadInto(info, dict);
            if (dict.Count == 0) return -1;
            int n = 0;
            foreach (var k in _fallback.Keys)
                if (!dict.ContainsKey(k)) n++;
            return n;
        }

        /// <summary>用户为某个重复组选择生效文件：记录选择并立即重新扫描/应用。</summary>
        public static void SetFileChoice(string key, string filePath)
        {
            if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(filePath)) return;
            FileChoices[key] = filePath;
            App.SaveSettings();
            Scan();
            SetLanguage(CurrentKey, raiseEvent: true);
        }

        /// <summary>系统语言回退：英文系统 → en-US；其余 → 中文。</summary>
        private static string ResolveFallbackKey()
        {
            try
            {
                string ui = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
                if (string.Equals(ui, "en", StringComparison.OrdinalIgnoreCase)) return EnglishKey;
            }
            catch { }
            return DefaultKey;
        }

        /// <summary>把当前字典并入 Application.Resources（替换上一次的语言字典）。</summary>
        private static void ApplyDictionaryToResources()
        {
            var app = Application.Current;
            if (app == null) return;
            try
            {
                var rd = new ResourceDictionary();
                foreach (var kv in _current) rd[kv.Key] = kv.Value;

                if (_activeDictionary != null) app.Resources.MergedDictionaries.Remove(_activeDictionary);
                _activeDictionary = rd;
                app.Resources.MergedDictionaries.Add(rd);
            }
            catch (Exception ex) { RuntimeLog.Error(ex, "应用语言资源字典失败"); }
        }

        // ================================================================
        // 取词
        // ================================================================

        /// <summary>按命名空间 ID 取文本；找不到时回退中文基准，再找不到返回 ID 本身（并记一条缺失）。</summary>
        public static string Get(string id)
        {
            if (string.IsNullOrEmpty(id)) return "";
            if (_current.TryGetValue(id, out var text)) return text;
            if (_fallback.TryGetValue(id, out var zh)) return zh;
            _missing.Add(id);
            RuntimeLog.Info($"缺少语言条目：{id}");
            return id;
        }

        /// <summary>按命名空间 ID 取值并做 string.Format（ID 文本里用 {0} {1} 占位）。</summary>
        public static string Format(string id, params object?[] args)
        {
            string template = Get(id);
            try { return string.Format(template, args); }
            catch { return template; }
        }

        /// <summary>语言文件里的文件对话框筛选器是不可信数据，结构非法时回退默认值，避免对话框崩溃。</summary>
        public static string SafeFilter(string raw, string fallback = "All files|*.*")
        {
            string fb = string.IsNullOrWhiteSpace(fallback) ? "All files|*.*" : fallback;
            if (string.IsNullOrWhiteSpace(raw)) return fb;
            var parts = raw.Split('|');
            if (parts.Length < 2 || (parts.Length % 2) != 0) return fb;
            for (int i = 0; i < parts.Length; i += 2)
            {
                if (string.IsNullOrWhiteSpace(parts[i]) || string.IsNullOrWhiteSpace(parts[i + 1])) return fb;
                if (parts[i + 1].IndexOf('*') < 0 && parts[i + 1].IndexOf('.') < 0) return fb;
            }
            return raw;
        }

        /// <summary>3.79.0-Snapshot-11：预设名（gacha_settings.ini 中的数据值）按界面语言显示。</summary>
        public static string PresetDisplayName(string? presetName)
        {
            if (string.IsNullOrEmpty(presetName)) return presetName ?? "";
            switch (presetName)
            {
                case "崩坏：星穹铁道": return Get("Advanced.Preset.StarRail");
                case "蔚蓝档案（旧）": return Get("Advanced.Preset.BAOld");
                case "蔚蓝档案（新）": return Get("Advanced.Preset.BANew");
                default: return presetName;
            }
        }

        public static bool TryGet(string id, out string text)
        {
            if (!string.IsNullOrEmpty(id) && _current.TryGetValue(id, out var v)) { text = v; return true; }
            if (!string.IsNullOrEmpty(id) && _fallback.TryGetValue(id, out var zh)) { text = zh; return true; }
            text = "";
            return false;
        }

        // ================================================================
        // 扫描 / 发现 / 导入
        // ================================================================

        /// <summary>重新扫描内置目录与资源目录（不改变当前语言）。同 Language+Region 的多个文件按用户选择/规则选一个生效。</summary>
        public static void Scan()
        {
            // 3.79.1-Snapshot-3：记住上次扫描成功的条目。语言文件被占用 / 被临时改坏时，
            // 旧条目继续留在列表里，不会「从下拉框消失 → 界面悄悄回退中文 → 设置被固化」。
            var previous = new Dictionary<string, LanguageInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (var info in Languages)
            {
                if (!string.IsNullOrWhiteSpace(info.FilePath) && !previous.ContainsKey(info.FilePath))
                    previous[info.FilePath] = info;
            }

            Languages.Clear();
            DuplicateGroups.Clear();

            var byKey = new Dictionary<string, List<LanguageInfo>>(StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            AddFilesFromDirectory(BuiltInDir, isBuiltIn: true, byKey, seen, previous);
            AddFilesFromDirectory(ExternalDir, isBuiltIn: false, byKey, seen, previous);

            // 内置语言文件缺失（单文件发布 / 用户删了目录）→ 用嵌入资源兜底
            foreach (var (code, name, region) in new[] { ("zh-CN", DefaultName, DefaultRegion), ("en-US", EnglishName, EnglishRegion) })
            {
                string key = LanguageKey(name, region);
                if (byKey.ContainsKey(key)) continue;
                var probe = new Dictionary<string, string>(StringComparer.Ordinal);
                if (ReadEmbeddedLanguage(code, probe, out var embedded))
                {
                    embedded.IsBuiltIn = true;
                    embedded.IsEmbedded = true;
                    embedded.EmbeddedPathName = code;
                    embedded.StringCount = probe.Count;
                    if (_fallback.Count > 0)
                        embedded.MissingCount = _fallback.Keys.Count(k => !probe.ContainsKey(k));
                    LogUnknownKeys(probe.Keys, embedded.DisplayName);
                    byKey[key] = new List<LanguageInfo> { embedded };
                }
            }

            // 中文必须在列表里（文件缺失时也给一个不可读条目，界面仍能显示「简体中文(中国大陆)」）
            if (!byKey.ContainsKey(DefaultKey))
                byKey[DefaultKey] = new List<LanguageInfo>
                {
                    new LanguageInfo { Name = DefaultName, Region = DefaultRegion, IsBuiltIn = true, IsReadable = false }
                };

            foreach (var kv in byKey)
            {
                var files = kv.Value
                    .OrderByDescending(l => l.IsBuiltIn ? 1 : 0) // 外部文件优先
                    .ThenBy(l => l.FilePath, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                var active = PickActiveFile(kv.Key, files);
                Languages.Add(active);
                if (files.Count > 1)
                {
                    DuplicateGroups.Add(new LanguageGroup
                    {
                        Key = kv.Key,
                        DisplayName = active.DisplayName,
                        Files = files,
                        Active = active
                    });
                }
            }

            Languages.Sort((a, b) =>
            {
                int c = (a.IsBuiltIn ? 0 : 1).CompareTo(b.IsBuiltIn ? 0 : 1);
                return c != 0 ? c : string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase);
            });
        }

        private static void AddFilesFromDirectory(string dir, bool isBuiltIn, Dictionary<string, List<LanguageInfo>> byKey, HashSet<string> seen,
            Dictionary<string, LanguageInfo> previous)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(dir, "*.lang", SearchOption.TopDirectoryOnly).ToList(); }
            catch { return; }

            foreach (var file in files)
            {
                string full;
                try { full = Path.GetFullPath(file); } catch { continue; }
                if (!seen.Add(full)) continue;

                var dict = new Dictionary<string, string>(StringComparer.Ordinal);
                if (!ReadLanguageFile(full, dict, out var info))
                {
                    RuntimeLog.Info($"语言文件读取失败：{full}");
                    // 上一次能读、这一次读失败：保留旧条目（标记不可读），避免语言从列表里消失
                    if (previous.TryGetValue(full, out var kept))
                    {
                        kept.IsReadable = false;
                        RuntimeLog.Info($"保留上次扫描到的语言条目：{kept.DisplayName}（{full}）");
                        if (!byKey.TryGetValue(kept.Key, out var keptList))
                        {
                            keptList = new List<LanguageInfo>();
                            byKey[kept.Key] = keptList;
                        }
                        if (!keptList.Contains(kept)) keptList.Add(kept);
                    }
                    continue;
                }
                info.FilePath = full;
                info.IsBuiltIn = isBuiltIn;
                info.IsReadable = true;
                info.StringCount = dict.Count;
                if (_fallback.Count > 0)
                    info.MissingCount = _fallback.Keys.Count(k => !dict.ContainsKey(k));
                LogUnknownKeys(dict.Keys, info.DisplayName);

                string key = info.Key;
                if (!byKey.TryGetValue(key, out var list))
                {
                    list = new List<LanguageInfo>();
                    byKey[key] = list;
                }
                list.Add(info);
            }
        }

        /// <summary>
        /// 同组多个文件时选出生效文件：用户上次的选择 → 外部文件优先 → 修改时间最新 → 文件名排序。
        /// </summary>
        private static LanguageInfo PickActiveFile(string key, List<LanguageInfo> files)
        {
            if (FileChoices.TryGetValue(key, out var chosenPath) && !string.IsNullOrWhiteSpace(chosenPath))
            {
                var chosen = files.FirstOrDefault(f => string.Equals(f.FilePath, chosenPath, StringComparison.OrdinalIgnoreCase));
                if (chosen != null) return chosen;
            }
            var outside = files.Where(f => !f.IsBuiltIn).ToList();
            var pool = outside.Count > 0 ? outside : files;
            // 3.79.1-Snapshot-3：优先选能读的文件——读失败被保留的旧条目只用于列表展示，不当生效语言。
            var readable = pool.Where(f => f.IsReadable).ToList();
            if (readable.Count > 0) pool = readable;
            return pool
                .OrderByDescending(SafeWriteTime)
                .ThenBy(f => f.FilePath, StringComparer.OrdinalIgnoreCase)
                .First();
        }

        private static DateTime SafeWriteTime(LanguageInfo info)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(info.FilePath) && File.Exists(info.FilePath))
                    return File.GetLastWriteTimeUtc(info.FilePath);
            }
            catch { }
            return DateTime.MinValue;
        }

        /// <summary>
        /// 语言文件里多出来的条目（用户手写拼错、旧版本残留）静默忽略——不参与界面文本、
        /// 不改变「完整性」判断（完整性只按中文基准的命名空间 ID 集合统计），只在运行日志里记录。
        /// </summary>
        private static void LogUnknownKeys(IEnumerable<string> keys, string displayName)
        {
            if (_fallback.Count == 0) return;
            var unknown = keys.Where(k => !_fallback.ContainsKey(k)).ToList();
            if (unknown.Count == 0) return;
            foreach (var key in unknown.Take(20))
                RuntimeLog.Warn($"语言文件包含未知条目（已忽略）：{displayName} → {key}");
            if (unknown.Count > 20)
                RuntimeLog.Warn($"语言文件 {displayName} 另有 {unknown.Count - 20} 个未知条目（已忽略）");
        }

        /// <summary>查找指定语言标识当前生效的条目。</summary>
        public static LanguageInfo? FindByKey(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) return null;
            return Languages.FirstOrDefault(l => string.Equals(l.Key, key, StringComparison.Ordinal));
        }

        /// <summary>查找语言文件路径对应的条目（找不到返回 null）。</summary>
        public static LanguageInfo? FindByFile(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath)) return null;
            string full;
            try { full = Path.GetFullPath(filePath); } catch { full = filePath; }
            return Languages.FirstOrDefault(l => !string.IsNullOrWhiteSpace(l.FilePath)
                && string.Equals(Path.GetFullPath(l.FilePath), full, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>查找声明了指定 Language+Region、但不是 excludeFile 的另一个文件（用于导入时询问替换）。</summary>
        public static LanguageInfo? FindConflictFile(string key, string excludeFile)
        {
            if (string.IsNullOrWhiteSpace(key)) return null;
            string fullExclude;
            try { fullExclude = Path.GetFullPath(excludeFile); } catch { fullExclude = excludeFile; }
            var group = DuplicateGroups.FirstOrDefault(g => string.Equals(g.Key, key, StringComparison.Ordinal));
            if (group != null)
            {
                var hit = group.Files.FirstOrDefault(f => !string.Equals(Path.GetFullPath(f.FilePath), fullExclude, StringComparison.OrdinalIgnoreCase));
                if (hit != null) return hit;
            }
            var active = FindByKey(key);
            if (active != null && !string.IsNullOrWhiteSpace(active.FilePath)
                && !string.Equals(Path.GetFullPath(active.FilePath), fullExclude, StringComparison.OrdinalIgnoreCase))
                return active;
            return null;
        }

        /// <summary>语言显示名（找不到时返回 key 本身）。</summary>
        public static string DisplayNameOf(string key)
        {
            var info = FindByKey(key);
            return info != null ? info.DisplayName : key;
        }

        /// <summary>
        /// 扫描资源目录里「新发现 / 内容有变化」的语言文件（用于启动时的「发现新的语言文件」弹窗）。
        /// 返回的文件不会自动加入列表，调用方询问后再调用 <see cref="AcceptDiscovered"/>。
        /// </summary>
        public static List<LanguageInfo> DiscoverNewFiles()
        {
            var result = new List<LanguageInfo>();
            string dir = ExternalDir;
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return result;

            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(dir, "*.lang", SearchOption.TopDirectoryOnly).ToList(); }
            catch { return result; }

            foreach (var file in files)
            {
                string sig = SignatureOf(file);
                if (App.SeenLanguageFiles.TryGetValue(file, out var old) && string.Equals(old, sig, StringComparison.Ordinal)) continue;

                var dict = new Dictionary<string, string>(StringComparer.Ordinal);
                if (!ReadLanguageFile(file, dict, out var info)) continue;
                info.FilePath = file;
                result.Add(info);
            }
            return result;
        }

        /// <summary>用户对发现弹窗选「是」：标记已询问（持久化，下次不再弹），并把该文件纳入列表（不切换语言）。</summary>
        public static void AcceptDiscovered(LanguageInfo info)
        {
            if (info == null || string.IsNullOrWhiteSpace(info.FilePath)) return;
            App.SeenLanguageFiles[info.FilePath] = SignatureOf(info.FilePath);
            App.SaveSettings();
            Scan();
        }

        /// <summary>用户对发现弹窗选「否」：同样标记已询问（持久化），避免每次启动都弹。</summary>
        public static void DismissDiscovered(LanguageInfo info)
        {
            if (info == null || string.IsNullOrWhiteSpace(info.FilePath)) return;
            App.SeenLanguageFiles[info.FilePath] = SignatureOf(info.FilePath);
            App.SaveSettings();
        }

        /// <summary>
        /// 「添加语言」：把用户选择的 .lang 复制到资源目录。不切换语言。
        /// 返回 null 表示成功；返回错误文本表示失败；已存在声明同一语言（Language+Region）的文件且 overwrite=false 时返回 "exists"。
        /// overwrite=true 时不覆盖也不删除正在使用的文件，而是复制成带序号的副本，由用户在「重复文件」里选择生效项。
        /// </summary>
        public static string? AddLanguageFile(string sourcePath, bool overwrite)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath)) return Get("Options.Language.ErrorSourceMissing");
                string dir = ExternalDir;
                if (string.IsNullOrWhiteSpace(dir)) return Get("Options.Language.ErrorNoResourceDir");
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);

                var probe = new Dictionary<string, string>(StringComparer.Ordinal);
                if (!ReadLanguageFile(sourcePath, probe, out var info)) return Get("Options.Language.ErrorUnreadable");

                string key = info.Key;
                string dest = Path.Combine(dir, Path.GetFileName(sourcePath));
                bool sameFile = string.Equals(Path.GetFullPath(dest), Path.GetFullPath(sourcePath), StringComparison.OrdinalIgnoreCase);
                bool conflict = FindConflictFile(key, sourcePath) != null;

                if (!overwrite && (conflict || (!sameFile && File.Exists(dest))))
                    return "exists";

                if (!sameFile)
                {
                    // 3.79.1-Snapshot-3：新文件一律写成不冲突的副本名，绝不覆盖 / 删除正在生效的语言文件。
                    dest = UniqueLanguagePath(dir, Path.GetFileNameWithoutExtension(sourcePath));
                    File.Copy(sourcePath, dest, false);
                }

                FileChoices.Remove(key);
                App.SeenLanguageFiles[dest] = SignatureOf(dest);
                App.SaveSettings();
                Scan();
                return null;
            }
            catch (Exception ex)
            {
                RuntimeLog.Error(ex, "添加语言文件失败");
                return ex.Message;
            }
        }

        /// <summary>在资源目录里生成一个不冲突的语言文件名（name.lang → name (2).lang → …）。</summary>
        private static string UniqueLanguagePath(string dir, string baseName)
        {
            string path = Path.Combine(dir, baseName + ".lang");
            int n = 2;
            while (File.Exists(path))
            {
                path = Path.Combine(dir, baseName + " (" + n + ").lang");
                n++;
            }
            return path;
        }

        // ================================================================
        // 语言文件解析（与 .ini 相同的段/键值格式）
        // ================================================================

        /// <summary>按 .lang（ini 风格）解析语言文件；成功返回 true 并输出元信息。</summary>
        public static bool ReadLanguageFile(string path, Dictionary<string, string> strings, out LanguageInfo info)
        {
            info = new LanguageInfo();
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
                if (new FileInfo(path).Length > 512 * 1024) return false;
                string text = File.ReadAllText(path, new UTF8Encoding(false));
                return ParseLanguageText(text, Path.GetFileNameWithoutExtension(path), strings, out info);
            }
            catch (Exception ex)
            {
                RuntimeLog.Error(ex, $"解析语言文件失败：{path}");
                return false;
            }
        }

        private static bool ParseLanguageText(string text, string fallbackName, Dictionary<string, string> strings, out LanguageInfo info)
        {
            info = new LanguageInfo();
            string section = "";
            bool hasStrings = false;
            int lineNo = 0;

            foreach (var rawLine in text.Split('\n'))
            {
                lineNo++;
                string line = rawLine.TrimEnd('\r').Trim();
                if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#')) continue;

                if (line.StartsWith('[') && line.EndsWith(']'))
                {
                    section = line.Substring(1, line.Length - 2).Trim();
                    if (string.Equals(section, "Strings", StringComparison.OrdinalIgnoreCase)) hasStrings = true;
                    continue;
                }

                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line.Substring(0, eq).Trim();
                string value = line.Substring(eq + 1).Trim();
                value = Unescape(value);
                if (key.Length == 0) continue;

                if (string.Equals(section, "Language", StringComparison.OrdinalIgnoreCase))
                {
                    switch (key.ToLowerInvariant())
                    {
                        case "language": info.Name = value; break;
                        case "name": info.Name = value; break;
                        case "nativename": info.Name = value; break;
                        case "region": info.Region = value; break;
                        case "author": info.Author = value; break;
                        case "version": info.Version = value; break;
                        case "direction": info.Direction = value; break;
                    }
                }
                else if (string.Equals(section, "Strings", StringComparison.OrdinalIgnoreCase))
                {
                    strings[key] = value;
                }
            }

            if (string.IsNullOrWhiteSpace(info.Name)) info.Name = fallbackName;
            return hasStrings;
        }

        private static string Unescape(string value)
        {
            // 语言文件里的图标统一写成 {icon:E711} 或 {E711}，解析时直接换成字符；
            // 不再支持 \uXXXX（旧写法已全部迁移，避免两套语法并存）。
            if (value.IndexOf('{') >= 0) value = ResolveIconRefs(value);
            if (value.IndexOf('\\') < 0) return value;
            var sb = new StringBuilder(value.Length);
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c == '\\' && i + 1 < value.Length)
                {
                    char n = value[i + 1];
                    switch (n)
                    {
                        case 'n': sb.Append('\n'); i++; continue;
                        case 't': sb.Append('\t'); i++; continue;
                        case '\\': sb.Append('\\'); i++; continue;
                    }
                }
                sb.Append(c);
            }
            return sb.ToString();
        }

        /// <summary>语言文件中的图标引用：{icon:E711} 或 {E711}（4~6 位十六进制且含字母）。</summary>
        private static readonly System.Text.RegularExpressions.Regex IconRefPattern =
            new System.Text.RegularExpressions.Regex(@"\{(?:icon:)?([0-9A-Fa-f]{4,6})\}",
                System.Text.RegularExpressions.RegexOptions.Compiled);

        private static string ResolveIconRefs(string value)
        {
            if (value.IndexOf('{') < 0) return value;
            return IconRefPattern.Replace(value, match =>
            {
                string raw = match.Value;
                string hex = match.Groups[1].Value;
                bool explicitIcon = raw.StartsWith("{icon:", StringComparison.OrdinalIgnoreCase);
                // 不带 icon: 前缀时只认带字母的十六进制，避免把 {2026} 之类的数字当成图标
                if (!explicitIcon && hex.All(char.IsDigit)) return raw;
                if (int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int codePoint))
                    return ((char)codePoint).ToString();
                return raw;
            });
        }

        private static string SignatureOf(string path)
        {
            try
            {
                var fi = new FileInfo(path);
                // 用逗号分隔，避免与 settings.ini 里「路径|签名」的竖线冲突
                return fi.LastWriteTimeUtc.Ticks + "," + fi.Length;
            }
            catch { return ""; }
        }

        /// <summary>内置语言文件缺失（开发环境 / 用户删了 Resource 目录）时，从程序集嵌入资源兜底。</summary>
        private static bool ReadEmbeddedLanguage(string fileName, Dictionary<string, string> strings, out LanguageInfo info)
        {
            info = new LanguageInfo();
            try
            {
                var asm = Assembly.GetExecutingAssembly();
                string suffix = ".Resource." + fileName + ".lang";
                string? name = asm.GetManifestResourceNames()
                    .FirstOrDefault(n => n.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
                if (string.IsNullOrEmpty(name)) return false;
                using var stream = asm.GetManifestResourceStream(name);
                if (stream == null) return false;
                using var reader = new StreamReader(stream, Encoding.UTF8);
                return ParseLanguageText(reader.ReadToEnd(), fileName, strings, out info);
            }
            catch { return false; }
        }

        private static bool LoadInto(LanguageInfo info, Dictionary<string, string> dict)
        {
            try
            {
                if (info.IsEmbedded)
                    return ReadEmbeddedLanguage(string.IsNullOrWhiteSpace(info.EmbeddedPathName) ? "zh-CN" : info.EmbeddedPathName, dict, out _);
                if (!string.IsNullOrWhiteSpace(info.FilePath))
                    return ReadLanguageFile(info.FilePath, dict, out _);
            }
            catch (Exception ex) { RuntimeLog.Error(ex, "加载语言文件失败"); }
            return false;
        }
    }
}