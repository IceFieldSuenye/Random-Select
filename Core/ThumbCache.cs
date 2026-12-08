using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Media.Imaging;

namespace RandomDrawer
{
    /// <summary>
    /// 卡池缩略图位图缓存（LRU）：列表重建、搜索过滤、切页返回都会反复要同一张缩略图，
    /// 每次重新解码既慢又占内存，这里按「路径 + 解码宽度 + 文件戳」缓存解码结果。
    /// 只存 Freeze() 过的 BitmapSource（可以跨线程共享，也不会被改成 WriteableBitmap 踩冻结坑）。
    /// </summary>
    public static class ThumbCache
    {
        private sealed class Entry
        {
            public string Path = "";
            public string Key = "";
            public BitmapSource? Image;
        }

        private const int DefaultMaxEntries = 200;

        private static readonly object _sync = new object();
        private static readonly Dictionary<string, LinkedListNode<Entry>> _map =
            new Dictionary<string, LinkedListNode<Entry>>(StringComparer.OrdinalIgnoreCase);
        private static readonly LinkedList<Entry> _lru = new LinkedList<Entry>();

        /// <summary>按 (路径, 解码宽度, 文件戳) 取缩略图；命中返回冻结位图，未命中解码后入缓存。</summary>
        public static BitmapSource? Get(string path, int decodeWidth)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;

                string stamp = FileStamp(path);
                string key = path.ToLowerInvariant() + "|" + decodeWidth + "|" + stamp;

                lock (_sync)
                {
                    if (_map.TryGetValue(key, out var node))
                    {
                        if (node.Value.Image != null)
                        {
                            _lru.Remove(node);
                            _lru.AddFirst(node);
                            return node.Value.Image;
                        }
                        _map.Remove(key);
                        _lru.Remove(node);
                    }
                }

                BitmapSource? image = ImageHelper.LoadBitmapSized(path, decodeWidth);
                if (image == null) return null;

                if (image.CanFreeze && !image.IsFrozen) image.Freeze();

                var entry = new Entry { Path = path, Key = key, Image = image };
                lock (_sync)
                {
                    if (_map.TryGetValue(key, out var existing))
                    {
                        _lru.Remove(existing);
                        _map.Remove(key);
                    }

                    var node = _lru.AddFirst(entry);
                    _map[key] = node;
                    TrimCore(DefaultMaxEntries);
                }

                return image;
            }
            catch { return null; }
        }

        /// <summary>封面 / 缩略图改动后调用：丢掉这个路径的所有缓存项。</summary>
        public static void Invalidate(string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path)) return;
                string prefix = path.ToLowerInvariant() + "|";

                lock (_sync)
                {
                    var dead = new List<string>();
                    foreach (var kv in _map)
                    {
                        if (kv.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) dead.Add(kv.Key);
                    }

                    foreach (string key in dead)
                    {
                        if (_map.TryGetValue(key, out var node))
                        {
                            _lru.Remove(node);
                            _map.Remove(key);
                        }
                    }
                }
            }
            catch { }
        }

        /// <summary>超过上限按 LRU 丢弃。</summary>
        public static void Trim(int maxEntries)
        {
            lock (_sync) { TrimCore(maxEntries); }
        }

        private static void TrimCore(int maxEntries)
        {
            if (maxEntries < 8) maxEntries = 8;
            while (_lru.Count > maxEntries)
            {
                var last = _lru.Last;
                if (last == null) break;
                _lru.RemoveLast();
                if (!string.IsNullOrEmpty(last.Value.Key)) _map.Remove(last.Value.Key);
            }
        }

        private static string FileStamp(string path)
        {
            try
            {
                var fi = new FileInfo(path);
                return fi.Exists ? fi.LastWriteTimeUtc.Ticks + ":" + fi.Length : "0";
            }
            catch { return "0"; }
        }
    }
}
