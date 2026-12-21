using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace RandomDrawer
{
    /// <summary>
    /// 卡池封面的定位与保存。
    ///
    /// 新格式：封面保留用户原来的文件名（如 封面.png / my-cover.mp4），
    ///         在卡池目录下用 cover.txt 记录该文件名。
    /// 旧格式：cover.*（任意扩展名），仍然兼容读取。
    /// </summary>
    public static class PoolCover
    {
        public const string MetaFileName = "cover.txt";

        /// <summary>取得卡池的所有封面候选文件（新格式优先，其次旧格式 cover.*）。</summary>
        public static string[] GetCoverFiles(string poolDir)
        {
            try
            {
                if (string.IsNullOrEmpty(poolDir) || !Directory.Exists(poolDir))
                    return Array.Empty<string>();

                var result = new List<string>();

                // 0) 有批注时优先用合成图显示（原封面文件不动）
                string preview = Path.Combine(poolDir, PreviewFileName);
                if (File.Exists(preview)) result.Add(preview);

                // 1) cover.txt 里记录的文件名（只接受卡池目录内的相对路径）
                string metaCover = GetMetaCoverPath(poolDir);
                if (!string.IsNullOrEmpty(metaCover)
                    && !result.Any(p => string.Equals(p, metaCover, StringComparison.OrdinalIgnoreCase)))
                    result.Add(metaCover);

                // 2) 旧格式 cover.*
                foreach (var file in Directory.GetFiles(poolDir, "cover.*"))
                {
                    // 覆盖层 / 背景标记不是封面
                    string fn = Path.GetFileName(file);
                    if (string.Equals(fn, OverlayFileName, StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.Equals(fn, PreviewFileName, StringComparison.OrdinalIgnoreCase)) continue;
                    // 编辑封面时临时写出的批注层（cover-overlay-<时间>.png）不是封面
                    if (fn.StartsWith("cover-overlay-", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!result.Any(p => string.Equals(p, file, StringComparison.OrdinalIgnoreCase)))
                        result.Add(file);
                }

                return result.ToArray();
            }
            catch { return Array.Empty<string>(); }
        }

        public static string GetCoverPath(string poolDir) => GetCoverFiles(poolDir).FirstOrDefault();

        /// <summary>
        /// 显示用封面候选路径：Format 2 卡池的密文先解密到本机会话缓存；Format 1 或未保护时原样返回。
        /// </summary>
        public static string[] GetCoverFilesForDisplay(string poolDir)
        {
            try
            {
                string[] raw = GetCoverFiles(poolDir);
                if (raw.Length == 0) return Array.Empty<string>();
                var result = new List<string>(raw.Length);
                foreach (string file in raw)
                {
                    string readable = ToReadablePath(poolDir, file);
                    if (!string.IsNullOrEmpty(readable)) result.Add(readable);
                }
                return result.ToArray();
            }
            catch { return Array.Empty<string>(); }
        }

        public static string GetCoverPathForDisplay(string poolDir)
        {
            return GetCoverFilesForDisplay(poolDir).FirstOrDefault() ?? "";
        }

        public static string GetOriginalCoverPathForDisplay(string poolDir)
        {
            return ToReadablePath(poolDir, GetOriginalCoverPath(poolDir));
        }

        public static string GetOverlayPathForDisplay(string poolDir)
        {
            return ToReadablePath(poolDir, GetOverlayPath(poolDir));
        }

        public static string GetCustomThumbPathForDisplay(string poolDir)
        {
            return ToReadablePath(poolDir, GetCustomThumbPath(poolDir));
        }

        public static string GetThumbAutoPathForDisplay(string poolDir)
        {
            return ToReadablePath(poolDir, GetThumbAutoPath(poolDir));
        }

        public static string GetThumbDisplayPathForDisplay(string poolDir)
        {
            switch (GetThumbMode(poolDir))
            {
                case ThumbMode.Custom:
                    return GetCustomThumbPathForDisplay(poolDir);
                case ThumbMode.Cover:
                    return ToReadablePath(poolDir, EnsureAutoThumb(poolDir));
                default:
                    return "";
            }
        }

        private static string ToReadablePath(string poolDir, string rawPath)
        {
            try
            {
                if (string.IsNullOrEmpty(rawPath) || !File.Exists(rawPath)) return "";
                if (!string.IsNullOrEmpty(poolDir)
                    && PoolContentStore.TryGetRelativePathInPool(poolDir, rawPath, out string relative))
                {
                    return PoolContentStore.TryMaterializePoolFile(
                        poolDir, relative, forceProtected: true, out string display, out _)
                        ? display
                        : "";
                }

                return PoolContentStore.TryMaterializePath(rawPath, out string outsideDisplay, out _)
                    ? outsideDisplay
                    : "";
            }
            catch { return ""; }
        }

        private static string GetReadableSourcePath(string poolDir, string sourcePath)
        {
            if (string.IsNullOrEmpty(sourcePath) || !File.Exists(sourcePath)) return "";
            if (!string.IsNullOrEmpty(poolDir)
                && PoolContentStore.TryGetRelativePathInPool(poolDir, sourcePath, out string relative))
            {
                return PoolContentStore.TryMaterializePoolFile(
                    poolDir, relative, forceProtected: true, out string display, out _)
                    ? display
                    : "";
            }
            return PoolContentStore.TryMaterializePath(sourcePath, out string readable, out _)
                ? readable
                : "";
        }

        /// <summary>原始封面文件（不含批注合成图），编辑时用。</summary>
        public static string GetOriginalCoverPath(string poolDir)
        {
            try
            {
                if (string.IsNullOrEmpty(poolDir) || !Directory.Exists(poolDir)) return "";

                string metaCover = GetMetaCoverPath(poolDir);
                if (!string.IsNullOrEmpty(metaCover)) return metaCover;

                foreach (var file in Directory.GetFiles(poolDir, "cover.*"))
                {
                    string fn = Path.GetFileName(file);
                    if (string.Equals(fn, OverlayFileName, StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.Equals(fn, PreviewFileName, StringComparison.OrdinalIgnoreCase)) continue;
                    // 编辑封面时临时写出的批注层（cover-overlay-<时间>.png）不是封面
                    if (fn.StartsWith("cover-overlay-", StringComparison.OrdinalIgnoreCase)) continue;
                    return file;
                }
            }
            catch { }
            return "";
        }

        /// <summary>
        /// cover.txt 引用的封面文件。只解析卡池目录内的相对路径；绝对路径、盘符、
        /// 「..」与备用数据流写法一律拒绝，避免借封面配置读写或删除卡池外文件。
        /// </summary>
        public static string GetMetaCoverPath(string poolDir)
        {
            try
            {
                if (string.IsNullOrEmpty(poolDir) || !Directory.Exists(poolDir)) return "";
                string meta = Path.Combine(poolDir, MetaFileName);
                if (!File.Exists(meta)) return "";
                if (!PoolContentStore.TryReadAllText(meta, out string rawName, out _)) return "";
                string name = rawName.Trim();
                if (string.IsNullOrEmpty(name)) return "";
                if (!TryResolveInsidePool(poolDir, name, out string fullPath)) return "";
                return File.Exists(fullPath) ? fullPath : "";
            }
            catch { return ""; }
        }

        private static bool TryResolveInsidePool(string poolDir, string relativePath, out string fullPath)
        {
            fullPath = "";
            if (string.IsNullOrWhiteSpace(poolDir) || string.IsNullOrWhiteSpace(relativePath)) return false;
            if (relativePath.IndexOf('\0') >= 0 || relativePath.IndexOf(':') >= 0) return false;
            if (Path.IsPathRooted(relativePath)) return false;

            string normalized = relativePath.Replace('\\', '/');
            if (normalized.StartsWith("/", StringComparison.Ordinal)) return false;
            foreach (string seg in normalized.Split('/'))
            {
                if (seg.Length == 0 || seg == "." || seg == "..") return false;
            }

            try
            {
                string root = Path.GetFullPath(poolDir)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string combined = Path.GetFullPath(
                    Path.Combine(root, normalized.Replace('/', Path.DirectorySeparatorChar)));
                if (!combined.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    return false;
                fullPath = combined;
                return true;
            }
            catch { return false; }
        }

        /// <summary>用原封面 + 批注覆盖层重新生成显示用合成图；没有覆盖层时删除合成图。</summary>
        public static void RebuildPreview(string poolDir)
        {
            try
            {
                string cover = GetOriginalCoverPathForDisplay(poolDir);
                string preview = Path.Combine(poolDir, PreviewFileName);
                string overlay = GetOverlayPathForDisplay(poolDir);

                if (string.IsNullOrEmpty(cover) || string.IsNullOrEmpty(overlay))
                {
                    if (File.Exists(preview)) File.Delete(preview);
                    return;
                }

                var merged = LoadCompositeFrom(cover, overlay);
                if (merged == null)
                {
                    // 视频等无法合成为静态图的封面：清掉旧合成图，避免页面显示过期画面
                    try { if (File.Exists(preview)) File.Delete(preview); } catch { }
                    return;
                }

                SavePng(merged, preview, poolDir);
            }
            catch { }
        }

        private static System.Windows.Media.Imaging.BitmapSource LoadCompositeFrom(string cover, string overlay)
        {
            try
            {
                System.Windows.Media.Imaging.BitmapImage Load(string file)
                {
                    var bmp = new System.Windows.Media.Imaging.BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                    bmp.UriSource = new Uri(file, UriKind.Absolute);
                    bmp.EndInit();
                    bmp.Freeze();
                    return bmp;
                }

                var a = Load(cover);
                var b = Load(overlay);
                int w = a.PixelWidth, h = a.PixelHeight;

                var visual = new System.Windows.Media.DrawingVisual();
                using (var dc = visual.RenderOpen())
                {
                    dc.DrawImage(a, new System.Windows.Rect(0, 0, w, h));
                    dc.DrawImage(b, new System.Windows.Rect(0, 0, w, h));
                }

                var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, 96, 96,
                    System.Windows.Media.PixelFormats.Pbgra32);
                rtb.Render(visual);
                rtb.Freeze();
                return rtb;
            }
            catch { return null; }
        }


        public static bool HasCover(string poolDir) => GetCoverFiles(poolDir).Length > 0;

        /// <summary>
        /// 把 sourcePath 设为卡池封面：保留原文件名复制进卡池目录，并写入 cover.txt。
        /// 旧的封面文件（含旧格式 cover.*）会被删除。
        /// </summary>
        public static bool SaveCover(string poolDir, string sourcePath)
        {
            if (string.IsNullOrEmpty(poolDir) || string.IsNullOrEmpty(sourcePath)) return false;
            if (!File.Exists(sourcePath)) return false;

            try
            {
                Directory.CreateDirectory(poolDir);

                string readableSource = GetReadableSourcePath(poolDir, sourcePath);
                if (string.IsNullOrEmpty(readableSource)) return false;

                string name = Path.GetFileName(readableSource);
                if (string.IsNullOrWhiteSpace(name)) return false;
                string dest = Path.Combine(poolDir, name);

                if (!PoolContentStore.TryWriteProtectedPoolFileFromSource(
                    poolDir, name, readableSource, out _))
                    return false;

                // 新封面写入成功后再删除旧封面，避免写失败时反而丢失原封面。
                foreach (var old in GetCoverFiles(poolDir))
                {
                    if (string.Equals(old, dest, StringComparison.OrdinalIgnoreCase)) continue;
                    try { File.Delete(old); } catch { }
                }

                // 3.77.0-snapshot-13：File.Copy 会沿用源文件的修改时间，导致缩略图缓存误判「没变」，
                // 这里显式刷新时间戳，保证 EnsureAutoThumb 能感知到封面被换过。
                try { File.SetLastWriteTimeUtc(dest, DateTime.UtcNow); } catch { }

                if (!PoolContentStore.TryWriteAllText(
                    Path.Combine(poolDir, MetaFileName), name, out _))
                    return false;
                return true;
            }
            catch { return false; }
        }

        /// <summary>
        /// 读取「封面原图 + 批注覆盖层」合成后的位图（用于列表 / 预览显示）。
        /// 没有覆盖层时直接返回封面本身。
        /// </summary>
        public static System.Windows.Media.Imaging.BitmapSource LoadComposite(string poolDir, int decodeWidth = 0)
        {
            try
            {
                string cover = GetCoverPathForDisplay(poolDir);
                if (string.IsNullOrEmpty(cover) || !File.Exists(cover)) return null;

                string overlay = GetOverlayPathForDisplay(poolDir);

                System.Windows.Media.Imaging.BitmapImage Load(string file)
                {
                    var bmp = new System.Windows.Media.Imaging.BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                    if (decodeWidth > 0) bmp.DecodePixelWidth = decodeWidth;
                    bmp.UriSource = new Uri(file, UriKind.Absolute);
                    bmp.EndInit();
                    bmp.Freeze();
                    return bmp;
                }

                var baseBmp = Load(cover);
                if (string.IsNullOrEmpty(overlay)) return baseBmp;

                var overlayBmp = Load(overlay);

                int w = baseBmp.PixelWidth, h = baseBmp.PixelHeight;
                var visual = new System.Windows.Media.DrawingVisual();
                using (var dc = visual.RenderOpen())
                {
                    dc.DrawImage(baseBmp, new System.Windows.Rect(0, 0, w, h));
                    dc.DrawImage(overlayBmp, new System.Windows.Rect(0, 0, w, h));
                }

                var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, 96, 96,
                    System.Windows.Media.PixelFormats.Pbgra32);
                rtb.Render(visual);
                rtb.Freeze();
                return rtb;
            }
            catch { return null; }
        }
        /// <summary>批注覆盖层（透明 PNG，叠在封面原图上显示）。</summary>
        public const string OverlayFileName = "cover_overlay.png";

        /// <summary>「模糊并应用到主界面背景」标记文件。</summary>
        public const string BlurBackgroundFileName = "cover_bg_blur.txt";

        /// <summary>显示用合成图（原封面 + 批注），原封面文件本身不修改。</summary>
        public const string PreviewFileName = "cover_preview.png";

        public static string GetOverlayPath(string poolDir)
        {
            try
            {
                if (string.IsNullOrEmpty(poolDir) || !Directory.Exists(poolDir)) return "";
                string path = Path.Combine(poolDir, OverlayFileName);
                return File.Exists(path) ? path : "";
            }
            catch { return ""; }
        }

        public static bool HasOverlay(string poolDir) => !string.IsNullOrEmpty(GetOverlayPath(poolDir));

        /// <summary>把编辑好的透明 PNG 存成该卡池的覆盖层。</summary>
        public static bool SaveOverlay(string poolDir, string pngPath)
        {
            try
            {
                if (string.IsNullOrEmpty(poolDir)) return false;

                string dest = Path.Combine(poolDir, OverlayFileName);
                if (string.IsNullOrEmpty(pngPath) || !File.Exists(pngPath))
                {
                    if (File.Exists(dest)) File.Delete(dest);
                    CleanupTempOverlays();
                    return true;   // 没有批注 = 清掉旧覆盖层
                }

                string readableSource = GetReadableSourcePath(poolDir, pngPath);
                if (string.IsNullOrEmpty(readableSource)) return false;

                Directory.CreateDirectory(poolDir);
                if (!PoolContentStore.TryWriteProtectedPoolFileFromSource(
                    poolDir, OverlayFileName, readableSource, out _))
                    return false;
                try { File.SetLastWriteTimeUtc(dest, DateTime.UtcNow); } catch { }
                RebuildPreview(poolDir);
                CleanupTempOverlays();
                return true;
            }
            catch { return false; }
        }

        /// <summary>
        /// 3.75：封面编辑时生成的临时批注层（cover-overlay-*.png）在保存后就没用了，
        /// 每次保存封面顺手清掉，避免 %APPDATA%\Random Select\cover-edits 越积越多。
        /// 只清理这两个临时目录里以 cover-overlay- 开头的 PNG；卡池目录里的正式文件不碰。
        /// 返回实际删掉的文件数（给「清理缓存」显示用）。
        /// </summary>
        public static int CleanupTempOverlays()
        {
            int removed = 0;
            var dirs = new List<string>();
            try { dirs.Add(Path.Combine(App.AppDataDir, "cover-edits")); } catch { }
            try { dirs.Add(Path.Combine(Path.GetTempPath(), "RadomSelectCover")); } catch { }

            foreach (string dir in dirs)
            {
                try
                {
                    if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;
                    foreach (string file in Directory.EnumerateFiles(dir, "cover-overlay-*.png"))
                    {
                        try { File.Delete(file); removed++; } catch { }
                    }
                }
                catch { }
            }
            return removed;
        }

        /// <summary>「圆角封面」标记文件。</summary>
        public const string RoundCoverFileName = "cover_round.txt";

        public static bool IsRoundCover(string poolDir) => GetCoverRadius(poolDir) > 0.5;

        /// <summary>3.77.0-snapshot-6：封面圆角半径（0 = 方角）。旧文件里是 "1"/"true"，按 9 处理。</summary>
        public static double GetCoverRadius(string poolDir)
        {
            try
            {
                if (string.IsNullOrEmpty(poolDir)) return 0;
                string path = Path.Combine(poolDir, RoundCoverFileName);
                if (!File.Exists(path)) return 0;
                if (!PoolContentStore.TryReadAllText(path, out string rawText, out _)) return 0;
                string text = rawText.Trim();
                if (text == "1" || text.Equals("true", StringComparison.OrdinalIgnoreCase)) return 9;
                if (text == "0" || text.Equals("false", StringComparison.OrdinalIgnoreCase) || text.Length == 0) return 0;
                if (double.TryParse(text, System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out double v))
                    return Math.Max(0, Math.Min(64, v));
                return 0;
            }
            catch { return 0; }
        }

        public static void SetCoverRadius(string poolDir, double radius)
        {
            try
            {
                if (string.IsNullOrEmpty(poolDir) || !Directory.Exists(poolDir)) return;
                string path = Path.Combine(poolDir, RoundCoverFileName);
                if (radius > 0.5)
                    PoolContentStore.TryWriteAllText(path,
                        radius.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture), out _);
                else if (File.Exists(path)) File.Delete(path);
            }
            catch { }
        }

        public static void SetRoundCover(string poolDir, bool on) => SetCoverRadius(poolDir, on ? 12 : 0);

        /// <summary>
        /// 3.38：「编辑默认封面」标记 —— 用户点过之后，这个卡池再次打开封面编辑页
        /// 直接进入正常编辑模式（以内置默认封面为底图），不再显示「未添加封面」的空状态。
        /// </summary>
        public const string DefaultCoverEditFileName = "cover_default_edit.txt";

        public static bool HasDefaultCoverEdit(string poolDir)
        {
            try
            {
                if (string.IsNullOrEmpty(poolDir)) return false;
                string path = Path.Combine(poolDir, DefaultCoverEditFileName);
                return File.Exists(path)
                    && PoolContentStore.TryReadAllText(path, out string text, out _)
                    && text.Trim() == "1";
            }
            catch { return false; }
        }

        public static void SetDefaultCoverEdit(string poolDir, bool on)
        {
            try
            {
                if (string.IsNullOrEmpty(poolDir) || !Directory.Exists(poolDir)) return;
                string path = Path.Combine(poolDir, DefaultCoverEditFileName);
                if (on) PoolContentStore.TryWriteAllText(path, "1", out _);
                else if (File.Exists(path)) File.Delete(path);
            }
            catch { }
        }
        public static bool IsBlurBackground(string poolDir)
        {
            try
            {
                if (string.IsNullOrEmpty(poolDir)) return false;
                string path = Path.Combine(poolDir, BlurBackgroundFileName);
                return File.Exists(path) && File.ReadAllText(path, Encoding.UTF8).Trim() == "1";
            }
            catch { return false; }
        }

        public static void SetBlurBackground(string poolDir, bool on)
        {
            try
            {
                if (string.IsNullOrEmpty(poolDir) || !Directory.Exists(poolDir)) return;
                string path = Path.Combine(poolDir, BlurBackgroundFileName);
                if (on) File.WriteAllText(path, "1", new UTF8Encoding(false));
                else if (File.Exists(path)) File.Delete(path);
            }
            catch { }
        }
        // ================================================================
        // 3.77：卡池卡片缩略图
        //
        // 缩略图有三种来源：
        //   Default —— 不使用缩略图，主界面卡片保持原来的「纯文字」样式；
        //   Cover   —— 使用封面（图片 / GIF 第一帧 / 视频首帧，含批注）自动生成缩略图，
        //              缓存成 cover_thumb_auto.png，封面变化后按修改时间自动重建；
        //   Custom  —— 用户导入的图片，保存为 cover_thumb.png。
        //
        // 另外用 cover_thumb.txt 记录：模式、是否显示卡池名、卡池名文字颜色。
        // 缩略图一律不裁剪，只按最长边等比缩小。
        // ================================================================

        public const string ThumbMetaFileName = "cover_thumb.txt";
        public const string ThumbFileName = "cover_thumb.png";
        public const string ThumbAutoFileName = "cover_thumb_auto.png";

        /// <summary>缩略图的最长边上限（自定义导入）。</summary>
        private const int CustomThumbMaxSide = 1280;

        /// <summary>自动缩略图的最长边上限（主页卡片背景够用即可）。</summary>
        private const int AutoThumbMaxSide = 640;

        public enum ThumbMode
        {
            Default = 0,
            Cover = 1,
            Custom = 2
        }

        /// <summary>3.81：缩略图元数据的一次读盘结果（模式 / 圆角 / 是否显示文字 / 文字色 + 文件戳）。</summary>
        public sealed class ThumbMetaInfo
        {
            public ThumbMode Mode = ThumbMode.Default;
            public double Radius;
            public bool ShowText = true;
            public System.Windows.Media.Color? TextColor;
            public long Stamp;
        }

        // 3.81：卡池卡片装配一次要问 4~7 次缩略图属性，以前每次都重新读 cover_thumb.txt；
        // 这里按「目录 + 文件戳」缓存，文件没变就不重复读盘（后台扫描与 UI 线程共用）。
        private static readonly object _thumbMetaLock = new object();
        private static readonly Dictionary<string, (long Stamp, ThumbMetaInfo Info)> _thumbMetaCache =
            new Dictionary<string, (long, ThumbMetaInfo)>(StringComparer.OrdinalIgnoreCase);

        /// <summary>cover_thumb.txt 的文件戳（不存在时为 0）。</summary>
        private static long ThumbMetaStamp(string poolDir)
        {
            try
            {
                if (string.IsNullOrEmpty(poolDir)) return 0;
                var fi = new FileInfo(Path.Combine(poolDir, ThumbMetaFileName));
                if (!fi.Exists) return 0;
                return fi.LastWriteTimeUtc.Ticks ^ fi.Length;
            }
            catch { return 0; }
        }

        /// <summary>一次读盘拿到全部缩略图字段；同一文件戳下直接命中缓存。</summary>
        public static ThumbMetaInfo ReadThumbMetaOnce(string poolDir)
        {
            long stamp = ThumbMetaStamp(poolDir);

            lock (_thumbMetaLock)
            {
                if (!string.IsNullOrEmpty(poolDir)
                    && _thumbMetaCache.TryGetValue(poolDir, out var hit)
                    && hit.Stamp == stamp
                    && hit.Info != null)
                    return hit.Info;
            }

            var dict = ReadThumbMeta(poolDir);
            var info = new ThumbMetaInfo { Stamp = stamp };

            if (dict.TryGetValue("mode", out string? modeRaw))
            {
                if (string.Equals(modeRaw, "cover", StringComparison.OrdinalIgnoreCase)) info.Mode = ThumbMode.Cover;
                else if (string.Equals(modeRaw, "custom", StringComparison.OrdinalIgnoreCase)) info.Mode = ThumbMode.Custom;
            }

            if (dict.TryGetValue("radius", out string? radiusRaw)
                && double.TryParse(radiusRaw, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double radius))
                info.Radius = Math.Max(0, Math.Min(64, radius));
            else if (dict.TryGetValue("round", out string? roundRaw)
                && (string.Equals(roundRaw, "true", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(roundRaw, "1", StringComparison.OrdinalIgnoreCase)))
                info.Radius = 9;

            if (dict.TryGetValue("showText", out string? showRaw))
                info.ShowText = !string.Equals(showRaw, "false", StringComparison.OrdinalIgnoreCase)
                                && !string.Equals(showRaw, "0", StringComparison.OrdinalIgnoreCase);

            if (dict.TryGetValue("textColor", out string? colorRaw) && !string.IsNullOrWhiteSpace(colorRaw))
                info.TextColor = ParseColor(colorRaw);

            if (!string.IsNullOrEmpty(poolDir))
            {
                lock (_thumbMetaLock) { _thumbMetaCache[poolDir] = (stamp, info); }
            }

            return info;
        }

        /// <summary>缩略图元数据被改写后调用，下一次读取重新读盘。</summary>
        public static void InvalidateThumbMeta(string poolDir)
        {
            if (string.IsNullOrEmpty(poolDir)) return;
            lock (_thumbMetaLock) { _thumbMetaCache.Remove(poolDir); }
        }

        private static Dictionary<string, string> ReadThumbMeta(string poolDir)
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (string.IsNullOrEmpty(poolDir) || !Directory.Exists(poolDir)) return dict;
                string path = Path.Combine(poolDir, ThumbMetaFileName);
                if (!File.Exists(path)) return dict;
                if (!PoolContentStore.TryReadAllText(path, out string rawText, out _)) return dict;

                foreach (string line in rawText.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None))
                {
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq).Trim();
                    string value = line.Substring(eq + 1).Trim();
                    if (key.Length > 0) dict[key] = value;
                }
            }
            catch { }
            return dict;
        }

        private static void WriteThumbMeta(string poolDir, Dictionary<string, string> dict)
        {
            try
            {
                if (string.IsNullOrEmpty(poolDir) || !Directory.Exists(poolDir)) return;
                var sb = new StringBuilder();
                foreach (var kv in dict)
                    sb.Append(kv.Key).Append('=').Append(kv.Value).Append('\n');
                PoolContentStore.TryWriteAllText(
                    Path.Combine(poolDir, ThumbMetaFileName), sb.ToString(), out _);
                // 3.81：写完后让一次读盘缓存失效，避免界面继续用旧属性
                InvalidateThumbMeta(poolDir);
            }
            catch { }
        }

        public static ThumbMode GetThumbMode(string poolDir) => ReadThumbMetaOnce(poolDir).Mode;

        public static void SetThumbMode(string poolDir, ThumbMode mode)
        {
            var meta = ReadThumbMeta(poolDir);
            meta["mode"] = mode == ThumbMode.Cover ? "cover" : mode == ThumbMode.Custom ? "custom" : "default";
            WriteThumbMeta(poolDir, meta);
        }

        /// <summary>卡片缩略图是否圆角（整个卡片：边框与图片一起）。默认方角，与旧版列表一致。</summary>
        public static bool GetThumbRound(string poolDir)
        {
            var meta = ReadThumbMeta(poolDir);
            if (meta.TryGetValue("round", out string? raw))
                return string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase)
                       || string.Equals(raw, "1", StringComparison.OrdinalIgnoreCase);
            return false;
        }

        public static void SetThumbRound(string poolDir, bool round)
        {
            var meta = ReadThumbMeta(poolDir);
            meta["round"] = round ? "true" : "false";
            // 3.77.0-snapshot-6：半径与「是否圆角」保持一致，避免两处口径打架
            meta["radius"] = round ? "9" : "0";
            WriteThumbMeta(poolDir, meta);
        }

        /// <summary>3.77.0-snapshot-6：主页卡片的圆角半径（0 = 方角，默认 9）。</summary>
        public static double GetThumbRadius(string poolDir) => ReadThumbMetaOnce(poolDir).Radius;

        public static void SetThumbRadius(string poolDir, double radius)
        {
            var meta = ReadThumbMeta(poolDir);
            meta["radius"] = Math.Max(0, Math.Min(64, radius))
                .ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
            meta["round"] = radius > 0.5 ? "true" : "false";
            WriteThumbMeta(poolDir, meta);
        }

        /// <summary>卡片上是否叠上卡池名（默认显示；「默认」样式不受这个开关影响）。</summary>
        public static bool GetThumbShowText(string poolDir) => ReadThumbMetaOnce(poolDir).ShowText;

        public static void SetThumbShowText(string poolDir, bool show)
        {
            var meta = ReadThumbMeta(poolDir);
            meta["showText"] = show ? "true" : "false";
            WriteThumbMeta(poolDir, meta);
        }

        /// <summary>卡池名文字颜色；null 表示跟随主题（默认文字颜色）。</summary>
        public static System.Windows.Media.Color? GetThumbTextColor(string poolDir) => ReadThumbMetaOnce(poolDir).TextColor;

        public static void SetThumbTextColor(string poolDir, System.Windows.Media.Color? color)
        {
            var meta = ReadThumbMeta(poolDir);
            if (color.HasValue) meta["textColor"] = ToColorString(color.Value);
            else meta.Remove("textColor");
            WriteThumbMeta(poolDir, meta);
        }

        private static System.Windows.Media.Color? ParseColor(string raw)
        {
            try
            {
                string s = raw.Trim().TrimStart('#');
                if (s.Length == 6) s = "FF" + s;
                if (s.Length != 8) return null;
                uint v = Convert.ToUInt32(s, 16);
                return System.Windows.Media.Color.FromArgb(
                    (byte)((v >> 24) & 0xFF),
                    (byte)((v >> 16) & 0xFF),
                    (byte)((v >> 8) & 0xFF),
                    (byte)(v & 0xFF));
            }
            catch { return null; }
        }

        private static string ToColorString(System.Windows.Media.Color c) =>
            $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";

        /// <summary>用户导入的自定义缩略图路径（不存在返回空）。</summary>
        public static string GetCustomThumbPath(string poolDir)
        {
            try
            {
                if (string.IsNullOrEmpty(poolDir)) return "";
                string path = Path.Combine(poolDir, ThumbFileName);
                return File.Exists(path) ? path : "";
            }
            catch { return ""; }
        }

        /// <summary>把用户选的图片存成自定义缩略图（不裁剪，只按最长边等比缩小）。</summary>
        public static bool SaveCustomThumb(string poolDir, string sourcePath)
        {
            try
            {
                if (string.IsNullOrEmpty(poolDir) || string.IsNullOrEmpty(sourcePath)) return false;
                if (!File.Exists(sourcePath)) return false;

                var bmp = LoadBitmapForThumb(sourcePath);
                if (bmp == null) return false;

                Directory.CreateDirectory(poolDir);
                SavePng(ScaleToMaxSide(bmp, CustomThumbMaxSide), Path.Combine(poolDir, ThumbFileName), poolDir);
                return true;
            }
            catch { return false; }
        }

        public static void RemoveCustomThumb(string poolDir)
        {
            try
            {
                string path = Path.Combine(poolDir, ThumbFileName);
                if (File.Exists(path)) File.Delete(path);
            }
            catch { }
        }

        public static string GetThumbAutoPath(string poolDir)
        {
            try
            {
                if (string.IsNullOrEmpty(poolDir)) return "";
                string path = Path.Combine(poolDir, ThumbAutoFileName);
                return File.Exists(path) ? path : "";
            }
            catch { return ""; }
        }

        /// <summary>
        /// 保证「使用原封面缩略图」的缓存存在且与新封面一致。
        /// 返回缓存路径；没有封面 / 无法取帧时返回空串。
        ///
        /// 新版受保护卡池在普通浏览中不得写入受保护文件：默认只返回已签名清单中的缓存；
        /// 只有持有写权限并准备重新签名的流程才传 allowProtectedWrite = true 重建缓存。
        /// </summary>
        public static string EnsureAutoThumb(string poolDir, bool allowProtectedWrite = false)
        {
            try
            {
                if (string.IsNullOrEmpty(poolDir) || !Directory.Exists(poolDir)) return "";

                if (!allowProtectedWrite && PoolProtection.HasNewFormatContainer(poolDir))
                {
                    string protectedAuto = Path.Combine(poolDir, ThumbAutoFileName);
                    return File.Exists(protectedAuto) ? protectedAuto : "";
                }

                string coverRaw = GetOriginalCoverPath(poolDir);
                if (string.IsNullOrEmpty(coverRaw) || !File.Exists(coverRaw)) coverRaw = GetCoverPath(poolDir);
                if (string.IsNullOrEmpty(coverRaw) || !File.Exists(coverRaw)) return "";

                string previewRaw = Path.Combine(poolDir, PreviewFileName);
                string overlayRaw = GetOverlayPath(poolDir);
                string autoRaw = Path.Combine(poolDir, ThumbAutoFileName);

                if (File.Exists(autoRaw))
                {
                    DateTime autoTime = File.GetLastWriteTimeUtc(autoRaw);
                    DateTime latest = File.GetLastWriteTimeUtc(coverRaw);
                    if (File.Exists(previewRaw)) latest = Max(latest, File.GetLastWriteTimeUtc(previewRaw));
                    if (!string.IsNullOrEmpty(overlayRaw) && File.Exists(overlayRaw))
                        latest = Max(latest, File.GetLastWriteTimeUtc(overlayRaw));
                    // 3.77.0-snapshot-13：缩略图设置（模式 / 圆角 / 文字颜色）变了也要重建，
                    // 否则「切成使用原封面缩略图」后主页可能一直显示上一次的结果。
                    string metaRaw = Path.Combine(poolDir, ThumbMetaFileName);
                    if (File.Exists(metaRaw)) latest = Max(latest, File.GetLastWriteTimeUtc(metaRaw));
                    if (autoTime >= latest) return autoRaw;
                }

                string coverDisplay = ToReadablePath(poolDir, coverRaw);
                if (string.IsNullOrEmpty(coverDisplay)) return "";
                string previewDisplay = File.Exists(previewRaw) ? ToReadablePath(poolDir, previewRaw) : "";
                string overlayDisplay = !string.IsNullOrEmpty(overlayRaw) && File.Exists(overlayRaw)
                    ? ToReadablePath(poolDir, overlayRaw)
                    : "";

                System.Windows.Media.Imaging.BitmapSource? baseBmp;
                if (!string.IsNullOrEmpty(previewDisplay))
                {
                    baseBmp = LoadBitmapForThumb(previewDisplay);
                }
                else
                {
                    baseBmp = LoadBitmapForThumb(coverDisplay);
                    if (baseBmp != null && !string.IsNullOrEmpty(overlayDisplay))
                    {
                        var ov = LoadBitmapForThumb(overlayDisplay);
                        if (ov != null) baseBmp = Compose(baseBmp, ov);
                    }
                }

                if (baseBmp == null) return "";

                SavePng(ScaleToMaxSide(baseBmp, AutoThumbMaxSide), autoRaw, poolDir);
                return File.Exists(autoRaw) ? autoRaw : "";
            }
            catch { return ""; }
        }

        /// <summary>
        /// 持有写权限重签前调用：从受保护的权威封面重建显示缓存，
        /// 让由封面派生的列表缩略图与合成图也进入新的受保护清单。
        /// </summary>
        public static void PrepareProtectedCaches(string poolDir)
        {
            try { RebuildPreview(poolDir); } catch { }
            try
            {
                if (GetThumbMode(poolDir) == ThumbMode.Cover)
                    EnsureAutoThumb(poolDir, allowProtectedWrite: true);
            }
            catch { }
        }

        /// <summary>删掉自动缩略图缓存（封面改动后调用，下次按需重建）。</summary>
        public static void InvalidateAutoThumb(string poolDir)
        {
            try
            {
                if (string.IsNullOrEmpty(poolDir)) return;
                string auto = Path.Combine(poolDir, ThumbAutoFileName);
                if (File.Exists(auto)) File.Delete(auto);
            }
            catch { }
        }

        /// <summary>主界面卡片该用哪张图：Default 返回空；其余返回可用的图片路径。</summary>
        public static string GetThumbDisplayPath(string poolDir)
        {
            switch (GetThumbMode(poolDir))
            {
                case ThumbMode.Custom:
                    {
                        string custom = GetCustomThumbPath(poolDir);
                        return custom;
                    }
                case ThumbMode.Cover:
                    return EnsureAutoThumb(poolDir);
                default:
                    return "";
            }
        }

        private static DateTime Max(DateTime a, DateTime b) => a >= b ? a : b;

        /// <summary>3.77.0-snapshot-10：取封面「第一帧」原图（不含批注层）。
        /// 视频取第 1 帧、GIF 取第 1 帧、图片直接读原图 —— 编辑页拼缩略图用。</summary>
        public static System.Windows.Media.Imaging.BitmapSource? LoadCoverFirstFrame(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
                return LoadBitmapForThumb(path);
            }
            catch { return null; }
        }

        private static System.Windows.Media.Imaging.BitmapSource? LoadBitmapForThumb(string path)
        {
            try
            {
                if (!PoolContentStore.TryMaterializePath(path, out string readablePath, out _))
                    return null;
                path = readablePath;
                string ext = Path.GetExtension(path).ToLowerInvariant();
                if (ext == ".gif")
                {
                    var decoder = System.Windows.Media.Imaging.BitmapDecoder.Create(
                        new Uri(path, UriKind.Absolute),
                        System.Windows.Media.Imaging.BitmapCreateOptions.None,
                        System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
                    var frame = decoder.Frames.Count > 0 ? decoder.Frames[0] : null;
                    if (frame != null) frame.Freeze();
                    return frame;
                }

                if (IsVideoExtension(ext)) return GrabVideoFrame(path);

                var bmp = new System.Windows.Media.Imaging.BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(path, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch { return null; }
        }

        private static bool IsVideoExtension(string ext)
        {
            switch (ext)
            {
                case ".mp4":
                case ".avi":
                case ".mkv":
                case ".mov":
                case ".wmv":
                case ".m4v":
                case ".webm":
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>用 MediaPlayer 抓视频的第一帧（在 UI 线程调用；超时返回 null）。</summary>
        private static System.Windows.Media.Imaging.BitmapSource? GrabVideoFrame(string path)
        {
            System.Windows.Media.MediaPlayer? player = null;
            try
            {
                player = new System.Windows.Media.MediaPlayer
                {
                    ScrubbingEnabled = true,
                    Volume = 0,
                    IsMuted = true
                };

                bool opened = false, failed = false;
                player.MediaOpened += (_, __) => { try { opened = true; } catch { } };
                player.MediaFailed += (_, __) => { try { failed = true; } catch { } };
                player.Open(new Uri(path, UriKind.Absolute));

                // 3.77.0-snapshot-7：MediaOpened/MediaFailed 由 WPF 媒体管线在 UI 线程上抛出，
                // 这里如果直接 Thread.Sleep / 事件等待会阻塞 UI 线程，事件永远投递不到 → 必然超时。
                // 所以用 DispatcherFrame 一边泵消息一边等，事件才能到达。
                if (!PumpUntil(() => opened || failed, 4000))
                {
                    RuntimeLog.Info("封面缩略图：视频打开超时 " + Path.GetFileName(path));
                    return null;
                }
                if (failed || player.NaturalVideoWidth <= 0 || player.NaturalVideoHeight <= 0)
                {
                    RuntimeLog.Info("封面缩略图：视频无法解码 " + Path.GetFileName(path));
                    return null;
                }

                // 3.77.0-snapshot-7：明确取「第一帧」——
                // 先把播放位置归零，再短暂播放让解码器真正解出第 0 帧（只 Pause 在还没开始播时拿到的是空帧），
                // 之后再回到 0 并暂停，最后截图。
                try { player.Position = TimeSpan.Zero; } catch { }
                player.Play();
                PumpFor(260);
                player.Pause();
                try { player.Position = TimeSpan.Zero; } catch { }
                PumpFor(200);

                int w = player.NaturalVideoWidth;
                int h = player.NaturalVideoHeight;

                var visual = new System.Windows.Media.DrawingVisual();
                using (var dc = visual.RenderOpen())
                {
                    dc.DrawRectangle(System.Windows.Media.Brushes.Black, null, new System.Windows.Rect(0, 0, w, h));
                    dc.DrawVideo(player, new System.Windows.Rect(0, 0, w, h));
                }

                var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, 96, 96,
                    System.Windows.Media.PixelFormats.Pbgra32);
                rtb.Render(visual);
                rtb.Freeze();
                return rtb;
            }
            catch { return null; }
            finally
            {
                try { player?.Close(); } catch { }
            }
        }

        /// <summary>边泵 UI 消息边等待条件成立（不能直接阻塞 UI 线程，否则媒体事件收不到）。</summary>
        private static bool PumpUntil(Func<bool> condition, int timeoutMs)
        {
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (!condition() && sw.ElapsedMilliseconds < timeoutMs)
                    PumpFor(20);
                return condition();
            }
            catch { return false; }
        }

        /// <summary>泵 UI 消息指定时长。</summary>
        private static void PumpFor(int milliseconds)
        {
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < milliseconds)
                {
                    var frame = new System.Windows.Threading.DispatcherFrame();
                    System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                        System.Windows.Threading.DispatcherPriority.Background,
                        new Action(() => { try { frame.Continue = false; } catch { } }));
                    System.Windows.Threading.Dispatcher.PushFrame(frame);
                    System.Threading.Thread.Sleep(5);
                }
            }
            catch { }
        }

        private static System.Windows.Media.Imaging.BitmapSource ScaleToMaxSide(
            System.Windows.Media.Imaging.BitmapSource src, int maxSide)
        {
            try
            {
                int w = src.PixelWidth, h = src.PixelHeight;
                if (w <= 0 || h <= 0) return src;
                double scale = Math.Min(1.0, (double)maxSide / Math.Max(w, h));
                if (scale >= 0.999) return src;
                var tb = new System.Windows.Media.Imaging.TransformedBitmap(
                    src, new System.Windows.Media.ScaleTransform(scale, scale));
                tb.Freeze();
                return tb;
            }
            catch { return src; }
        }

        private static System.Windows.Media.Imaging.BitmapSource Compose(
            System.Windows.Media.Imaging.BitmapSource baseBmp,
            System.Windows.Media.Imaging.BitmapSource overlay)
        {
            int w = baseBmp.PixelWidth, h = baseBmp.PixelHeight;
            var visual = new System.Windows.Media.DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawImage(baseBmp, new System.Windows.Rect(0, 0, w, h));
                dc.DrawImage(overlay, new System.Windows.Rect(0, 0, w, h));
            }
            var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, 96, 96,
                System.Windows.Media.PixelFormats.Pbgra32);
            rtb.Render(visual);
            rtb.Freeze();
            return rtb;
        }

        private static void SavePng(
            System.Windows.Media.Imaging.BitmapSource bmp, string path, string poolDir)
        {
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
            using var ms = new MemoryStream();
            encoder.Save(ms);
            if (!PoolContentStore.TryGetRelativePathInPool(poolDir, path, out string relative))
                throw new IOException("缩略图路径不在卡池目录内");
            if (!PoolContentStore.TryWriteProtectedPoolBytes(poolDir, relative, ms.ToArray(), out string detail))
                throw new IOException(detail);
        }

        /// <summary>删除卡池封面（封面文件与 cover.txt）。</summary>
        public static void RemoveCover(string poolDir)
        {
            foreach (var file in GetCoverFiles(poolDir))
            {
                try { File.Delete(file); } catch { }
            }

            try
            {
                foreach (var extra in new[] { OverlayFileName, PreviewFileName, BlurBackgroundFileName, RoundCoverFileName, DefaultCoverEditFileName, ThumbFileName, ThumbAutoFileName, ThumbMetaFileName })
                {
                    string path = Path.Combine(poolDir, extra);
                    if (File.Exists(path)) File.Delete(path);
                }
                string meta = Path.Combine(poolDir, MetaFileName);
                if (File.Exists(meta)) File.Delete(meta);
            }
            catch { }
        }
    }
}
