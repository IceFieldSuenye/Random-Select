using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RandomDrawer
{
    /// <summary>
    /// 受保护内容的访问层：本机内容密钥、密文文件读取与临时解密缓存。
    ///
    /// 约束：
    ///   · 本机 DPAPI 只保留内容密钥，不保存签名私钥；
    ///   · 卡池目录中的受保护文件保持原相对路径，内容为密文；
    ///   · 图片 / 视频 / 音效等需要文件路径的读取方只取得本机会话缓存中的解密副本；
    ///   · 加密内容缺失当前用户密钥时返回失败，不静默按明文处理。
    /// </summary>
    public static class PoolContentStore
    {
        private const string LocalKeyDirectoryEnv = "RS_POOL_KEY_DIR";
        private const string CacheDirectoryEnv = "RS_POOL_CACHE_DIR";
        private const string FallbackCacheDirectoryEnv = "RS_CACHE_DIR";
        private const string CacheFolderName = "pool-content";
        private const string LocalKeyFolderName = "Random Select\\PoolKeys";
        private const int LocalKeyRecordVersion = 1;
        private const int ContentKeySize = 32;

        private static readonly object ContainerLock = new object();
        private static readonly object TextLock = new object();
        private static readonly object SessionKeyLock = new object();
        private static readonly object MaterializeDictionaryLock = new object();

        private static readonly Dictionary<string, CachedContainer> ContainerCache =
            new Dictionary<string, CachedContainer>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, CachedText> TextCache =
            new Dictionary<string, CachedText>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, byte[]> SessionKeys =
            new Dictionary<string, byte[]>(StringComparer.Ordinal);
        private static readonly Dictionary<string, object> MaterializeLocks =
            new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

        private static readonly string SessionId = Guid.NewGuid().ToString("N");
        private static readonly string SessionCacheDirectory = ResolveSessionCacheDirectory();

        private sealed class CachedContainer
        {
            public string Stamp = "";
            public PoolProtectionPayload? Payload;
            public PoolProtectionError Error;
            public string Detail = "";
        }

        private sealed class CachedText
        {
            public string Stamp = "";
            public string KeyWrapId = "";
            public string Text = "";
        }

        private sealed class LocalKeyRecord
        {
            public int Version { get; set; }
            public string PoolId { get; set; } = "";
            public string PublicKeySha256 { get; set; } = "";
            public string ContentWrapId { get; set; } = "";
            public string Dpapi { get; set; } = "";
        }

        public sealed class FileContext
        {
            public string FullPath { get; set; } = "";
            public string PoolDir { get; set; } = "";
            public PoolProtectionPayload? Payload { get; set; }
            public string RelativePath { get; set; } = "";
            public bool Protected { get; set; }
            public PoolProtectionError Error { get; set; }
            public string Detail { get; set; } = "";
        }

        public static string SessionCachePath => SessionCacheDirectory;
        public static string CacheBasePath
        {
            get
            {
                try
                {
                    string baseDir = ResolveCacheBaseDirectory();
                    return baseDir;
                }
                catch { return SessionCacheDirectory; }
            }
        }

        // ================================================================
        // 会话缓存维护
        // ================================================================

        /// <summary>启动时清理上次会话遗留的明文解密缓存；当前会话目录不动。</summary>
        public static void CleanupStaleSessionCaches()
        {
            try
            {
                string baseDir = ResolveCacheBaseDirectory();
                if (!Directory.Exists(baseDir)) return;
                foreach (string dir in Directory.GetDirectories(baseDir))
                {
                    if (string.Equals(Path.GetFullPath(dir), Path.GetFullPath(SessionCacheDirectory),
                            StringComparison.OrdinalIgnoreCase))
                        continue;
                    try { Directory.Delete(dir, true); } catch { }
                }
            }
            catch { }
        }

        /// <summary>进程退出时清理本次会话缓存；文件被占用时留待下次启动清理。</summary>
        public static void CleanupCurrentSessionCache()
        {
            try
            {
                if (Directory.Exists(SessionCacheDirectory))
                    Directory.Delete(SessionCacheDirectory, true);
            }
            catch { }
        }

        /// <summary>测试或恢复流程使用：清空进程内已解锁的内容密钥，不删除本机密钥文件。</summary>
        public static void ClearSessionContentKeys()
        {
            lock (SessionKeyLock)
            {
                foreach (byte[] key in SessionKeys.Values)
                {
                    try { CryptographicOperations.ZeroMemory(key); } catch { }
                }
                SessionKeys.Clear();
            }
        }

        // ================================================================
        // 容器载荷与本机内容密钥
        // ================================================================

        /// <summary>读取并缓存 data.lock 载荷；签名校验结果按文件戳缓存。</summary>
        public static PoolProtectionError TryGetPoolPayload(
            string poolDir, out PoolProtectionPayload? payload, out string detail)
        {
            payload = null;
            detail = "";
            try
            {
                if (string.IsNullOrWhiteSpace(poolDir))
                {
                    detail = "卡池目录为空";
                    return PoolProtectionError.NotFound;
                }

                string root = NormalizeDir(poolDir);
                string lockFile = Path.Combine(root, PoolProtection.ContainerFileName);
                if (!File.Exists(lockFile))
                {
                    detail = "没有受保护容器";
                    return PoolProtectionError.NotFound;
                }

                string stamp = GetFileStamp(lockFile);
                lock (ContainerLock)
                {
                    if (ContainerCache.TryGetValue(root, out CachedContainer? cached)
                        && cached.Stamp == stamp)
                    {
                        payload = cached.Payload;
                        detail = cached.Detail;
                        return cached.Error;
                    }
                }

                string first = "";
                try
                {
                    using (StreamReader reader = new StreamReader(
                        lockFile, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
                    {
                        int c;
                        while ((c = reader.Read()) >= 0)
                        {
                            if (char.IsWhiteSpace((char)c)) continue;
                            first = c == '{' ? "{" : "x";
                            break;
                        }
                    }
                }
                catch (Exception ex)
                {
                    detail = ex.Message;
                    return PoolProtectionError.IoError;
                }

                if (first != "{")
                {
                    var legacy = new CachedContainer
                    {
                        Stamp = stamp,
                        Payload = null,
                        Error = PoolProtectionError.LegacyFormat,
                        Detail = "旧格式保护容器"
                    };
                    lock (ContainerLock) { ContainerCache[root] = legacy; }
                    detail = legacy.Detail;
                    return legacy.Error;
                }

                PoolProtectionError error = PoolProtection.TryReadProtected(root, out PoolProtectionPayload? parsed, out string readDetail);
                var entry = new CachedContainer
                {
                    Stamp = stamp,
                    Payload = error == PoolProtectionError.None ? parsed : null,
                    Error = error,
                    Detail = readDetail
                };
                lock (ContainerLock) { ContainerCache[root] = entry; }
                payload = entry.Payload;
                detail = entry.Detail;
                return entry.Error;
            }
            catch (Exception ex)
            {
                detail = ex.Message;
                return PoolProtectionError.IoError;
            }
        }

        /// <summary>从本进程会话缓存或当前 Windows 用户的 DPAPI 侧车取得内容密钥（副本）。</summary>
        public static bool TryOpenLocalContentKey(
            PoolProtectionPayload? payload, out byte[] contentKey, out string detail)
        {
            contentKey = Array.Empty<byte>();
            detail = "";
            if (payload == null || payload.Format != PoolProtection.FormatVersion || payload.Content == null)
            {
                detail = "该卡池没有加密内容";
                return false;
            }

            string wrapId = GetContentWrapId(payload);
            if (string.IsNullOrEmpty(wrapId))
            {
                detail = "内容密钥包装无效";
                return false;
            }

            string sessionKey = GetSessionKeyId(payload, wrapId);
            lock (SessionKeyLock)
            {
                if (SessionKeys.TryGetValue(sessionKey, out byte[]? cached) && cached != null && cached.Length == ContentKeySize)
                {
                    contentKey = (byte[])cached.Clone();
                    return true;
                }
            }

            try
            {
                string keyFile = GetLocalKeyFilePath(payload);
                if (!File.Exists(keyFile))
                {
                    detail = "当前 Windows 用户尚未保存该卡池的本机内容密钥";
                    return false;
                }

                LocalKeyRecord? record = JsonSerializer.Deserialize<LocalKeyRecord>(
                    File.ReadAllText(keyFile, Encoding.UTF8));
                string pubHash = GetPublicKeyHash(payload.PublicKey);
                if (record == null
                    || record.Version != LocalKeyRecordVersion
                    || !string.Equals(record.PoolId, payload.PoolId, StringComparison.Ordinal)
                    || !string.Equals(record.PublicKeySha256, pubHash, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(record.ContentWrapId, wrapId, StringComparison.Ordinal))
                {
                    detail = "本机内容密钥与当前卡池不匹配";
                    return false;
                }

                byte[] protectedBlob;
                try { protectedBlob = Convert.FromBase64String(record.Dpapi); }
                catch { detail = "本机内容密钥文件无效"; return false; }

                byte[] entropy = BuildDpapiEntropy(payload.PoolId, pubHash, wrapId);
                if (!WindowsDpapi.TryUnprotect(protectedBlob, entropy, out byte[] plain, out detail))
                    return false;

                try
                {
                    if (plain.Length != ContentKeySize)
                    {
                        detail = "本机内容密钥长度无效";
                        return false;
                    }

                    byte[] stored = (byte[])plain.Clone();
                    lock (SessionKeyLock) { SessionKeys[sessionKey] = stored; }
                    contentKey = plain;
                    plain = Array.Empty<byte>();
                    return true;
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(plain);
                }
            }
            catch (Exception ex)
            {
                detail = "读取本机内容密钥失败：" + ex.Message;
                return false;
            }
        }

        /// <summary>只在本进程内登记已解锁的内容密钥，不写本机侧车文件。</summary>
        public static bool TryCacheSessionContentKey(
            PoolProtectionPayload? payload, byte[] contentKey, out string detail)
        {
            detail = "";
            if (payload == null || payload.Format != PoolProtection.FormatVersion || payload.Content == null)
            {
                detail = "该卡池没有加密内容";
                return false;
            }
            if (contentKey == null || contentKey.Length != ContentKeySize)
            {
                detail = "内容密钥长度无效";
                return false;
            }
            if (!PoolContentCrypto.TryDecryptData(
                contentKey, payload.PoolId, payload.Content.Data, out _, out detail))
                return false;
            string wrapId = GetContentWrapId(payload);
            if (string.IsNullOrEmpty(wrapId))
            {
                detail = "内容密钥包装无效";
                return false;
            }
            lock (SessionKeyLock)
            {
                SessionKeys[GetSessionKeyId(payload, wrapId)] = (byte[])contentKey.Clone();
            }
            return true;
        }

        /// <summary>保存本机当前 Windows 用户的 DPAPI 内容密钥；写失败时仍保留本会话内存密钥。</summary>
        public static bool TryStoreLocalContentKey(
            PoolProtectionPayload? payload, byte[] contentKey, out string detail)
        {
            detail = "";
            if (payload == null || payload.Format != PoolProtection.FormatVersion || payload.Content == null)
            {
                detail = "该卡池没有可使用本机密钥的加密内容";
                return false;
            }
            if (contentKey == null || contentKey.Length != ContentKeySize)
            {
                detail = "内容密钥长度无效";
                return false;
            }

            if (!PoolContentCrypto.TryDecryptData(
                contentKey, payload.PoolId, payload.Content.Data, out _, out string verifyDetail))
            {
                detail = verifyDetail;
                return false;
            }

            string wrapId = GetContentWrapId(payload);
            if (string.IsNullOrEmpty(wrapId))
            {
                detail = "内容密钥包装无效";
                return false;
            }

            byte[] stored = (byte[])contentKey.Clone();
            lock (SessionKeyLock) { SessionKeys[GetSessionKeyId(payload, wrapId)] = stored; }

            try
            {
                string pubHash = GetPublicKeyHash(payload.PublicKey);
                byte[] entropy = BuildDpapiEntropy(payload.PoolId, pubHash, wrapId);
                if (!WindowsDpapi.TryProtect(contentKey, entropy, out byte[] protectedBlob, out detail))
                    return false;

                string keyDir = GetLocalKeyDirectory();
                Directory.CreateDirectory(keyDir);
                string keyFile = GetLocalKeyFilePath(payload);
                string temp = Path.Combine(
                    keyDir, "." + Path.GetFileName(keyFile) + ".tmp-" + Guid.NewGuid().ToString("N"));

                var record = new LocalKeyRecord
                {
                    Version = LocalKeyRecordVersion,
                    PoolId = payload.PoolId,
                    PublicKeySha256 = pubHash,
                    ContentWrapId = wrapId,
                    Dpapi = Convert.ToBase64String(protectedBlob)
                };
                string json = JsonSerializer.Serialize(record, new JsonSerializerOptions
                {
                    WriteIndented = false
                });

                try
                {
                    File.WriteAllText(temp, json, new UTF8Encoding(false));
                    if (File.Exists(keyFile)) File.Move(temp, keyFile, true);
                    else File.Move(temp, keyFile);
                    return true;
                }
                catch
                {
                    try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                    throw;
                }
            }
            catch (Exception ex)
            {
                detail = "保存本机内容密钥失败：" + ex.Message;
                return false;
            }
        }

        public static void ForgetLocalContentKey(PoolProtectionPayload? payload)
        {
            if (payload == null) return;
            try
            {
                string keyFile = GetLocalKeyFilePath(payload);
                if (File.Exists(keyFile)) File.Delete(keyFile);
            }
            catch { }

            string prefix = payload.PoolId + "|" + GetPublicKeyHash(payload.PublicKey) + "|";
            lock (SessionKeyLock)
            {
                foreach (string key in SessionKeys.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList())
                {
                    try { CryptographicOperations.ZeroMemory(SessionKeys[key]); } catch { }
                    SessionKeys.Remove(key);
                }
            }
        }

        public static bool IsLocalContentAvailable(PoolProtectionPayload? payload)
        {
            if (payload == null) return false;
            string wrapId = GetContentWrapId(payload);
            if (string.IsNullOrEmpty(wrapId)) return false;

            string keyId = GetSessionKeyId(payload, wrapId);
            lock (SessionKeyLock)
            {
                if (SessionKeys.ContainsKey(keyId)) return true;
            }

            try
            {
                string keyFile = GetLocalKeyFilePath(payload);
                if (!File.Exists(keyFile)) return false;
                LocalKeyRecord? record = JsonSerializer.Deserialize<LocalKeyRecord>(
                    File.ReadAllText(keyFile, Encoding.UTF8));
                return record != null
                    && record.Version == LocalKeyRecordVersion
                    && string.Equals(record.PoolId, payload.PoolId, StringComparison.Ordinal)
                    && string.Equals(record.PublicKeySha256, GetPublicKeyHash(payload.PublicKey), StringComparison.OrdinalIgnoreCase)
                    && string.Equals(record.ContentWrapId, wrapId, StringComparison.Ordinal);
            }
            catch { return false; }
        }

        /// <summary>校验并解密签名载荷中的名单。仅使用本机内容密钥，不弹密码框。</summary>
        public static PoolProtectionError TryReadData(
            PoolProtectionPayload? payload, out string data, out string detail)
        {
            data = "";
            detail = "";
            if (payload == null)
            {
                detail = "缺少受保护载荷";
                return PoolProtectionError.InvalidEnvelope;
            }

            if (payload.Format == PoolProtection.LegacyFormatVersion)
            {
                data = payload.Data ?? "";
                return PoolProtectionError.None;
            }

            if (payload.Content == null)
            {
                detail = "缺少受保护内容";
                return PoolProtectionError.InvalidEnvelope;
            }

            if (!TryOpenLocalContentKey(payload, out byte[] key, out detail))
                return PoolProtectionError.ContentLocked;

            try
            {
                if (!PoolContentCrypto.TryDecryptData(key, payload.PoolId, payload.Content.Data, out data, out string decryptDetail))
                {
                    detail = decryptDetail;
                    return PoolProtectionError.ContentDecryptionFailed;
                }
                return PoolProtectionError.None;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(key);
            }
        }

        public static bool TryDecryptDataWithKey(
            PoolProtectionPayload payload, byte[] contentKey, out string data, out string detail)
        {
            data = "";
            detail = "";
            if (payload.Format == PoolProtection.LegacyFormatVersion)
            {
                data = payload.Data ?? "";
                return true;
            }
            if (payload.Content == null)
            {
                detail = "缺少受保护内容";
                return false;
            }
            return PoolContentCrypto.TryDecryptData(contentKey, payload.PoolId, payload.Content.Data, out data, out detail);
        }

        // ================================================================
        // 通用内容文件读写（按路径判断是否属于受保护内容）
        // ================================================================

        public static bool TryReadAllText(string path, out string text, out string detail)
        {
            text = "";
            detail = "";
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                {
                    detail = "文件不存在";
                    return false;
                }

                FileContext context = ResolveFileContext(path, out detail);
                if (context.Error != PoolProtectionError.None)
                    return false;

                if (context.Payload?.Format == PoolProtection.FormatVersion
                    && context.Payload.Content != null
                    && context.Protected)
                {
                    string stamp = GetFileStamp(path);
                    string wrapId = GetContentWrapId(context.Payload);
                    lock (TextLock)
                    {
                        if (TextCache.TryGetValue(context.FullPath, out CachedText? cached)
                            && cached.Stamp == stamp
                            && cached.KeyWrapId == wrapId)
                        {
                            text = cached.Text;
                            return true;
                        }
                    }

                    if (!TryOpenLocalContentKey(context.Payload, out byte[] key, out detail))
                        return false;

                    try
                    {
                        byte[] encrypted = File.ReadAllBytes(path);
                        if (!PoolContentCrypto.TryDecryptBytes(
                            encrypted, key, context.Payload.PoolId, context.RelativePath,
                            out byte[] plain, out detail))
                            return false;

                        try
                        {
                            text = Encoding.UTF8.GetString(plain);
                            lock (TextLock)
                            {
                                TextCache[context.FullPath] = new CachedText
                                {
                                    Stamp = stamp,
                                    KeyWrapId = wrapId,
                                    Text = text
                                };
                            }
                            return true;
                        }
                        finally
                        {
                            CryptographicOperations.ZeroMemory(plain);
                        }
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(key);
                    }
                }

                text = File.ReadAllText(path, Encoding.UTF8);
                return true;
            }
            catch (Exception ex)
            {
                detail = ex.Message;
                return false;
            }
        }

        public static bool TryReadAllBytes(string path, out byte[] bytes, out string detail)
        {
            bytes = Array.Empty<byte>();
            detail = "";
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                {
                    detail = "文件不存在";
                    return false;
                }

                FileContext context = ResolveFileContext(path, out detail);
                if (context.Error != PoolProtectionError.None)
                    return false;

                if (context.Payload?.Format == PoolProtection.FormatVersion
                    && context.Payload.Content != null
                    && context.Protected)
                {
                    if (!TryOpenLocalContentKey(context.Payload, out byte[] key, out detail))
                        return false;
                    try
                    {
                        byte[] encrypted = File.ReadAllBytes(path);
                        if (!PoolContentCrypto.TryDecryptBytes(
                            encrypted, key, context.Payload.PoolId, context.RelativePath,
                            out byte[] plain, out detail))
                            return false;
                        bytes = plain;
                        return true;
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(key);
                    }
                }

                bytes = File.ReadAllBytes(path);
                return true;
            }
            catch (Exception ex)
            {
                detail = ex.Message;
                return false;
            }
        }

        public static bool TryWriteAllText(string path, string text, out string detail)
        {
            detail = "";
            try
            {
                if (string.IsNullOrWhiteSpace(path))
                {
                    detail = "目标路径为空";
                    return false;
                }

                FileContext context = ResolveFileContext(path, out detail);
                if (context.Error != PoolProtectionError.None)
                    return false;

                bool encrypt = context.Payload?.Format == PoolProtection.FormatVersion
                    && context.Payload.Content != null
                    && (context.Protected || PoolContentCrypto.HasFileMagic(path));

                if (encrypt)
                {
                    if (!TryOpenLocalContentKey(context.Payload, out byte[] key, out detail))
                        return false;
                    try
                    {
                        byte[] plain = new UTF8Encoding(false).GetBytes(text ?? "");
                        byte[] cipher = PoolContentCrypto.EncryptBytes(
                            plain, key, context.Payload!.PoolId, context.RelativePath);
                        CryptographicOperations.ZeroMemory(plain);
                        if (!WriteBytesAtomic(path, cipher, out detail)) return false;
                        InvalidateTextCache(path);
                        return true;
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(key);
                    }
                }

                if (!WriteBytesAtomic(path, new UTF8Encoding(false).GetBytes(text ?? ""), out detail))
                    return false;
                InvalidateTextCache(path);
                return true;
            }
            catch (Exception ex)
            {
                detail = ex.Message;
                return false;
            }
        }

        public static bool TryWriteAllBytes(string path, byte[] bytes, out string detail)
        {
            detail = "";
            try
            {
                if (string.IsNullOrWhiteSpace(path))
                {
                    detail = "目标路径为空";
                    return false;
                }

                FileContext context = ResolveFileContext(path, out detail);
                if (context.Error != PoolProtectionError.None)
                    return false;

                bool encrypt = context.Payload?.Format == PoolProtection.FormatVersion
                    && context.Payload.Content != null
                    && (context.Protected || PoolContentCrypto.HasFileMagic(path));

                if (encrypt)
                {
                    if (!TryOpenLocalContentKey(context.Payload, out byte[] key, out detail))
                        return false;
                    try
                    {
                        byte[] cipher = PoolContentCrypto.EncryptBytes(
                            bytes ?? Array.Empty<byte>(), key, context.Payload!.PoolId, context.RelativePath);
                        if (!WriteBytesAtomic(path, cipher, out detail)) return false;
                        InvalidateTextCache(path);
                        return true;
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(key);
                    }
                }

                if (!WriteBytesAtomic(path, bytes ?? Array.Empty<byte>(), out detail)) return false;
                InvalidateTextCache(path);
                return true;
            }
            catch (Exception ex)
            {
                detail = ex.Message;
                return false;
            }
        }

        // ================================================================
        // 明确知道卡池上下文时的受保护文件读写
        // ================================================================

        public static bool TryReadProtectedPoolText(
            string poolDir, string relativePath, out string text, out string detail)
        {
            text = "";
            detail = "";
            if (TryGetPoolPayload(poolDir, out PoolProtectionPayload? payload, out detail)
                != PoolProtectionError.None)
                return false;
            if (payload == null)
            {
                detail = "没有受保护数据";
                return false;
            }
            if (!TryResolveInsidePool(poolDir, relativePath, out string fullPath, out string normalized))
            {
                detail = "受保护文件路径非法";
                return false;
            }
            if (!File.Exists(fullPath))
            {
                detail = "文件不存在";
                return false;
            }

            if (payload.Format != PoolProtection.FormatVersion)
            {
                try { text = File.ReadAllText(fullPath, Encoding.UTF8); return true; }
                catch (Exception ex) { detail = ex.Message; return false; }
            }

            if (!TryOpenLocalContentKey(payload, out byte[] key, out detail))
                return false;
            try
            {
                byte[] encrypted = File.ReadAllBytes(fullPath);
                if (!PoolContentCrypto.TryDecryptBytes(
                    encrypted, key, payload.PoolId, normalized, out byte[] plain, out detail))
                    return false;
                try
                {
                    text = Encoding.UTF8.GetString(plain);
                    CacheDecryptedText(fullPath, payload, normalized, text);
                    return true;
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(plain);
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(key);
            }
        }

        public static bool TryWriteProtectedPoolText(
            string poolDir, string relativePath, string text, out string detail)
        {
            return TryWriteProtectedPoolBytes(poolDir, relativePath,
                new UTF8Encoding(false).GetBytes(text ?? ""), out detail);
        }

        public static bool TryWriteProtectedPoolBytes(
            string poolDir, string relativePath, byte[] plainBytes, out string detail)
        {
            detail = "";
            try
            {
                if (!TryResolveInsidePool(poolDir, relativePath, out string fullPath, out string normalized))
                {
                    detail = "受保护文件路径非法";
                    return false;
                }

                PoolProtectionError err = TryGetPoolPayload(poolDir, out PoolProtectionPayload? payload, out detail);
                if (err != PoolProtectionError.None && err != PoolProtectionError.NotFound &&
                    err != PoolProtectionError.LegacyFormat)
                    return false;

                if (payload != null && payload.Format == PoolProtection.FormatVersion)
                {
                    if (!TryOpenLocalContentKey(payload, out byte[] key, out detail))
                        return false;
                    try
                    {
                        byte[] cipher = PoolContentCrypto.EncryptBytes(
                            plainBytes ?? Array.Empty<byte>(), key, payload.PoolId, normalized);
                        if (!WriteBytesAtomic(fullPath, cipher, out detail)) return false;
                        InvalidateTextCache(fullPath);
                        return true;
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(key);
                    }
                }

                if (!WriteBytesAtomic(fullPath, plainBytes ?? Array.Empty<byte>(), out detail))
                    return false;
                InvalidateTextCache(fullPath);
                return true;
            }
            catch (Exception ex)
            {
                detail = ex.Message;
                return false;
            }
        }

        public static bool TryReadProtectedPoolBytes(
            string poolDir, string relativePath, out byte[] bytes, out string detail)
        {
            bytes = Array.Empty<byte>();
            detail = "";
            if (TryGetPoolPayload(poolDir, out PoolProtectionPayload? payload, out detail)
                != PoolProtectionError.None)
                return false;
            if (payload == null)
            {
                detail = "没有受保护数据";
                return false;
            }
            if (!TryResolveInsidePool(poolDir, relativePath, out string fullPath, out string normalized))
            {
                detail = "受保护文件路径非法";
                return false;
            }
            if (!File.Exists(fullPath))
            {
                detail = "文件不存在";
                return false;
            }
            if (payload.Format != PoolProtection.FormatVersion)
            {
                try { bytes = File.ReadAllBytes(fullPath); return true; }
                catch (Exception ex) { detail = ex.Message; return false; }
            }
            if (!TryOpenLocalContentKey(payload, out byte[] key, out detail))
                return false;
            try
            {
                byte[] encrypted = File.ReadAllBytes(fullPath);
                if (!PoolContentCrypto.TryDecryptBytes(
                    encrypted, key, payload.PoolId, normalized, out byte[] plain, out detail))
                    return false;
                bytes = plain;
                return true;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(key);
            }
        }

        /// <summary>把任意明文源文件写入受保护卡池文件：Format 2 立即加密，Format 1 按原样写入。</summary>
        public static bool TryWriteProtectedPoolFileFromSource(
            string poolDir, string relativePath, string sourcePath, out string detail)
        {
            detail = "";
            try
            {
                if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
                {
                    detail = "源文件不存在";
                    return false;
                }
                if (!TryResolveInsidePool(poolDir, relativePath, out string targetFull, out string normalized))
                {
                    detail = "受保护文件路径非法";
                    return false;
                }

                string readableSource = sourcePath;
                if (!TryMaterializePath(sourcePath, out readableSource, out string sourceDetail))
                {
                    detail = sourceDetail;
                    return false;
                }

                PoolProtectionError err = TryGetPoolPayload(poolDir, out PoolProtectionPayload? payload, out detail);
                if (err != PoolProtectionError.None && err != PoolProtectionError.NotFound &&
                    err != PoolProtectionError.LegacyFormat)
                    return false;

                if (payload != null && payload.Format == PoolProtection.FormatVersion)
                {
                    if (!TryOpenLocalContentKey(payload, out byte[] key, out detail))
                        return false;
                    try
                    {
                        if (!PoolContentCrypto.TryEncryptFile(
                            readableSource, targetFull, key, payload.PoolId, normalized,
                            out _, out detail))
                            return false;
                        InvalidateTextCache(targetFull);
                        return true;
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(key);
                    }
                }

                string? parent = Path.GetDirectoryName(targetFull);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                if (!string.Equals(Path.GetFullPath(readableSource), Path.GetFullPath(targetFull),
                        StringComparison.OrdinalIgnoreCase))
                    File.Copy(readableSource, targetFull, true);
                InvalidateTextCache(targetFull);
                return true;
            }
            catch (Exception ex)
            {
                detail = ex.Message;
                return false;
            }
        }

        // ================================================================
        // 显示用临时明文路径与本机会话缓存映射
        // ================================================================

        /// <summary>
        /// 生成显示用明文路径。Format 2 时把密文解密到本机会话缓存；Format 1 或未保护时返回原路径。
        /// forceProtected = true 用于封面等可能不在清单内的新文件名；只要卡池是 Format 2 就强制解密。
        /// </summary>
        public static bool TryMaterializePoolFile(
            string poolDir, string relativePath, bool forceProtected,
            out string displayPath, out string detail)
        {
            displayPath = "";
            detail = "";
            try
            {
                if (!TryResolveInsidePool(poolDir, relativePath, out string fullPath, out string normalized))
                {
                    detail = "显示文件路径非法";
                    return false;
                }
                if (!File.Exists(fullPath))
                {
                    detail = "文件不存在";
                    return false;
                }

                PoolProtectionError err = TryGetPoolPayload(poolDir, out PoolProtectionPayload? payload, out detail);
                if (err != PoolProtectionError.None && err != PoolProtectionError.NotFound &&
                    err != PoolProtectionError.LegacyFormat)
                    return false;

                if (payload == null || payload.Format != PoolProtection.FormatVersion)
                {
                    displayPath = fullPath;
                    return true;
                }

                bool protectedFile = forceProtected
                    || PoolProtectedFiles.IsProtectedContentPath(normalized, payload);
                if (!protectedFile)
                {
                    displayPath = fullPath;
                    return true;
                }

                if (!TryOpenLocalContentKey(payload, out byte[] key, out detail))
                    return false;
                try
                {
                    return TryMaterializeEncryptedFile(
                        payload, key, fullPath, normalized, out displayPath, out detail);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(key);
                }
            }
            catch (Exception ex)
            {
                detail = ex.Message;
                return false;
            }
        }

        /// <summary>按路径自动判断并生成显示用明文路径；不改变非加密文件。</summary>
        public static bool TryMaterializePath(string path, out string displayPath, out string detail)
        {
            displayPath = path;
            detail = "";
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                {
                    detail = "文件不存在";
                    return false;
                }

                FileContext context = ResolveFileContext(path, out detail);
                if (context.Error != PoolProtectionError.None)
                    return false;

                if (context.Payload?.Format != PoolProtection.FormatVersion || !context.Protected)
                    return true;

                if (!TryOpenLocalContentKey(context.Payload, out byte[] key, out detail))
                    return false;
                try
                {
                    return TryMaterializeEncryptedFile(
                        context.Payload, key, context.FullPath, context.RelativePath,
                        out displayPath, out detail);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(key);
                }
            }
            catch (Exception ex)
            {
                detail = ex.Message;
                return false;
            }
        }

        /// <summary>把本会话缓存里的显示路径映射回卡池相对路径，供个性化设置保存时还原。</summary>
        public static bool TryMapDisplayPathToRelative(
            string poolDir, string displayPath, out string relativePath)
        {
            relativePath = "";
            try
            {
                if (string.IsNullOrWhiteSpace(displayPath)) return false;
                PoolProtectionError err = TryGetPoolPayload(poolDir, out PoolProtectionPayload? payload, out _);
                if (err != PoolProtectionError.None || payload == null || payload.PoolId == "")
                    return false;

                string poolCache = Path.Combine(SessionCacheDirectory, GetCachePoolSegment(payload.PoolId));
                string full = Path.GetFullPath(displayPath);
                if (!full.StartsWith(poolCache + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    return false;

                string rest = Path.GetRelativePath(poolCache, full).Replace('\\', '/');
                string[] parts = rest.Split('/');
                if (parts.Length < 2) return false;

                string rel = string.Join("/", parts.Skip(1));
                if (!IsSafeRelativePath(rel)) return false;
                relativePath = rel;
                return true;
            }
            catch { return false; }
        }

        public static bool TryGetRelativePathInPool(
            string poolDir, string path, out string relativePath)
        {
            relativePath = "";
            try
            {
                if (string.IsNullOrWhiteSpace(poolDir) || string.IsNullOrWhiteSpace(path)) return false;
                string root = NormalizeDir(poolDir);
                string full = Path.GetFullPath(path);
                if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    return false;
                string rel = Path.GetRelativePath(root, full).Replace('\\', '/');
                if (!IsSafeRelativePath(rel)) return false;
                relativePath = rel;
                return true;
            }
            catch { return false; }
        }

        // ================================================================
        // 旧格式备份（.legacy*.bak）加密：它们不进清单，但同样不能以明文留在加密池中
        // ================================================================

        public static PoolProtectionError EncryptLegacyBackupFiles(
            string poolDir, string poolId, byte[] contentKey, out string detail)
        {
            detail = "";
            var encrypted = new List<string>();
            try
            {
                if (string.IsNullOrWhiteSpace(poolDir) || !Directory.Exists(poolDir))
                    return PoolProtectionError.None;
                foreach (string file in EnumerateLegacyBackupFiles(poolDir))
                {
                    if (PoolContentCrypto.HasFileMagic(file)) continue;
                    string name = Path.GetFileName(file);
                    if (!PoolContentCrypto.TryEncryptFile(
                        file, file, contentKey, poolId, name, out _, out detail))
                    {
                        RollbackBackupEncryption(poolDir, poolId, contentKey, encrypted);
                        return PoolProtectionError.IoError;
                    }
                    encrypted.Add(name);
                }
                return PoolProtectionError.None;
            }
            catch (Exception ex)
            {
                RollbackBackupEncryption(poolDir, poolId, contentKey, encrypted);
                detail = ex.Message;
                return PoolProtectionError.IoError;
            }
        }

        public static PoolProtectionError DecryptLegacyBackupFiles(
            string poolDir, string poolId, byte[] contentKey, out string detail)
        {
            detail = "";
            var decrypted = new List<string>();
            try
            {
                if (string.IsNullOrWhiteSpace(poolDir) || !Directory.Exists(poolDir))
                    return PoolProtectionError.None;
                foreach (string file in EnumerateLegacyBackupFiles(poolDir))
                {
                    if (!PoolContentCrypto.HasFileMagic(file)) continue;
                    string name = Path.GetFileName(file);
                    if (!PoolContentCrypto.TryDecryptFile(
                        file, file, contentKey, poolId, name, out _, out detail))
                    {
                        RollbackBackupDecryption(poolDir, poolId, contentKey, decrypted);
                        return PoolProtectionError.IoError;
                    }
                    decrypted.Add(name);
                }
                return PoolProtectionError.None;
            }
            catch (Exception ex)
            {
                RollbackBackupDecryption(poolDir, poolId, contentKey, decrypted);
                detail = ex.Message;
                return PoolProtectionError.IoError;
            }
        }

        private static IEnumerable<string> EnumerateLegacyBackupFiles(string poolDir)
        {
            try
            {
                return Directory.GetFiles(poolDir, "*.legacy*.bak", SearchOption.TopDirectoryOnly);
            }
            catch { return Array.Empty<string>(); }
        }

        private static void RollbackBackupEncryption(
            string poolDir, string poolId, byte[] contentKey, List<string> names)
        {
            for (int i = names.Count - 1; i >= 0; i--)
            {
                try
                {
                    string file = Path.Combine(poolDir, names[i]);
                    if (File.Exists(file))
                        PoolContentCrypto.TryDecryptFile(file, file, contentKey, poolId, names[i], out _, out _);
                }
                catch { }
            }
        }

        private static void RollbackBackupDecryption(
            string poolDir, string poolId, byte[] contentKey, List<string> names)
        {
            for (int i = names.Count - 1; i >= 0; i--)
            {
                try
                {
                    string file = Path.Combine(poolDir, names[i]);
                    if (File.Exists(file))
                        PoolContentCrypto.TryEncryptFile(file, file, contentKey, poolId, names[i], out _, out _);
                }
                catch { }
            }
        }

        // ================================================================
        // 内部实现
        // ================================================================

        private static bool TryMaterializeEncryptedFile(
            PoolProtectionPayload payload, byte[] key, string fullPath, string relativePath,
            out string displayPath, out string detail)
        {
            displayPath = "";
            detail = "";
            try
            {
                if (!PoolContentCrypto.HasFileMagic(fullPath))
                {
                    detail = "受保护文件不是密文：" + relativePath;
                    return false;
                }

                string version = GetCacheVersion(payload, fullPath);
                string poolDirCache = Path.Combine(
                    SessionCacheDirectory, GetCachePoolSegment(payload.PoolId), version);
                string cacheFile = Path.Combine(
                    poolDirCache, relativePath.Replace('/', Path.DirectorySeparatorChar));
                if (!IsUnderDirectory(poolDirCache, cacheFile))
                {
                    detail = "缓存路径非法";
                    return false;
                }

                object gate;
                lock (MaterializeDictionaryLock)
                {
                    if (!MaterializeLocks.TryGetValue(cacheFile, out object? existingGate) || existingGate == null)
                    {
                        gate = new object();
                        MaterializeLocks[cacheFile] = gate;
                    }
                    else
                    {
                        gate = existingGate;
                    }
                }

                lock (gate)
                {
                    if (File.Exists(cacheFile))
                    {
                        displayPath = cacheFile;
                        return true;
                    }

                    if (!PoolContentCrypto.TryDecryptFile(
                        fullPath, cacheFile, key, payload.PoolId, relativePath,
                        out _, out detail))
                        return false;
                }

                displayPath = cacheFile;
                return true;
            }
            catch (Exception ex)
            {
                detail = ex.Message;
                return false;
            }
        }

        private static FileContext ResolveFileContext(string path, out string detail)
        {
            detail = "";
            FileContext context = new FileContext
            {
                FullPath = Path.GetFullPath(path)
            };
            try
            {
                string? dir = Path.GetDirectoryName(context.FullPath);
                while (!string.IsNullOrEmpty(dir))
                {
                    string lockFile = Path.Combine(dir, PoolProtection.ContainerFileName);
                    if (File.Exists(lockFile))
                    {
                        context.PoolDir = dir;
                        if (!FileStartsWithBrace(lockFile))
                        {
                            context.Error = PoolProtectionError.None;
                            return context;
                        }

                        PoolProtectionError err = TryGetPoolPayload(dir, out PoolProtectionPayload? payload, out string payloadDetail);
                        if (err != PoolProtectionError.None)
                        {
                            context.Error = err;
                            context.Detail = payloadDetail;
                            detail = payloadDetail;
                            return context;
                        }

                        context.Payload = payload;
                        string rel = Path.GetRelativePath(dir, context.FullPath).Replace('\\', '/');
                        if (!IsSafeRelativePath(rel))
                        {
                            context.Error = PoolProtectionError.PathNotAllowed;
                            context.Detail = "文件不在卡池目录内";
                            detail = context.Detail;
                            return context;
                        }
                        context.RelativePath = rel;
                        context.Protected = payload != null && payload.Format == PoolProtection.FormatVersion
                            && PoolProtectedFiles.IsProtectedContentPath(rel, payload);
                        return context;
                    }

                    string? parent = Path.GetDirectoryName(dir);
                    if (string.IsNullOrEmpty(parent) || string.Equals(parent, dir, StringComparison.OrdinalIgnoreCase))
                        break;
                    dir = parent;
                }

                return context;
            }
            catch (Exception ex)
            {
                context.Error = PoolProtectionError.IoError;
                context.Detail = ex.Message;
                detail = ex.Message;
                return context;
            }
        }

        private static bool FileStartsWithBrace(string path)
        {
            try
            {
                using StreamReader reader = new StreamReader(path, Encoding.UTF8, true);
                int c;
                while ((c = reader.Read()) >= 0)
                {
                    if (char.IsWhiteSpace((char)c)) continue;
                    return c == '{';
                }
                return false;
            }
            catch { return false; }
        }

        private static bool WriteBytesAtomic(string targetPath, byte[] bytes, out string detail)
        {
            detail = "";
            string? parent = Path.GetDirectoryName(targetPath);
            if (string.IsNullOrEmpty(parent)) parent = ".";
            string temp = Path.Combine(parent, ".rsenc-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                if (!Directory.Exists(parent)) Directory.CreateDirectory(parent);
                try
                {
                    if (File.Exists(targetPath))
                    {
                        FileAttributes attr = File.GetAttributes(targetPath);
                        if ((attr & FileAttributes.ReadOnly) != 0)
                            File.SetAttributes(targetPath, attr & ~FileAttributes.ReadOnly);
                    }
                }
                catch { }

                File.WriteAllBytes(temp, bytes ?? Array.Empty<byte>());
                if (File.Exists(targetPath))
                {
                    try { File.Replace(temp, targetPath, null); }
                    catch { File.Move(temp, targetPath, true); }
                }
                else
                {
                    File.Move(temp, targetPath);
                }
                return true;
            }
            catch (Exception ex)
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                detail = "写入文件失败：" + ex.Message;
                return false;
            }
        }

        private static bool TryResolveInsidePool(
            string poolDir, string relativePath, out string fullPath, out string normalized)
        {
            fullPath = "";
            normalized = "";
            if (string.IsNullOrWhiteSpace(poolDir) || string.IsNullOrWhiteSpace(relativePath))
                return false;
            if (!IsSafeRelativePath(relativePath)) return false;
            try
            {
                string root = NormalizeDir(poolDir);
                normalized = relativePath.Replace('\\', '/');
                fullPath = Path.GetFullPath(
                    Path.Combine(root, normalized.Replace('/', Path.DirectorySeparatorChar)));
                return IsUnderDirectory(root, fullPath);
            }
            catch { return false; }
        }

        private static bool IsSafeRelativePath(string relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath)) return false;
            if (relativePath.IndexOf('\0') >= 0 || relativePath.IndexOf(':') >= 0) return false;
            if (Path.IsPathRooted(relativePath)) return false;
            string normalized = relativePath.Replace('\\', '/');
            if (normalized.StartsWith("/", StringComparison.Ordinal)) return false;
            foreach (string seg in normalized.Split('/'))
            {
                if (seg.Length == 0 || seg == "." || seg == "..") return false;
            }
            return true;
        }

        private static bool IsUnderDirectory(string directory, string path)
        {
            try
            {
                string root = Path.GetFullPath(directory)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string full = Path.GetFullPath(path);
                return full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        private static string NormalizeDir(string dir)
        {
            return Path.GetFullPath(dir)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        private static string GetFileStamp(string path)
        {
            try
            {
                var fi = new FileInfo(path);
                if (!fi.Exists) return "";
                return fi.Length.ToString() + ":" + fi.LastWriteTimeUtc.Ticks.ToString();
            }
            catch { return ""; }
        }

        private static string GetCacheVersion(PoolProtectionPayload payload, string fullPath)
        {
            string stamp = GetFileStamp(fullPath);
            string wrapId = GetContentWrapId(payload);
            string seed = payload.PoolId + "|" + wrapId + "|" + stamp;
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(seed)))
                .Substring(0, 20).ToLowerInvariant();
        }

        private static string GetCachePoolSegment(string poolId)
        {
            string safe = (poolId ?? "").Trim();
            if (safe.Length == 0) safe = "pool";
            foreach (char c in safe)
            {
                if (!(char.IsLetterOrDigit(c) || c == '-' || c == '_'))
                {
                    return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(safe)))
                        .ToLowerInvariant();
                }
            }
            return safe.ToLowerInvariant();
        }

        private static string GetContentWrapId(PoolProtectionPayload payload)
        {
            return PoolContentCrypto.GetKeyWrapId(payload.Content?.KeyWrap);
        }

        private static string GetSessionKeyId(PoolProtectionPayload payload, string wrapId)
        {
            return payload.PoolId + "|" + GetPublicKeyHash(payload.PublicKey) + "|" + wrapId;
        }

        private static string GetPublicKeyHash(string publicKey)
        {
            return Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(publicKey ?? ""))).ToLowerInvariant();
        }

        private static byte[] BuildDpapiEntropy(string poolId, string publicKeySha256, string wrapId)
        {
            string text = "RandomSelect.PoolContentKey.v1\0" + (poolId ?? "") + "\0"
                + (publicKeySha256 ?? "") + "\0" + (wrapId ?? "");
            return SHA256.HashData(Encoding.UTF8.GetBytes(text));
        }

        private static string GetLocalKeyDirectory()
        {
            string? dir = Environment.GetEnvironmentVariable(LocalKeyDirectoryEnv);
            if (!string.IsNullOrWhiteSpace(dir)) return Path.GetFullPath(dir);
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(appData)) appData = Path.GetTempPath();
            return Path.Combine(appData, LocalKeyFolderName);
        }

        private static string GetLocalKeyFilePath(PoolProtectionPayload payload)
        {
            string directory = GetLocalKeyDirectory();
            string file = GetCachePoolSegment(payload.PoolId) + "-"
                + GetPublicKeyHash(payload.PublicKey) + ".key";
            return Path.Combine(directory, file);
        }

        private static string ResolveCacheBaseDirectory()
        {
            string? explicitDir = Environment.GetEnvironmentVariable(CacheDirectoryEnv);
            if (!string.IsNullOrWhiteSpace(explicitDir))
                return Path.GetFullPath(explicitDir);

            string? cacheDir = Environment.GetEnvironmentVariable(FallbackCacheDirectoryEnv);
            if (!string.IsNullOrWhiteSpace(cacheDir))
                return Path.GetFullPath(Path.Combine(cacheDir, CacheFolderName));

            string appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(appData)) appData = Path.GetTempPath();
            return Path.Combine(appData, "Random Select", CacheFolderName);
        }

        private static string ResolveSessionCacheDirectory()
        {
            try
            {
                return Path.Combine(ResolveCacheBaseDirectory(), "s-" + SessionId);
            }
            catch
            {
                try
                {
                    return Path.Combine(Path.GetTempPath(), "RandomSelectPoolContent", "s-" + SessionId);
                }
                catch { return Path.Combine(Path.GetTempPath(), "s-" + SessionId); }
            }
        }

        private static void CacheDecryptedText(
            string fullPath, PoolProtectionPayload payload, string relativePath, string text)
        {
            try
            {
                string stamp = GetFileStamp(fullPath);
                string wrapId = GetContentWrapId(payload);
                lock (TextLock)
                {
                    TextCache[fullPath] = new CachedText
                    {
                        Stamp = stamp,
                        KeyWrapId = wrapId,
                        Text = text
                    };
                }
            }
            catch { }
        }

        private static void InvalidateTextCache(string path)
        {
            try
            {
                lock (TextLock) { TextCache.Remove(Path.GetFullPath(path)); }
            }
            catch { }
        }
    }
}
