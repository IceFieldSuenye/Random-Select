using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace RandomDrawer
{
    /// <summary>背景音乐播放模式。</summary>
    public enum MusicPlayMode
    {
        /// <summary>单曲循环：当前曲目重复播放。</summary>
        SingleLoop = 0,

        /// <summary>列表循环：按资源目录内的顺序逐首播放，末尾回到第一首。</summary>
        ListLoop = 1,

        /// <summary>随机播放：每首播完后随机选一首（尽量与当前不同）。</summary>
        Shuffle = 2
    }

    /// <summary>
    /// 背景音乐资源库（3.82.0-Snapshot-9）。
    /// <para>
    /// 负责：扫描资源目录内的音频、读取音频文件的内嵌标题、三种播放模式的下一首计算、
    /// 把外部音频导入资源目录。播放本身仍由 <c>MainWindow</c> 的 MediaPlayer 负责。
    /// </para>
    /// </summary>
    public static class MusicLibrary
    {
        /// <summary>受支持的音频扩展名（与旧版「导入音乐」保持一致）。</summary>
        public static readonly string[] AudioExtensions =
        {
            ".mp3", ".wav", ".wma", ".m4a", ".flac", ".aac", ".ogg"
        };

        private static readonly HashSet<string> AudioExtensionSet =
            new HashSet<string>(AudioExtensions, StringComparer.OrdinalIgnoreCase);

        /// <summary>是否受支持的音频文件（只看扩展名）。</summary>
        public static bool IsAudioFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            string ext = Path.GetExtension(path);
            return !string.IsNullOrEmpty(ext) && AudioExtensionSet.Contains(ext);
        }

        /// <summary>是否已指定且存在资源目录。未指定时不能打开播放列表 / 更换音乐。</summary>
        public static bool HasResourcesDir()
        {
            string dir = (App.ResourcesDir ?? "").Trim();
            if (dir.Length == 0) return false;
            try { return Directory.Exists(dir); }
            catch { return false; }
        }

        /// <summary>资源目录内的全部音频，返回相对资源目录的路径（升序、去重）。</summary>
        public static List<string> Enumerate(string resourcesDir)
        {
            var result = new List<string>();
            string root = (resourcesDir ?? "").Trim();
            if (root.Length == 0) return result;
            try
            {
                if (!Directory.Exists(root)) return result;
                foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                {
                    if (!IsAudioFile(file)) continue;
                    string rel;
                    try { rel = Path.GetRelativePath(root, file); }
                    catch { rel = Path.GetFileName(file); }
                    if (!string.IsNullOrWhiteSpace(rel)) result.Add(rel);
                }
            }
            catch (Exception ex)
            {
                RuntimeLog.Warn("扫描资源目录音频失败：" + ex.Message);
                return result;
            }

            return result
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>把配置里的曲目路径（相对 / 绝对）还原成完整路径；空值返回空串。</summary>
        public static string GetFullPath(string resourcesDir, string track)
        {
            string value = (track ?? "").Trim();
            if (value.Length == 0) return "";
            try
            {
                if (Path.IsPathRooted(value)) return Path.GetFullPath(value);
                string root = (resourcesDir ?? "").Trim();
                if (root.Length == 0) return value;
                return Path.GetFullPath(Path.Combine(root, value));
            }
            catch { return value; }
        }

        /// <summary>
        /// 界面上显示的曲目名称：优先使用音频文件内嵌标题，没有标题时用文件名（含扩展名）。
        /// 资源目录或文件不可用时退化为配置里的路径文本。
        /// </summary>
        public static string GetDisplayName(string resourcesDir, string track)
        {
            string value = (track ?? "").Trim();
            if (value.Length == 0) return "";

            string full = GetFullPath(resourcesDir, value);
            try
            {
                if (full.Length > 0 && File.Exists(full))
                {
                    string title = ReadEmbeddedTitle(full);
                    if (!string.IsNullOrWhiteSpace(title)) return title;
                    return Path.GetFileName(full);
                }
            }
            catch { }

            try { return Path.GetFileName(value); }
            catch { return value; }
        }

        /// <summary>界面上显示的曲目副标题：相对资源目录的路径（与主标题重复时返回空串）。</summary>
        public static string GetSubtitle(string resourcesDir, string track, string displayName)
        {
            string value = (track ?? "").Trim();
            if (value.Length == 0) return "";
            string title = (displayName ?? "").Trim();
            if (string.Equals(value, title, StringComparison.OrdinalIgnoreCase)) return "";

            string fileName = Path.GetFileName(value);
            if (string.Equals(fileName, title, StringComparison.OrdinalIgnoreCase))
                return Path.GetDirectoryName(value) ?? "";
            return value;
        }

        /// <summary>播放模式与 settings.ini 的对应关系。</summary>
        public static string ModeToValue(MusicPlayMode mode)
        {
            switch (mode)
            {
                case MusicPlayMode.ListLoop: return "list";
                case MusicPlayMode.Shuffle: return "shuffle";
                default: return "single";
            }
        }

        /// <summary>从 settings.ini 的值解析播放模式；无法识别时按单曲循环处理。</summary>
        public static MusicPlayMode ParseMode(string raw)
        {
            string value = (raw ?? "").Trim();
            if (value.Equals("list", StringComparison.OrdinalIgnoreCase)) return MusicPlayMode.ListLoop;
            if (value.Equals("shuffle", StringComparison.OrdinalIgnoreCase)) return MusicPlayMode.Shuffle;
            return MusicPlayMode.SingleLoop;
        }

        /// <summary>
        /// 计算下一首曲目（相对资源目录的路径）。
        /// 单曲循环返回当前曲目；列表为空时返回空串。当前曲目不在列表里时，列表循环与随机播放都从列表第一首开始。
        /// </summary>
        public static string GetNext(string resourcesDir, string currentTrack, MusicPlayMode mode)
        {
            return GetNextPlayable(resourcesDir, currentTrack, mode, null);
        }

        /// <summary>
        /// 3.82.0-Snapshot-12：按播放模式找下一首**可播放**的曲目。
        /// 跳过 <paramref name="skip"/>（本次运行内播放失败 / 文件不存在）中的曲目；
        /// 若没有其他可播放曲目，返回当前曲目（当前仍可播时）或列表中的第一首；全不可播返回空串。
        /// </summary>
        public static string GetNextPlayable(string resourcesDir, string currentTrack, MusicPlayMode mode, ISet<string>? skip)
        {
            List<string> all = Enumerate(resourcesDir);
            if (all.Count == 0) return "";

            string current = (currentTrack ?? "").Trim();
            var usable = new List<string>(all.Count);
            foreach (string track in all)
            {
                if (skip != null && skip.Contains(track)) continue;
                try
                {
                    string full = GetFullPath(resourcesDir, track);
                    if (full.Length == 0 || !File.Exists(full)) continue;
                }
                catch { continue; }
                usable.Add(track);
            }
            if (usable.Count == 0) return "";

            bool IsCurrent(string track) => string.Equals(track, current, StringComparison.OrdinalIgnoreCase);

            switch (mode)
            {
                case MusicPlayMode.ListLoop:
                {
                    int index = -1;
                    for (int i = 0; i < all.Count; i++)
                    {
                        if (IsCurrent(all[i])) { index = i; break; }
                    }
                    for (int step = 1; step <= all.Count; step++)
                    {
                        string candidate = all[((index + step) % all.Count + all.Count) % all.Count];
                        if (usable.Any(x => string.Equals(x, candidate, StringComparison.OrdinalIgnoreCase)))
                            return candidate;
                    }
                    return usable[0];
                }

                case MusicPlayMode.Shuffle:
                {
                    var others = usable.Where(x => !IsCurrent(x)).ToList();
                    if (others.Count == 0) return usable[0];
                    return others[Random.Shared.Next(others.Count)];
                }

                default:
                    return usable.FirstOrDefault(IsCurrent) ?? usable[0];
            }
        }

        /// <summary>
        /// 把音频文件复制到资源目录（已在目录内时直接返回相对路径）。
        /// 重名且内容不同时自动生成「名称 (2).扩展名」，不覆盖已有文件。
        /// 失败时返回 null 并通过 error 输出原因。
        /// </summary>
        public static string? ImportFile(string sourceFile, string resourcesDir, out string error)
        {
            error = "";
            string source = (sourceFile ?? "").Trim();
            string root = (resourcesDir ?? "").Trim();

            if (source.Length == 0 || !File.Exists(source))
            {
                error = LocalizationService.Get("Options.Sound.ImportSourceMissing");
                return null;
            }
            if (!IsAudioFile(source))
            {
                error = LocalizationService.Get("Options.Sound.UnsupportedAudio");
                return null;
            }
            if (root.Length == 0)
            {
                error = LocalizationService.Get("Options.Sound.ImportNoResDir");
                return null;
            }

            try
            {
                Directory.CreateDirectory(root);

                string fullSource = Path.GetFullPath(source);
                string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (fullSource.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                    || fullSource.StartsWith(fullRoot + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    return Path.GetRelativePath(root, fullSource);
                }

                string target = BuildUniqueTarget(root, Path.GetFileName(source));
                File.Copy(fullSource, target, false);
                return Path.GetRelativePath(root, target);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return null;
            }
        }

        private static string BuildUniqueTarget(string root, string fileName)
        {
            string name = Path.GetFileNameWithoutExtension(fileName);
            string ext = Path.GetExtension(fileName);
            string target = Path.Combine(root, fileName);
            int n = 2;
            while (File.Exists(target))
            {
                target = Path.Combine(root, name + " (" + n + ")" + ext);
                n++;
                if (n > 10000) break;
            }
            return target;
        }

        // ================================================================
        // 内嵌标题读取
        // ================================================================

        private sealed class TitleCacheEntry
        {
            public long Ticks;
            public long Length;
            public string Title = "";
        }

        private static readonly Dictionary<string, TitleCacheEntry> TitleCache =
            new Dictionary<string, TitleCacheEntry>(StringComparer.OrdinalIgnoreCase);

        private static readonly object TitleCacheLock = new object();

        /// <summary>读取音频文件的内嵌标题；没有标题或读取失败时返回空串。结果带文件戳缓存。</summary>
        public static string ReadEmbeddedTitle(string fullPath)
        {
            string path = (fullPath ?? "").Trim();
            if (path.Length == 0) return "";
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists || info.Length <= 0) return "";

                lock (TitleCacheLock)
                {
                    if (TitleCache.TryGetValue(path, out var cached)
                        && cached.Ticks == info.LastWriteTimeUtc.Ticks
                        && cached.Length == info.Length)
                    {
                        return cached.Title;
                    }
                }

                string ext = Path.GetExtension(path).ToLowerInvariant();
                string title;
                switch (ext)
                {
                    case ".mp3":
                        title = ReadId3Title(path);
                        break;
                    case ".flac":
                        title = ReadFlacTitle(path);
                        break;
                    case ".m4a":
                    case ".mp4":
                        title = ReadM4aTitle(path);
                        break;
                    case ".aac":
                        // 纯 ADTS 流没有标签；带 ID3v2 头的 AAC 仍可读取
                        title = ReadId3v2Title(path);
                        break;
                    case ".ogg":
                        title = ReadOggTitle(path);
                        break;
                    case ".wma":
                        title = ReadWmaTitle(path);
                        break;
                    case ".wav":
                        title = ReadWavTitle(path);
                        break;
                    default:
                        title = "";
                        break;
                }

                title = CleanTitle(title);
                lock (TitleCacheLock)
                {
                    TitleCache[path] = new TitleCacheEntry
                    {
                        Ticks = info.LastWriteTimeUtc.Ticks,
                        Length = info.Length,
                        Title = title
                    };
                }
                return title;
            }
            catch (Exception ex)
            {
                RuntimeLog.Warn("读取音频标题失败：" + path + "；" + ex.Message);
                return "";
            }
        }

        private static string CleanTitle(string title)
        {
            if (string.IsNullOrEmpty(title)) return "";
            var sb = new StringBuilder(title.Length);
            foreach (char c in title)
            {
                if (c == '\0' || c == '\r' || c == '\n' || c == '\uFEFF') continue;
                if (char.IsControl(c)) continue;
                sb.Append(c);
            }
            string text = sb.ToString().Trim();
            if (text.Length > 200) text = text.Substring(0, 200).Trim();
            return text;
        }

        // ---------------- MP3：ID3v2 / ID3v1 ----------------

        private static string ReadId3Title(string path)
        {
            string title = ReadId3v2Title(path);
            if (!string.IsNullOrWhiteSpace(title)) return title;
            return ReadId3v1Title(path);
        }

        private static string ReadId3v2Title(string path)
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length < 10) return "";

            var header = new byte[10];
            if (!ReadExactly(fs, header, 10)) return "";
            if (header[0] != 'I' || header[1] != 'D' || header[2] != '3') return "";

            int major = header[3];
            if (major < 2 || major > 4) return "";

            int flags = header[5];
            int tagSize = SyncSafeToInt(header, 6);
            if (tagSize <= 0) return "";

            long tagEnd = Math.Min(fs.Length, 10L + tagSize);
            long pos = 10;

            // 扩展头：v2.3 为「4 字节长度 + 扩展头内容」，v2.4 的长度包含自身
            if ((flags & 0x40) != 0 && major >= 3)
            {
                fs.Position = pos;
                var ext = new byte[4];
                if (!ReadExactly(fs, ext, 4)) return "";
                int extSize = major == 4 ? SyncSafeToInt(ext, 0) : BigEndianToInt(ext, 0, 4);
                pos += major == 4 ? Math.Max(4, extSize) : 4 + Math.Max(0, extSize);
            }

            int frameHeaderSize = major == 2 ? 6 : 10;
            while (pos + frameHeaderSize <= tagEnd)
            {
                fs.Position = pos;
                var fh = new byte[frameHeaderSize];
                if (!ReadExactly(fs, fh, frameHeaderSize)) break;

                int idLen = major == 2 ? 3 : 4;
                string frameId = Encoding.ASCII.GetString(fh, 0, idLen);
                if (string.IsNullOrWhiteSpace(frameId.Trim('\0'))) break;
                if (frameId[0] == '\0') break;

                int frameSize;
                if (major == 2)
                    frameSize = (fh[3] << 16) | (fh[4] << 8) | fh[5];
                else if (major == 4)
                    frameSize = SyncSafeToInt(fh, 4);
                else
                    frameSize = BigEndianToInt(fh, 4, 4);

                long dataStart = pos + frameHeaderSize;
                if (frameSize <= 0 || dataStart + frameSize > tagEnd) break;

                string wanted = major == 2 ? "TT2" : "TIT2";
                if (string.Equals(frameId, wanted, StringComparison.Ordinal))
                {
                    int readSize = (int)Math.Min(frameSize, 8192);
                    var data = new byte[readSize];
                    fs.Position = dataStart;
                    if (!ReadExactly(fs, data, readSize)) return "";
                    return DecodeId3Text(data, readSize);
                }

                pos = dataStart + frameSize;
            }

            return "";
        }

        private static string ReadId3v1Title(string path)
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length < 128) return "";
            fs.Position = fs.Length - 128;
            var buffer = new byte[128];
            if (!ReadExactly(fs, buffer, 128)) return "";
            if (buffer[0] != 'T' || buffer[1] != 'A' || buffer[2] != 'G') return "";
            return DecodeLegacyText(buffer, 3, 30);
        }

        private static string DecodeId3Text(byte[] data, int length)
        {
            if (data == null || length <= 1) return "";
            int encoding = data[0];
            int start = 1;
            int count = length - 1;

            Encoding encoder;
            switch (encoding)
            {
                case 0:
                    encoder = Encoding.Latin1;
                    break;
                case 1:
                    encoder = Encoding.Unicode;
                    if (count >= 2 && data[start] == 0xFF && data[start + 1] == 0xFE)
                    {
                        start += 2; count -= 2; encoder = Encoding.Unicode;
                    }
                    else if (count >= 2 && data[start] == 0xFE && data[start + 1] == 0xFF)
                    {
                        start += 2; count -= 2; encoder = Encoding.BigEndianUnicode;
                    }
                    break;
                case 2:
                    encoder = Encoding.BigEndianUnicode;
                    break;
                default:
                    encoder = Encoding.UTF8;
                    break;
            }

            if (count <= 0) return "";
            string text = encoder.GetString(data, start, count);
            return text.Trim('\0', ' ', '\uFEFF');
        }

        private static string DecodeLegacyText(byte[] data, int offset, int count)
        {
            if (data == null || count <= 0 || offset < 0 || offset + count > data.Length) return "";
            string latin = Encoding.Latin1.GetString(data, offset, count).Trim('\0', ' ');
            if (latin.Length == 0) return "";

            // ID3v1 中文多为 GBK；GBK 解码出现替换字符时退回 Latin-1
            try
            {
                string gbk = Encoding.GetEncoding("GBK").GetString(data, offset, count).Trim('\0', ' ');
                if (gbk.Length > 0 && gbk.IndexOf('\uFFFD') < 0) return gbk;
            }
            catch { }

            return latin;
        }

        // ---------------- FLAC：Vorbis comment ----------------

        private static string ReadFlacTitle(string path)
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length < 8) return "";
            var magic = new byte[4];
            if (!ReadExactly(fs, magic, 4)) return "";
            if (magic[0] != 'f' || magic[1] != 'L' || magic[2] != 'a' || magic[3] != 'C') return "";

            while (fs.Position + 4 <= fs.Length)
            {
                var bh = new byte[4];
                if (!ReadExactly(fs, bh, 4)) return "";
                bool last = (bh[0] & 0x80) != 0;
                int type = bh[0] & 0x7F;
                int length = (bh[1] << 16) | (bh[2] << 8) | bh[3];
                if (length < 0) return "";
                if (type == 4)
                {
                    int readSize = (int)Math.Min(length, 4 * 1024 * 1024);
                    var data = new byte[readSize];
                    if (!ReadExactly(fs, data, readSize)) return "";
                    return ParseVorbisComment(data, readSize);
                }
                if (length > 0) fs.Position += length;
                if (last) return "";
            }
            return "";
        }

        private static string ParseVorbisComment(byte[] data, int length)
        {
            int pos = 0;
            if (pos + 4 > length) return "";
            int vendorLength = LittleEndianToInt(data, pos, 4);
            pos += 4;
            if (vendorLength < 0 || pos + vendorLength > length) return "";
            pos += vendorLength;
            if (pos + 4 > length) return "";
            int count = LittleEndianToInt(data, pos, 4);
            pos += 4;
            if (count < 0) return "";

            for (int i = 0; i < count && pos + 4 <= length; i++)
            {
                int entryLength = LittleEndianToInt(data, pos, 4);
                pos += 4;
                if (entryLength < 0 || pos + entryLength > length) break;
                string entry = Encoding.UTF8.GetString(data, pos, entryLength);
                pos += entryLength;
                int eq = entry.IndexOf('=');
                if (eq <= 0) continue;
                string key = entry.Substring(0, eq).Trim();
                if (key.Equals("TITLE", StringComparison.OrdinalIgnoreCase))
                    return entry.Substring(eq + 1).Trim();
            }
            return "";
        }

        // ---------------- M4A / MP4：moov → udta → meta → ilst → ©nam ----------------

        private static string ReadM4aTitle(string path)
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return FindM4aTitle(fs, 0, fs.Length, 0);
        }

        private static string FindM4aTitle(Stream fs, long start, long end, int depth)
        {
            if (depth > 8) return "";
            long pos = start;
            while (pos + 8 <= end)
            {
                fs.Position = pos;
                var h = new byte[8];
                if (!ReadExactly(fs, h, 8)) return "";
                long size = ((long)h[0] << 24) | ((long)h[1] << 16) | ((long)h[2] << 8) | h[3];
                string type = Encoding.Latin1.GetString(h, 4, 4);
                long headerLength = 8;
                if (size == 1)
                {
                    var b = new byte[8];
                    if (!ReadExactly(fs, b, 8)) return "";
                    size = 0;
                    for (int i = 0; i < 8; i++) size = (size << 8) | b[i];
                    headerLength = 16;
                }
                else if (size == 0)
                {
                    size = end - pos;
                }

                if (size < headerLength) return "";
                long dataStart = pos + headerLength;
                long dataEnd = Math.Min(end, pos + size);
                if (dataEnd <= dataStart)
                {
                    pos += size;
                    continue;
                }

                if (type == "\u00A9nam")
                    return ReadM4aDataAtom(fs, dataStart, dataEnd);

                if (type == "moov" || type == "udta" || type == "meta" || type == "ilst" || type == "trak")
                {
                    long childStart = dataStart;
                    if (type == "meta") childStart += 4; // version + flags
                    if (childStart < dataEnd)
                    {
                        string found = FindM4aTitle(fs, childStart, dataEnd, depth + 1);
                        if (!string.IsNullOrWhiteSpace(found)) return found;
                    }
                }

                pos += size;
            }
            return "";
        }

        private static string ReadM4aDataAtom(Stream fs, long start, long end)
        {
            long pos = start;
            while (pos + 8 <= end)
            {
                fs.Position = pos;
                var h = new byte[8];
                if (!ReadExactly(fs, h, 8)) return "";
                long size = ((long)h[0] << 24) | ((long)h[1] << 16) | ((long)h[2] << 8) | h[3];
                string type = Encoding.Latin1.GetString(h, 4, 4);
                if (size < 8) return "";
                long dataStart = pos + 8;
                long dataEnd = Math.Min(end, pos + size);
                if (type == "data" && dataEnd - dataStart > 8)
                {
                    int textLength = (int)(dataEnd - dataStart - 8);
                    var buffer = new byte[textLength];
                    fs.Position = dataStart + 8;
                    if (ReadExactly(fs, buffer, textLength))
                        return Encoding.UTF8.GetString(buffer).Trim('\0', ' ', '\uFEFF');
                }
                pos += size;
            }
            return "";
        }

        // ---------------- OGG：Vorbis / Opus comment ----------------

        private static string ReadOggTitle(string path)
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            int readSize = (int)Math.Min(fs.Length, 1024 * 1024);
            if (readSize <= 0) return "";
            var data = new byte[readSize];
            if (!ReadExactly(fs, data, readSize)) return "";

            byte[] marker = Encoding.ASCII.GetBytes("TITLE=");
            int index = IndexOf(data, marker, requireFieldStart: true);
            if (index < 0) return "";

            int start = index + marker.Length;
            int end = start;
            while (end < data.Length && data[end] != 0 && data[end] != (byte)'\n' && data[end] != (byte)'\r') end++;
            if (end <= start) return "";
            return Encoding.UTF8.GetString(data, start, end - start);
        }

        // ---------------- WMA：ASF 头内的 Content Description ----------------

        private static string ReadWmaTitle(string path)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                int readSize = (int)Math.Min(fs.Length, 1024 * 1024);
                if (readSize <= 0) return "";
                var data = new byte[readSize];
                if (!ReadExactly(fs, data, readSize)) return "";

                // ASF Content Description Object 内标题是 UTF-16LE，位于 0x30 偏移处。
                // 这里只做保守探测：找到「Title」字段长度与内容，避免误读其它二进制数据。
                byte[] guid = Convert.FromHexString("3326B2758E66CF11A6D900AA0062CE6C");
                int index = IndexOf(data, guid);
                if (index < 0) return "";

                // ASF 对象头：GUID(16) + QWORD Size(8) + 5 个 WORD 长度字段（Title/Author/Copyright/Description/Rating）
                int pos = index + guid.Length + 8;
                if (pos + 10 > data.Length) return "";
                int titleLength = BitConverter.ToUInt16(data, pos);
                pos += 10;
                if (titleLength <= 0 || pos + titleLength > data.Length) return "";
                return Encoding.Unicode.GetString(data, pos, titleLength).Trim('\0', ' ');
            }
            catch { return ""; }
        }

        // ---------------- WAV：LIST INFO 的 INAM ----------------

        private static string ReadWavTitle(string path)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                int readSize = (int)Math.Min(fs.Length, 1024 * 1024);
                if (readSize <= 0) return "";
                var data = new byte[readSize];
                if (!ReadExactly(fs, data, readSize)) return "";

                byte[] marker = Encoding.ASCII.GetBytes("INAM");
                int index = IndexOf(data, marker);
                if (index < 0 || index + 8 > data.Length) return "";
                int length = LittleEndianToInt(data, index + 4, 4);
                if (length <= 0 || index + 8 + length > data.Length) return "";
                string latin = Encoding.Latin1.GetString(data, index + 8, length).Trim('\0', ' ');
                try
                {
                    string gbk = Encoding.GetEncoding("GBK").GetString(data, index + 8, length).Trim('\0', ' ');
                    if (gbk.Length > 0 && gbk.IndexOf('\uFFFD') < 0) return gbk;
                }
                catch { }
                return latin;
            }
            catch { return ""; }
        }

        // ---------------- 二进制工具 ----------------

        private static bool ReadExactly(Stream stream, byte[] buffer, int count)
        {
            int offset = 0;
            while (offset < count)
            {
                int read = stream.Read(buffer, offset, count - offset);
                if (read <= 0) return false;
                offset += read;
            }
            return true;
        }

        private static int SyncSafeToInt(byte[] data, int offset)
        {
            if (data == null || offset + 4 > data.Length) return 0;
            return ((data[offset] & 0x7F) << 21)
                 | ((data[offset + 1] & 0x7F) << 14)
                 | ((data[offset + 2] & 0x7F) << 7)
                 | (data[offset + 3] & 0x7F);
        }

        private static int BigEndianToInt(byte[] data, int offset, int count)
        {
            if (data == null || offset < 0 || count <= 0 || offset + count > data.Length) return 0;
            int value = 0;
            for (int i = 0; i < count; i++) value = (value << 8) | data[offset + i];
            return value;
        }

        private static int LittleEndianToInt(byte[] data, int offset, int count)
        {
            if (data == null || offset < 0 || count <= 0 || offset + count > data.Length) return 0;
            int value = 0;
            for (int i = count - 1; i >= 0; i--) value = (value << 8) | data[offset + i];
            return value;
        }

        private static int IndexOf(byte[] data, byte[] pattern, bool requireFieldStart = false)
        {
            if (data == null || pattern == null || pattern.Length == 0 || data.Length < pattern.Length) return -1;
            int limit = data.Length - pattern.Length;
            for (int i = 0; i <= limit; i++)
            {
                if (data[i] != pattern[0]) continue;

                // Vorbis comment 的字段以长度前缀分隔，字段名前面不会是普通 ASCII 字母（排除 SUBTITLE= 之类）
                if (requireFieldStart && i > 0 && IsAsciiLetterOrDigit(data[i - 1])) continue;

                bool match = true;
                for (int j = 1; j < pattern.Length; j++)
                {
                    if (data[i + j] != pattern[j]) { match = false; break; }
                }
                if (match) return i;
            }
            return -1;
        }

        private static bool IsAsciiLetterOrDigit(byte value)
        {
            return (value >= '0' && value <= '9')
                || (value >= 'A' && value <= 'Z')
                || (value >= 'a' && value <= 'z')
                || value == '_';
        }
    }
}
