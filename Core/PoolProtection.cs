using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace RandomDrawer
{
    /// <summary>卡池保护状态。</summary>
    public enum PoolProtectionState
    {
        None = 0,
        Legacy = 1,
        Protected = 2,
        Invalid = 3
    }

    /// <summary>保护容器的失败原因。界面按该值本地化，不直接展示 detail。</summary>
    public enum PoolProtectionError
    {
        None = 0,
        NotFound,
        LegacyFormat,
        UnsupportedFormat,
        InvalidEnvelope,
        SignatureInvalid,
        InvalidKey,
        InvalidPassword,
        WrongPassword,
        InvalidRecoveryFile,
        FileMissing,
        FileMismatch,
        UnexpectedFile,
        PathNotAllowed,
        IoError,
        ContentLocked,
        ContentDecryptionFailed,
        NoRecoveryFile
    }

    public sealed class PoolProtectionInfo
    {
        public PoolProtectionState State { get; set; }
        public string Name { get; set; } = "";
        public string PoolId { get; set; } = "";
        public PoolProtectionError Error { get; set; }
        public string Detail { get; set; } = "";
        public bool ContentEncrypted { get; set; }
        public bool ContentLocked { get; set; }
    }

    /// <summary>受保护容器的签名载荷。字段顺序与内容一旦签名后不可变。</summary>
    public sealed class PoolProtectionPayload
    {
        public int Format { get; set; }
        public string PoolId { get; set; } = "";
        public string Name { get; set; } = "";
        public string PublicKey { get; set; } = "";
        public string KeyAlgorithm { get; set; } = "";
        public PoolPasswordWrap PasswordWrap { get; set; } = new PoolPasswordWrap();
        public PoolRecoveryWrap? RecoveryWrap { get; set; }
        public List<PoolProtectedFile> Files { get; set; } = new List<PoolProtectedFile>();
        public string Data { get; set; } = "";
        public PoolContentProtection? Content { get; set; }
    }

    /// <summary>内容密钥与受保护名单的加密载荷。仅 Format 2 使用。</summary>
    public sealed class PoolContentProtection
    {
        public PoolContentKeyWrap KeyWrap { get; set; } = new PoolContentKeyWrap();
        public PoolContentCipher Data { get; set; } = new PoolContentCipher();
    }

    /// <summary>用签名私钥派生的密钥包装内容密钥（CEK）。</summary>
    public sealed class PoolContentKeyWrap
    {
        public string Algorithm { get; set; } = "";
        public string Kdf { get; set; } = "";
        public string Salt { get; set; } = "";
        public string Nonce { get; set; } = "";
        public string Ciphertext { get; set; } = "";
        public string Tag { get; set; } = "";
    }

    /// <summary>名单（Data）的 AES-256-GCM 密文。</summary>
    public sealed class PoolContentCipher
    {
        public string Algorithm { get; set; } = "";
        public string Nonce { get; set; } = "";
        public string Ciphertext { get; set; } = "";
        public string Tag { get; set; } = "";
    }

    public sealed class PoolPasswordWrap
    {
        public string Algorithm { get; set; } = "";
        public string Kdf { get; set; } = "";
        public int Iterations { get; set; }
        public string Salt { get; set; } = "";
        public string Nonce { get; set; } = "";
        public string Ciphertext { get; set; } = "";
        public string Tag { get; set; } = "";
    }

    public sealed class PoolRecoveryWrap
    {
        public string Algorithm { get; set; } = "";
        public string Nonce { get; set; } = "";
        public string Ciphertext { get; set; } = "";
        public string Tag { get; set; } = "";
    }

    public sealed class PoolProtectedFile
    {
        public string Path { get; set; } = "";
        public long Length { get; set; }
        public string Sha256 { get; set; } = "";
    }

    public sealed class PoolRecoveryFileData
    {
        public int Format { get; set; }
        public string Kind { get; set; } = "";
        public string PoolId { get; set; } = "";
        public string PoolName { get; set; } = "";
        public string Secret { get; set; } = "";
    }

    internal sealed class PoolProtectionEnvelope
    {
        public int Format { get; set; }
        public string Payload { get; set; } = "";
        public string Signature { get; set; } = "";
    }

    /// <summary>
    /// 一次受保护的写会话凭据。只在密码验证或恢复成功后获得；不包含密码本身。
    /// 不序列化，不写入日志，不进入卡池目录。
    /// </summary>
    public sealed class PoolWriteAccess : IDisposable
    {
        private byte[] _privateKeyPkcs8;
        private byte[]? _contentKey;
        private bool _disposed;

        internal PoolWriteAccess(
            string poolDir, string poolId, string publicKey, byte[] privateKeyPkcs8,
            byte[]? contentKey = null)
        {
            PoolDir = poolDir;
            PoolId = poolId;
            PublicKey = publicKey;
            _privateKeyPkcs8 = privateKeyPkcs8;
            _contentKey = contentKey != null && contentKey.Length > 0 ? contentKey : null;
        }

        public string PoolDir { get; }
        public string PoolId { get; }
        public string PublicKey { get; }
        public bool IsDisposed => _disposed;
        public bool HasContentKey => _contentKey != null && _contentKey.Length > 0;

        /// <summary>复制内容密钥供文件加解密层使用；调用方负责清零。</summary>
        internal byte[]? CopyContentKey()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(PoolWriteAccess));
            return _contentKey == null ? null : (byte[])_contentKey.Clone();
        }

        internal void AttachContentKey(byte[] contentKey)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(PoolWriteAccess));
            if (_contentKey != null && _contentKey.Length > 0)
                CryptographicOperations.ZeroMemory(_contentKey);
            _contentKey = contentKey.Length > 0 ? (byte[])contentKey.Clone() : null;
        }

        internal ECDsa CreateSigner()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(PoolWriteAccess));
            ECDsa ecdsa = ECDsa.Create();
            try
            {
                ecdsa.ImportPkcs8PrivateKey(_privateKeyPkcs8, out int read);
                if (read != _privateKeyPkcs8.Length)
                    throw new CryptographicException("私钥长度无效");
                return ecdsa;
            }
            catch
            {
                ecdsa.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_privateKeyPkcs8 != null && _privateKeyPkcs8.Length > 0)
                CryptographicOperations.ZeroMemory(_privateKeyPkcs8);
            _privateKeyPkcs8 = Array.Empty<byte>();
            if (_contentKey != null && _contentKey.Length > 0)
                CryptographicOperations.ZeroMemory(_contentKey);
            _contentKey = null;
        }
    }

    /// <summary>
    /// 新版加密卡池（防篡改）容器。数据文件仍为 data.lock，但内容改为 JSON 签名容器：
    /// {@code {"Format":1,"Payload":"<base64>","Signature":"<base64>"}}。
    ///
    /// 设计要点：
    ///   · 名单、逻辑名称、公钥、口令/恢复包装和受保护文件清单都在 Payload 内；
    ///   · Signature 用 ECDSA P-256 对 Payload 原始字节签名，无密码即可验证；
    ///   · 口令只用于解开被 AES-256-GCM 包装的私钥，不参与读取；
    ///   · 恢复文件保存随机密钥，可用它解开同一私钥后重设口令；
    ///   · 旧固定密钥格式仅作迁移来源，不在此处写入。
    /// </summary>
    public static class PoolProtection
    {
        public const string ContainerFileName = "data.lock";
        public const string RecoveryExtension = ".rsrec";
        public const string RecoveryKind = "RandomSelectPoolRecovery";
        public const int FormatVersion = 2;
        public const int LegacyFormatVersion = 1;
        public const int RecoveryFileFormatVersion = 1;
        public const int Pbkdf2Iterations = 600000;
        public const string EcdsaAlgorithm = "ECDSA-P256-SHA256";
        public const string AesGcmAlgorithm = "AES-256-GCM";
        public const string Pbkdf2Kdf = "PBKDF2-HMAC-SHA256";
        public const string HkdfKdf = "HKDF-SHA256";

        private const int SaltSize = 16;
        private const int NonceSize = 12;
        private const int TagSize = 16;
        private const int RecoverySecretSize = 32;
        private const int MinIterations = 10000;
        private const int MaxIterations = 5000000;

        private static readonly byte[] PasswordAad =
            Encoding.UTF8.GetBytes("RandomSelect.PoolProtection.Password.v1");
        private static readonly byte[] RecoveryAad =
            Encoding.UTF8.GetBytes("RandomSelect.PoolProtection.Recovery.v1");

        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = false,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        private static readonly JsonSerializerOptions RecoveryJsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        public static bool IsPathInsideDirectory(string directory, string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(directory) || string.IsNullOrWhiteSpace(path)) return false;
                string root = Path.GetFullPath(directory)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string full = Path.GetFullPath(path);
                return full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        /// <summary>根据 data.lock 判断保护状态。旧格式或未保护返回对应状态。</summary>
        public static PoolProtectionInfo Inspect(string poolDir)
        {
            var info = new PoolProtectionInfo();
            string folderName = "";
            try
            {
                if (string.IsNullOrWhiteSpace(poolDir) || !Directory.Exists(poolDir))
                {
                    info.State = PoolProtectionState.None;
                    info.Error = PoolProtectionError.NotFound;
                    return info;
                }

                string fullDir = Path.GetFullPath(poolDir)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                folderName = Path.GetFileName(fullDir);
                info.Name = folderName;

                string file = Path.Combine(fullDir, ContainerFileName);
                if (!File.Exists(file))
                {
                    info.State = PoolProtectionState.None;
                    return info;
                }

                string text = File.ReadAllText(file, Encoding.UTF8);
                if (text.TrimStart().StartsWith("{", StringComparison.Ordinal))
                {
                    PoolProtectionError err = TryReadProtectedText(text, out PoolProtectionPayload payload, out string detail);
                    if (err == PoolProtectionError.None)
                    {
                        info.State = PoolProtectionState.Protected;
                        info.Name = payload.Name;
                        info.PoolId = payload.PoolId;
                        info.Error = PoolProtectionError.None;
                        info.ContentEncrypted = payload.Format == FormatVersion && payload.Content != null;
                        info.ContentLocked = info.ContentEncrypted
                            && !PoolContentStore.IsLocalContentAvailable(payload);
                        return info;
                    }

                    info.State = PoolProtectionState.Invalid;
                    info.Error = err;
                    info.Detail = detail;
                    return info;
                }

                // 旧的固定密钥格式（Base64 密文）没有 JSON 头，按旧保护处理。
                info.State = PoolProtectionState.Legacy;
                info.Error = PoolProtectionError.None;
                return info;
            }
            catch (Exception ex)
            {
                info.State = PoolProtectionState.Invalid;
                info.Error = PoolProtectionError.IoError;
                info.Detail = ex.Message;
                return info;
            }
        }

        /// <summary>
        /// 仅快速判断 data.lock 是否为新版 JSON 容器；不验证签名、不读取载荷。
        /// 供避免在普通浏览流程误写受保护缓存的代码使用。
        /// </summary>
        public static bool HasNewFormatContainer(string poolDir)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(poolDir)) return false;
                string file = Path.Combine(poolDir, ContainerFileName);
                if (!File.Exists(file)) return false;
                using var reader = new StreamReader(file, Encoding.UTF8, true);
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

        /// <summary>
        /// 供扫描缓存与目录监视用的受保护文件系统指纹：包含 data.lock 本身、签名清单中的
        /// 每个文件、以及受保护目录中出现的额外文件。它只比较文件元数据（修改时间 / 长度），
        /// 用于在文件变化时触发重新扫描；真正的完整性校验仍由 VerifyAllFiles 完成。
        /// </summary>
        public static string BuildFileSystemStamp(string poolDir)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(poolDir)) return "";
                string lockPath = Path.Combine(poolDir, ContainerFileName);
                if (!File.Exists(lockPath) || !HasNewFormatContainer(poolDir)) return "";

                var sb = new StringBuilder();
                var lockInfo = new FileInfo(lockPath);
                sb.Append("lock=").Append(lockInfo.LastWriteTimeUtc.Ticks).Append(':')
                  .Append(lockInfo.Length).Append(';');

                PoolProtectionError err = TryReadProtected(poolDir, out PoolProtectionPayload payload, out _);
                if (err != PoolProtectionError.None)
                {
                    sb.Append("invalid;");
                    return sb.ToString();
                }

                sb.Append("id=").Append(payload.PoolId).Append(';');
                var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (PoolProtectedFile entry in payload.Files.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase))
                {
                    known.Add(entry.Path);
                    var fi = new FileInfo(Path.Combine(poolDir, entry.Path));
                    sb.Append("f=").Append(entry.Path.ToLowerInvariant()).Append(':')
                      .Append(fi.Exists ? fi.LastWriteTimeUtc.Ticks + ":" + fi.Length : "missing")
                      .Append(';');
                }

                foreach (string relative in PoolProtectedFiles.EnumerateCurrentProtectedPaths(poolDir))
                {
                    if (known.Contains(relative)) continue;
                    var fi = new FileInfo(Path.Combine(poolDir, relative));
                    sb.Append("x=").Append(relative.ToLowerInvariant()).Append(':')
                      .Append(fi.Exists ? fi.LastWriteTimeUtc.Ticks + ":" + fi.Length : "missing")
                      .Append(';');
                }
                return sb.ToString();
            }
            catch { return ""; }
        }

        /// <summary>显示用名称：新版受保护池取签名名称，其余取物理目录名。</summary>
        public static string GetDisplayName(string poolDir)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(poolDir)) return "";
                string info = Inspect(poolDir).Name;
                if (!string.IsNullOrEmpty(info)) return info;
                string full = Path.GetFullPath(poolDir)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                return Path.GetFileName(full);
            }
            catch { return ""; }
        }

        /// <summary>读取新版受保护容器并校验签名。不校验受保护文件哈希。</summary>
        public static PoolProtectionError TryReadProtected(
            string poolDir, out PoolProtectionPayload payload, out string detail)
        {
            payload = null!;
            detail = "";
            try
            {
                if (string.IsNullOrWhiteSpace(poolDir) || !Directory.Exists(poolDir))
                    return PoolProtectionError.NotFound;

                string file = Path.Combine(poolDir, ContainerFileName);
                if (!File.Exists(file)) return PoolProtectionError.NotFound;

                string text = File.ReadAllText(file, Encoding.UTF8);
                if (!text.TrimStart().StartsWith("{", StringComparison.Ordinal))
                    return PoolProtectionError.LegacyFormat;

                return TryReadProtectedText(text, out payload, out detail);
            }
            catch (Exception ex)
            {
                detail = ex.Message;
                return PoolProtectionError.IoError;
            }
        }

        /// <summary>读取并校验保护容器文本。旧格式返回 LegacyFormat。</summary>
        public static PoolProtectionError TryReadProtectedText(
            string text, out PoolProtectionPayload payload, out string detail)
        {
            payload = null!;
            detail = "";
            try
            {
                if (string.IsNullOrWhiteSpace(text)) { detail = "容器为空"; return PoolProtectionError.InvalidEnvelope; }

                string trimmed = text.TrimStart();
                if (!trimmed.StartsWith("{", StringComparison.Ordinal))
                    return PoolProtectionError.LegacyFormat;

                PoolProtectionEnvelope? env;
                try
                {
                    env = JsonSerializer.Deserialize<PoolProtectionEnvelope>(trimmed, JsonOptions);
                }
                catch (Exception ex)
                {
                    detail = "容器格式无效：" + ex.Message;
                    return PoolProtectionError.InvalidEnvelope;
                }

                if (env == null
                    || (env.Format != FormatVersion && env.Format != LegacyFormatVersion)
                    || string.IsNullOrWhiteSpace(env.Payload)
                    || string.IsNullOrWhiteSpace(env.Signature))
                {
                    detail = "容器头无效";
                    return PoolProtectionError.InvalidEnvelope;
                }

                byte[] payloadBytes;
                byte[] signature;
                try
                {
                    payloadBytes = Convert.FromBase64String(env.Payload);
                    signature = Convert.FromBase64String(env.Signature);
                }
                catch
                {
                    detail = "容器编码无效";
                    return PoolProtectionError.InvalidEnvelope;
                }

                PoolProtectionPayload? parsed;
                try
                {
                    parsed = JsonSerializer.Deserialize<PoolProtectionPayload>(payloadBytes, JsonOptions);
                }
                catch (Exception ex)
                {
                    detail = "载荷格式无效：" + ex.Message;
                    return PoolProtectionError.InvalidEnvelope;
                }

                if (parsed == null)
                {
                    detail = "载荷为空";
                    return PoolProtectionError.InvalidEnvelope;
                }

                if (!TryImportPublicKey(parsed.PublicKey, out ECDsa? ecdsa, out string keyDetail))
                {
                    detail = keyDetail;
                    return PoolProtectionError.InvalidKey;
                }

                using (ecdsa)
                {
                    bool verified;
                    try
                    {
                        verified = ecdsa!.VerifyData(
                            payloadBytes, signature, HashAlgorithmName.SHA256,
                            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
                    }
                    catch
                    {
                        verified = false;
                    }

                    if (!verified)
                    {
                        detail = "签名无效";
                        return PoolProtectionError.SignatureInvalid;
                    }
                }

                if (parsed.Format != env.Format)
                {
                    detail = "容器头与载荷版本不一致";
                    return PoolProtectionError.InvalidEnvelope;
                }

                PoolProtectionError structureError = ValidatePayloadStructure(parsed, out string structureDetail);
                if (structureError != PoolProtectionError.None)
                {
                    detail = structureDetail;
                    return structureError;
                }

                payload = parsed;
                return PoolProtectionError.None;
            }
            catch (Exception ex)
            {
                detail = ex.Message;
                return PoolProtectionError.InvalidEnvelope;
            }
        }

        /// <summary>校验清单中所有受保护文件的存在性、长度与 SHA-256。</summary>
        public static PoolProtectionError VerifyAllFiles(
            string poolDir, PoolProtectionPayload payload, out string detail)
        {
            detail = "";
            try
            {
                if (payload?.Files == null) { detail = "缺少受保护文件清单"; return PoolProtectionError.InvalidEnvelope; }
                foreach (PoolProtectedFile file in payload.Files)
                {
                    PoolProtectionError err = VerifyFileEntry(poolDir, file, out string oneDetail);
                    if (err != PoolProtectionError.None)
                    {
                        detail = oneDetail;
                        return err;
                    }
                }
                return PoolProtectionError.None;
            }
            catch (Exception ex)
            {
                detail = ex.Message;
                return PoolProtectionError.IoError;
            }
        }

        /// <summary>只校验清单中指定的一个文件。未在清单中返回 NotFound。</summary>
        public static PoolProtectionError VerifyFile(
            string poolDir, PoolProtectionPayload payload, string relativePath, out string detail)
        {
            detail = "";
            if (payload?.Files == null) { detail = "缺少受保护文件清单"; return PoolProtectionError.InvalidEnvelope; }
            string wanted = (relativePath ?? "").Replace('\\', '/');
            PoolProtectedFile? entry = payload.Files.FirstOrDefault(
                f => string.Equals(f.Path, wanted, StringComparison.OrdinalIgnoreCase));
            if (entry == null) { detail = "文件不在受保护清单中"; return PoolProtectionError.NotFound; }
            return VerifyFileEntry(poolDir, entry, out detail);
        }

        /// <summary>计算一个受保护文件的清单项。路径必须位于卡池目录内。</summary>
        public static PoolProtectionError TryComputeFileEntry(
            string poolDir, string relativePath, out PoolProtectedFile entry,
            out string detail)
        {
            entry = null!;
            detail = "";
            try
            {
                if (!TryResolveInside(poolDir, relativePath, out string fullPath, out string normalized))
                {
                    detail = "受保护文件路径非法";
                    return PoolProtectionError.PathNotAllowed;
                }

                var fi = new FileInfo(fullPath);
                if (!fi.Exists)
                {
                    detail = "文件不存在：" + normalized;
                    return PoolProtectionError.FileMissing;
                }

                using FileStream fs = new FileStream(
                    fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                byte[] hash = SHA256.HashData(fs);
                entry = new PoolProtectedFile
                {
                    Path = normalized,
                    Length = fs.Length,
                    Sha256 = Convert.ToHexString(hash).ToLowerInvariant()
                };
                return PoolProtectionError.None;
            }
            catch (Exception ex)
            {
                detail = ex.Message;
                return PoolProtectionError.IoError;
            }
        }

        /// <summary>用密码解开受保护容器的写凭据（私钥）。错误密码与损坏容器分别返回。</summary>
        public static PoolProtectionError TryUnlock(
            string poolDir, string password, out PoolWriteAccess access, out string detail)
        {
            access = null!;
            detail = "";
            if (string.IsNullOrEmpty(password))
            {
                detail = "密码不能为空";
                return PoolProtectionError.InvalidPassword;
            }

            PoolProtectionError err = TryReadProtected(poolDir, out PoolProtectionPayload payload, out detail);
            if (err != PoolProtectionError.None) return err;

            if (!TryUnwrapWithPassword(payload.PasswordWrap, password, out byte[] privateKey, out detail))
                return PoolProtectionError.WrongPassword;

            if (!PrivateMatchesPublic(privateKey, payload.PublicKey, out detail))
            {
                CryptographicOperations.ZeroMemory(privateKey);
                return PoolProtectionError.InvalidKey;
            }

            byte[]? contentKey = null;
            if (payload.Format == FormatVersion)
            {
                if (payload.Content == null)
                {
                    CryptographicOperations.ZeroMemory(privateKey);
                    detail = "缺少受保护内容";
                    return PoolProtectionError.InvalidEnvelope;
                }
                if (!PoolContentCrypto.TryUnwrapContentKey(
                    privateKey, payload.Content.KeyWrap, out contentKey, out detail))
                {
                    CryptographicOperations.ZeroMemory(privateKey);
                    return PoolProtectionError.InvalidKey;
                }
                if (!PoolContentCrypto.TryDecryptData(
                    contentKey, payload.PoolId, payload.Content.Data, out _, out detail))
                {
                    CryptographicOperations.ZeroMemory(privateKey);
                    CryptographicOperations.ZeroMemory(contentKey);
                    return PoolProtectionError.ContentDecryptionFailed;
                }
            }

            access = new PoolWriteAccess(
                NormalizeDir(poolDir), payload.PoolId, payload.PublicKey, privateKey, contentKey);
            return PoolProtectionError.None;
        }

        /// <summary>
        /// 创建新的受保护容器。先写入恢复文件，再原子写入容器；调用方负责清理旧明文数据文件。
        /// </summary>
        public static PoolProtectionError CreateProtected(
            string poolDir, string name, string data, IReadOnlyList<PoolProtectedFile> files,
            string password, string recoveryFilePath,
            out PoolWriteAccess access, out string detail)
        {
            access = null!;
            detail = "";
            try
            {
                if (string.IsNullOrWhiteSpace(poolDir) || !Directory.Exists(poolDir))
                {
                    detail = "卡池目录不存在";
                    return PoolProtectionError.NotFound;
                }

                if (string.IsNullOrWhiteSpace(name))
                {
                    detail = "卡池名称不能为空";
                    return PoolProtectionError.InvalidEnvelope;
                }

                if (string.IsNullOrEmpty(password))
                {
                    detail = "密码不能为空";
                    return PoolProtectionError.InvalidPassword;
                }

                if (string.IsNullOrWhiteSpace(recoveryFilePath))
                {
                    detail = "缺少恢复文件路径";
                    return PoolProtectionError.InvalidRecoveryFile;
                }

                if (IsPathInsideDirectory(poolDir, recoveryFilePath))
                {
                    detail = "恢复文件不能保存在卡池目录内";
                    return PoolProtectionError.PathNotAllowed;
                }

                PoolProtectionError fileError = ValidateFileList(files, out List<PoolProtectedFile> cleanFiles, out detail);
                if (fileError != PoolProtectionError.None) return fileError;

                using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                byte[] publicKeyBytes = ecdsa.ExportSubjectPublicKeyInfo();
                byte[] privateKeyBytes = ecdsa.ExportPkcs8PrivateKey();
                byte[] recoverySecret = RandomNumberGenerator.GetBytes(RecoverySecretSize);
                try
                {
                    string publicKey = Convert.ToBase64String(publicKeyBytes);
                    string poolId = Guid.NewGuid().ToString("N");

                    var payload = new PoolProtectionPayload
                    {
                        Format = LegacyFormatVersion,
                        PoolId = poolId,
                        Name = name,
                        PublicKey = publicKey,
                        KeyAlgorithm = EcdsaAlgorithm,
                        PasswordWrap = CreatePasswordWrap(privateKeyBytes, password),
                        RecoveryWrap = CreateRecoveryWrap(privateKeyBytes, recoverySecret),
                        Files = cleanFiles,
                        Data = data ?? ""
                    };

                    // 先把恢复文件写入用户选择的位置，再提交容器，避免出现“容器已启用但恢复文件未写成功”。
                    string recoveryText = BuildRecoveryFileText(poolId, name, recoverySecret);
                    try
                    {
                        WriteText(recoveryFilePath, recoveryText);
                    }
                    catch (Exception ex)
                    {
                        detail = "保存恢复文件失败：" + ex.Message;
                        return PoolProtectionError.IoError;
                    }

                    string envelopeText = BuildEnvelopeText(payload, ecdsa);
                    try
                    {
                        WriteContainerAtomic(NormalizeDir(poolDir), envelopeText);
                    }
                    catch (Exception ex)
                    {
                        detail = "写入保护容器失败：" + ex.Message;
                        return PoolProtectionError.IoError;
                    }

                    access = new PoolWriteAccess(
                        NormalizeDir(poolDir), poolId, publicKey, privateKeyBytes);
                    privateKeyBytes = Array.Empty<byte>();
                    return PoolProtectionError.None;
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(recoverySecret);
                    if (privateKeyBytes.Length > 0)
                        CryptographicOperations.ZeroMemory(privateKeyBytes);
                }
            }
            catch (Exception ex)
            {
                detail = ex.Message;
                return PoolProtectionError.IoError;
            }
        }

        /// <summary>
        /// 使用恢复文件解开签名私钥与内容密钥，不修改密码或容器。可用于换设备后的只读解锁。
        /// </summary>
        public static PoolProtectionError TryUnlockWithRecovery(
            string poolDir, string recoveryFilePath, out PoolWriteAccess access, out string detail)
        {
            access = null!;
            detail = "";
            try
            {
                if (string.IsNullOrWhiteSpace(recoveryFilePath))
                {
                    detail = "缺少恢复文件路径";
                    return PoolProtectionError.InvalidRecoveryFile;
                }

                PoolProtectionError err = TryReadProtected(poolDir, out PoolProtectionPayload payload, out detail);
                if (err != PoolProtectionError.None) return err;

                if (payload.RecoveryWrap == null)
                {
                    detail = "该卡池未设置恢复文件";
                    return PoolProtectionError.NoRecoveryFile;
                }

                if (!TryReadRecoveryFile(recoveryFilePath, out PoolRecoveryFileData? recovery, out detail))
                    return PoolProtectionError.InvalidRecoveryFile;

                if (!string.Equals(recovery!.PoolId, payload.PoolId, StringComparison.Ordinal))
                {
                    detail = "恢复文件不属于该卡池";
                    return PoolProtectionError.InvalidRecoveryFile;
                }

                if (!TryDecodeBase64(recovery.Secret, RecoverySecretSize, out byte[] recoverySecret))
                {
                    detail = "恢复文件密钥无效";
                    return PoolProtectionError.InvalidRecoveryFile;
                }

                try
                {
                    if (!TryUnwrapRecovery(payload.RecoveryWrap, recoverySecret, out byte[] privateKey, out detail))
                        return PoolProtectionError.InvalidRecoveryFile;

                    try
                    {
                        if (!PrivateMatchesPublic(privateKey, payload.PublicKey, out detail))
                        {
                            CryptographicOperations.ZeroMemory(privateKey);
                            return PoolProtectionError.InvalidKey;
                        }

                        byte[]? contentKey = null;
                        if (payload.Format == FormatVersion)
                        {
                            if (payload.Content == null)
                            {
                                CryptographicOperations.ZeroMemory(privateKey);
                                detail = "缺少受保护内容";
                                return PoolProtectionError.InvalidEnvelope;
                            }
                            if (!PoolContentCrypto.TryUnwrapContentKey(
                                privateKey, payload.Content.KeyWrap, out contentKey, out detail))
                            {
                                CryptographicOperations.ZeroMemory(privateKey);
                                return PoolProtectionError.InvalidKey;
                            }
                            if (!PoolContentCrypto.TryDecryptData(
                                contentKey, payload.PoolId, payload.Content.Data, out _, out detail))
                            {
                                CryptographicOperations.ZeroMemory(privateKey);
                                CryptographicOperations.ZeroMemory(contentKey);
                                return PoolProtectionError.ContentDecryptionFailed;
                            }
                        }

                        access = new PoolWriteAccess(
                            NormalizeDir(poolDir), payload.PoolId, payload.PublicKey,
                            privateKey, contentKey);
                        privateKey = Array.Empty<byte>();
                        contentKey = null;
                        return PoolProtectionError.None;
                    }
                    catch
                    {
                        CryptographicOperations.ZeroMemory(privateKey);
                        throw;
                    }
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(recoverySecret);
                }
            }
            catch (Exception ex)
            {
                detail = ex.Message;
                return PoolProtectionError.IoError;
            }
        }

        /// <summary>
        /// 创建新的加密保护容器。调用方须先用 contentKey 加密受保护文件，并传入密文清单；
        /// recoveryFilePath 为空时不生成恢复包装（恢复文件可选但推荐）。
        /// </summary>
        public static PoolProtectionError CreateProtectedEncrypted(
            string poolDir, string name, string data, IReadOnlyList<PoolProtectedFile> files,
            string password, string? recoveryFilePath, string poolId, byte[] contentKey,
            out PoolWriteAccess access, out string detail)
        {
            access = null!;
            detail = "";
            try
            {
                if (string.IsNullOrWhiteSpace(poolDir) || !Directory.Exists(poolDir))
                {
                    detail = "卡池目录不存在";
                    return PoolProtectionError.NotFound;
                }
                if (string.IsNullOrWhiteSpace(name))
                {
                    detail = "卡池名称不能为空";
                    return PoolProtectionError.InvalidEnvelope;
                }
                if (string.IsNullOrEmpty(password))
                {
                    detail = "密码不能为空";
                    return PoolProtectionError.InvalidPassword;
                }
                if (string.IsNullOrWhiteSpace(poolId))
                {
                    detail = "卡池标识不能为空";
                    return PoolProtectionError.InvalidEnvelope;
                }
                if (contentKey == null || contentKey.Length != PoolContentCrypto.ContentKeySize)
                {
                    detail = "内容密钥长度无效";
                    return PoolProtectionError.InvalidKey;
                }
                if (!string.IsNullOrWhiteSpace(recoveryFilePath)
                    && IsPathInsideDirectory(poolDir, recoveryFilePath))
                {
                    detail = "恢复文件不能保存在卡池目录内";
                    return PoolProtectionError.PathNotAllowed;
                }

                PoolProtectionError fileError = ValidateFileList(files, out List<PoolProtectedFile> cleanFiles, out detail);
                if (fileError != PoolProtectionError.None) return fileError;

                using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                byte[] publicKeyBytes = ecdsa.ExportSubjectPublicKeyInfo();
                byte[] privateKeyBytes = ecdsa.ExportPkcs8PrivateKey();
                byte[]? contentKeyCopy = (byte[])contentKey.Clone();
                byte[]? recoverySecret = null;
                try
                {
                    string publicKey = Convert.ToBase64String(publicKeyBytes);
                    PoolRecoveryWrap? recoveryWrap = null;
                    string? recoveryText = null;
                    if (!string.IsNullOrWhiteSpace(recoveryFilePath))
                    {
                        recoverySecret = RandomNumberGenerator.GetBytes(RecoverySecretSize);
                        recoveryWrap = CreateRecoveryWrap(privateKeyBytes, recoverySecret);
                        recoveryText = BuildRecoveryFileText(poolId, name, recoverySecret);
                    }

                    var payload = new PoolProtectionPayload
                    {
                        Format = FormatVersion,
                        PoolId = poolId,
                        Name = name,
                        PublicKey = publicKey,
                        KeyAlgorithm = EcdsaAlgorithm,
                        PasswordWrap = CreatePasswordWrap(privateKeyBytes, password),
                        RecoveryWrap = recoveryWrap,
                        Files = cleanFiles,
                        Data = "",
                        Content = new PoolContentProtection
                        {
                            KeyWrap = PoolContentCrypto.CreateKeyWrap(privateKeyBytes, contentKey),
                            Data = PoolContentCrypto.EncryptData(contentKey, poolId, data ?? "")
                        }
                    };

                    if (recoveryText != null)
                    {
                        try
                        {
                            WriteText(recoveryFilePath!, recoveryText);
                        }
                        catch (Exception ex)
                        {
                            detail = "保存恢复文件失败：" + ex.Message;
                            return PoolProtectionError.IoError;
                        }
                    }

                    string envelopeText = BuildEnvelopeText(payload, ecdsa);
                    try
                    {
                        WriteContainerAtomic(NormalizeDir(poolDir), envelopeText);
                    }
                    catch (Exception ex)
                    {
                        detail = "写入保护容器失败：" + ex.Message;
                        return PoolProtectionError.IoError;
                    }

                    access = new PoolWriteAccess(
                        NormalizeDir(poolDir), poolId, publicKey, privateKeyBytes, contentKeyCopy);
                    privateKeyBytes = Array.Empty<byte>();
                    contentKeyCopy = null;
                    return PoolProtectionError.None;
                }
                finally
                {
                    if (recoverySecret != null) CryptographicOperations.ZeroMemory(recoverySecret);
                    if (privateKeyBytes.Length > 0) CryptographicOperations.ZeroMemory(privateKeyBytes);
                    if (contentKeyCopy != null) CryptographicOperations.ZeroMemory(contentKeyCopy);
                }
            }
            catch (Exception ex)
            {
                detail = ex.Message;
                return PoolProtectionError.IoError;
            }
        }

        /// <summary>
        /// 把 Format 1 容器升级为 Format 2。调用方须已把所有受保护文件替换为密文并传入密文清单；
        /// 原有口令包装、恢复包装与密钥对全部保留，因此旧密码与旧恢复文件继续有效。
        /// </summary>
        public static PoolProtectionError UpgradeToEncrypted(
            string poolDir, PoolWriteAccess access, string? name, string? data,
            IReadOnlyList<PoolProtectedFile>? files, byte[] contentKey, out string detail)
        {
            detail = "";
            try
            {
                if (access == null || access.IsDisposed)
                {
                    detail = "写凭据无效";
                    return PoolProtectionError.InvalidKey;
                }
                if (contentKey == null || contentKey.Length != PoolContentCrypto.ContentKeySize)
                {
                    detail = "内容密钥长度无效";
                    return PoolProtectionError.InvalidKey;
                }

                PoolProtectionError err = TryReadProtected(poolDir, out PoolProtectionPayload payload, out detail);
                if (err != PoolProtectionError.None) return err;

                if (!string.Equals(payload.PoolId, access.PoolId, StringComparison.Ordinal)
                    || !string.Equals(payload.PublicKey, access.PublicKey, StringComparison.Ordinal))
                {
                    detail = "受保护容器已被替换";
                    return PoolProtectionError.InvalidKey;
                }
                if (payload.Format != LegacyFormatVersion)
                {
                    detail = "当前容器不需要升级";
                    return PoolProtectionError.UnsupportedFormat;
                }
                if (name != null)
                {
                    if (string.IsNullOrWhiteSpace(name)) { detail = "卡池名称不能为空"; return PoolProtectionError.InvalidEnvelope; }
                    payload.Name = name;
                }
                if (files == null)
                {
                    detail = "升级加密保护需要新的密文文件清单";
                    return PoolProtectionError.InvalidEnvelope;
                }
                PoolProtectionError fileError = ValidateFileList(files, out List<PoolProtectedFile> cleanFiles, out detail);
                if (fileError != PoolProtectionError.None) return fileError;

                string newData = data ?? payload.Data ?? "";
                using ECDsa signer = access.CreateSigner();
                byte[] privateKeyBytes = signer.ExportPkcs8PrivateKey();
                try
                {
                    payload.Format = FormatVersion;
                    payload.Data = "";
                    payload.Files = cleanFiles;
                    payload.Content = new PoolContentProtection
                    {
                        KeyWrap = PoolContentCrypto.CreateKeyWrap(privateKeyBytes, contentKey),
                        Data = PoolContentCrypto.EncryptData(contentKey, payload.PoolId, newData)
                    };

                    string envelopeText = BuildEnvelopeText(payload, signer);
                    WriteContainerAtomic(NormalizeDir(poolDir), envelopeText);
                    access.AttachContentKey(contentKey);
                    return PoolProtectionError.None;
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(privateKeyBytes);
                }
            }
            catch (Exception ex)
            {
                detail = ex.Message;
                return PoolProtectionError.IoError;
            }
        }

        /// <summary>
        /// 重签已有受保护容器。name/data/files 为 null 时保留原值；newPassword 非空时重新包装私钥。
        /// 必须持有该池的写凭据，且凭据与容器身份一致。
        /// </summary>
        public static PoolProtectionError UpdateProtected(
            string poolDir, PoolWriteAccess access,
            string? name, string? data, IReadOnlyList<PoolProtectedFile>? files,
            string? newPassword, out string detail)
        {
            detail = "";
            try
            {
                if (access == null || access.IsDisposed)
                {
                    detail = "写凭据无效";
                    return PoolProtectionError.InvalidKey;
                }

                string normalizedDir = NormalizeDir(poolDir);
                // 写凭据按容器身份（PoolId + 公钥）校验，不按物理路径绑定：
                // 同一受保护卡池的复制副本或移动后的目录仍需允许用原密码签名。
                if (newPassword != null && newPassword.Length == 0)
                {
                    detail = "新密码不能为空";
                    return PoolProtectionError.InvalidPassword;
                }

                PoolProtectionError err = TryReadProtected(poolDir, out PoolProtectionPayload payload, out detail);
                if (err != PoolProtectionError.None) return err;

                if (!string.Equals(payload.PoolId, access.PoolId, StringComparison.Ordinal)
                    || !string.Equals(payload.PublicKey, access.PublicKey, StringComparison.Ordinal))
                {
                    detail = "受保护容器已被替换";
                    return PoolProtectionError.InvalidKey;
                }

                if (name != null)
                {
                    if (string.IsNullOrWhiteSpace(name)) { detail = "卡池名称不能为空"; return PoolProtectionError.InvalidEnvelope; }
                    payload.Name = name;
                }

                if (payload.Format == FormatVersion)
                {
                    if (payload.Content == null)
                    {
                        detail = "缺少受保护内容";
                        return PoolProtectionError.InvalidEnvelope;
                    }
                    if (data != null)
                    {
                        byte[]? contentKey = access.CopyContentKey();
                        if (contentKey == null)
                        {
                            detail = "写凭据缺少内容密钥";
                            return PoolProtectionError.InvalidKey;
                        }
                        try
                        {
                            payload.Content.Data = PoolContentCrypto.EncryptData(
                                contentKey, payload.PoolId, data);
                            payload.Data = "";
                        }
                        finally
                        {
                            CryptographicOperations.ZeroMemory(contentKey);
                        }
                    }
                }
                else if (data != null)
                {
                    payload.Data = data;
                }

                if (files != null)
                {
                    PoolProtectionError fileError = ValidateFileList(files, out List<PoolProtectedFile> cleanFiles, out detail);
                    if (fileError != PoolProtectionError.None) return fileError;
                    payload.Files = cleanFiles;
                }

                if (newPassword != null)
                {
                    using ECDsa signer = access.CreateSigner();
                    byte[] privateKey = signer.ExportPkcs8PrivateKey();
                    try
                    {
                        payload.PasswordWrap = CreatePasswordWrap(privateKey, newPassword);
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(privateKey);
                    }
                }

                using ECDsa signingKey = access.CreateSigner();
                string envelopeText = BuildEnvelopeText(payload, signingKey);
                WriteContainerAtomic(normalizedDir, envelopeText);
                return PoolProtectionError.None;
            }
            catch (Exception ex)
            {
                detail = ex.Message;
                return PoolProtectionError.IoError;
            }
        }

        /// <summary>使用恢复文件解开私钥，并设置新密码后重签容器。</summary>
        public static PoolProtectionError ResetPasswordWithRecovery(
            string poolDir, string recoveryFilePath, string newPassword,
            out PoolWriteAccess access, out string detail)
        {
            access = null!;
            detail = "";
            try
            {
                if (string.IsNullOrEmpty(newPassword))
                {
                    detail = "新密码不能为空";
                    return PoolProtectionError.InvalidPassword;
                }

                PoolProtectionError err = TryReadProtected(poolDir, out PoolProtectionPayload payload, out detail);
                if (err != PoolProtectionError.None) return err;

                if (payload.RecoveryWrap == null)
                {
                    detail = "该卡池未设置恢复文件";
                    return PoolProtectionError.NoRecoveryFile;
                }

                if (!TryReadRecoveryFile(recoveryFilePath, out PoolRecoveryFileData? recovery, out detail))
                    return PoolProtectionError.InvalidRecoveryFile;

                if (!string.Equals(recovery!.PoolId, payload.PoolId, StringComparison.Ordinal))
                {
                    detail = "恢复文件不属于该卡池";
                    return PoolProtectionError.InvalidRecoveryFile;
                }

                if (!TryDecodeBase64(recovery.Secret, RecoverySecretSize, out byte[] recoverySecret))
                {
                    detail = "恢复文件密钥无效";
                    return PoolProtectionError.InvalidRecoveryFile;
                }

                try
                {
                    if (!TryUnwrapRecovery(payload.RecoveryWrap, recoverySecret, out byte[] privateKey, out detail))
                        return PoolProtectionError.InvalidRecoveryFile;

                    if (!PrivateMatchesPublic(privateKey, payload.PublicKey, out detail))
                    {
                        CryptographicOperations.ZeroMemory(privateKey);
                        return PoolProtectionError.InvalidKey;
                    }

                    byte[]? contentKey = null;
                    if (payload.Format == FormatVersion)
                    {
                        if (payload.Content == null)
                        {
                            CryptographicOperations.ZeroMemory(privateKey);
                            detail = "缺少受保护内容";
                            return PoolProtectionError.InvalidEnvelope;
                        }
                        if (!PoolContentCrypto.TryUnwrapContentKey(
                            privateKey, payload.Content.KeyWrap, out contentKey, out detail))
                        {
                            CryptographicOperations.ZeroMemory(privateKey);
                            return PoolProtectionError.InvalidKey;
                        }
                        if (!PoolContentCrypto.TryDecryptData(
                            contentKey, payload.PoolId, payload.Content.Data, out _, out detail))
                        {
                            CryptographicOperations.ZeroMemory(privateKey);
                            CryptographicOperations.ZeroMemory(contentKey);
                            return PoolProtectionError.ContentDecryptionFailed;
                        }
                    }

                    payload.PasswordWrap = CreatePasswordWrap(privateKey, newPassword);
                    using ECDsa signer = ECDsa.Create();
                    signer.ImportPkcs8PrivateKey(privateKey, out _);
                    string envelopeText = BuildEnvelopeText(payload, signer);
                    WriteContainerAtomic(NormalizeDir(poolDir), envelopeText);

                    access = new PoolWriteAccess(
                        NormalizeDir(poolDir), payload.PoolId, payload.PublicKey, privateKey, contentKey);
                    privateKey = Array.Empty<byte>();
                    contentKey = null;
                    return PoolProtectionError.None;
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(recoverySecret);
                }
            }
            catch (Exception ex)
            {
                detail = ex.Message;
                return PoolProtectionError.IoError;
            }
        }

        /// <summary>用当前写权限重新生成恢复文件，旧恢复文件随即失效。</summary>
        public static PoolProtectionError RegenerateRecoveryFile(
            string poolDir, PoolWriteAccess access, string recoveryFilePath, out string detail)
        {
            detail = "";
            try
            {
                if (access == null || access.IsDisposed)
                {
                    detail = "写凭据无效";
                    return PoolProtectionError.InvalidKey;
                }

                if (IsPathInsideDirectory(poolDir, recoveryFilePath))
                {
                    detail = "恢复文件不能保存在卡池目录内";
                    return PoolProtectionError.PathNotAllowed;
                }

                PoolProtectionError err = TryReadProtected(poolDir, out PoolProtectionPayload payload, out detail);
                if (err != PoolProtectionError.None) return err;

                if (!string.Equals(payload.PoolId, access.PoolId, StringComparison.Ordinal)
                    || !string.Equals(payload.PublicKey, access.PublicKey, StringComparison.Ordinal))
                {
                    detail = "受保护容器已被替换";
                    return PoolProtectionError.InvalidKey;
                }

                byte[] recoverySecret = RandomNumberGenerator.GetBytes(RecoverySecretSize);
                try
                {
                    using ECDsa signer = access.CreateSigner();
                    byte[] privateKey = signer.ExportPkcs8PrivateKey();
                    try
                    {
                        payload.RecoveryWrap = CreateRecoveryWrap(privateKey, recoverySecret);
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(privateKey);
                    }

                    string recoveryText = BuildRecoveryFileText(payload.PoolId, payload.Name, recoverySecret);
                    WriteText(recoveryFilePath, recoveryText);

                    string envelopeText = BuildEnvelopeText(payload, signer);
                    WriteContainerAtomic(NormalizeDir(poolDir), envelopeText);
                    return PoolProtectionError.None;
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(recoverySecret);
                }
            }
            catch (Exception ex)
            {
                detail = ex.Message;
                return PoolProtectionError.IoError;
            }
        }

        // ============================================================
        // 私有实现
        // ============================================================

        private static PoolProtectionError ValidatePayloadStructure(
            PoolProtectionPayload payload, out string detail)
        {
            detail = "";
            if (payload.Format != FormatVersion && payload.Format != LegacyFormatVersion)
            {
                detail = "不支持的载荷版本";
                return PoolProtectionError.UnsupportedFormat;
            }

            if (string.IsNullOrWhiteSpace(payload.PoolId))
            {
                detail = "缺少卡池标识";
                return PoolProtectionError.InvalidEnvelope;
            }

            if (string.IsNullOrWhiteSpace(payload.Name))
            {
                detail = "缺少卡池名称";
                return PoolProtectionError.InvalidEnvelope;
            }

            if (!string.Equals(payload.KeyAlgorithm, EcdsaAlgorithm, StringComparison.Ordinal))
            {
                detail = "不支持的签名算法";
                return PoolProtectionError.UnsupportedFormat;
            }

            if (!TryImportPublicKey(payload.PublicKey, out ECDsa? ecdsa, out detail))
                return PoolProtectionError.InvalidKey;
            ecdsa?.Dispose();

            if (!ValidatePasswordWrap(payload.PasswordWrap, out detail))
                return PoolProtectionError.InvalidEnvelope;

            if (payload.Format == LegacyFormatVersion)
            {
                if (!ValidateRecoveryWrap(payload.RecoveryWrap, out detail))
                    return PoolProtectionError.InvalidEnvelope;
                if (payload.Content != null)
                {
                    detail = "旧版载荷不能包含加密内容";
                    return PoolProtectionError.InvalidEnvelope;
                }
            }
            else
            {
                if (payload.RecoveryWrap != null && !ValidateRecoveryWrap(payload.RecoveryWrap, out detail))
                    return PoolProtectionError.InvalidEnvelope;
                if (payload.Content == null)
                {
                    detail = "缺少受保护内容";
                    return PoolProtectionError.InvalidEnvelope;
                }
                if (!PoolContentCrypto.ValidateKeyWrap(payload.Content.KeyWrap, out detail))
                    return PoolProtectionError.InvalidEnvelope;
                if (!PoolContentCrypto.ValidateDataCipher(payload.Content.Data, out detail))
                    return PoolProtectionError.InvalidEnvelope;
                if (!string.IsNullOrEmpty(payload.Data))
                {
                    detail = "加密容器的载荷不能同时包含明文名单";
                    return PoolProtectionError.InvalidEnvelope;
                }
            }

            if (payload.Files == null)
            {
                detail = "缺少受保护文件清单";
                return PoolProtectionError.InvalidEnvelope;
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (PoolProtectedFile? file in payload.Files)
            {
                if (file == null || string.IsNullOrWhiteSpace(file.Path))
                {
                    detail = "受保护文件条目为空";
                    return PoolProtectionError.InvalidEnvelope;
                }

                if (!IsSafeManifestPath(file.Path))
                {
                    detail = "受保护文件路径非法";
                    return PoolProtectionError.PathNotAllowed;
                }

                if (file.Length < 0 || !IsHexSha256(file.Sha256))
                {
                    detail = "受保护文件摘要无效";
                    return PoolProtectionError.InvalidEnvelope;
                }

                if (!seen.Add(file.Path.Replace('\\', '/')))
                {
                    detail = "受保护文件清单包含重复项";
                    return PoolProtectionError.InvalidEnvelope;
                }
            }

            if (payload.Format == LegacyFormatVersion && payload.Data == null)
            {
                detail = "缺少名单数据";
                return PoolProtectionError.InvalidEnvelope;
            }

            return PoolProtectionError.None;
        }

        private static PoolProtectionError ValidateFileList(
            IReadOnlyList<PoolProtectedFile> files,
            out List<PoolProtectedFile> clean, out string detail)
        {
            clean = new List<PoolProtectedFile>();
            detail = "";
            if (files == null)
            {
                detail = "缺少受保护文件清单";
                return PoolProtectionError.InvalidEnvelope;
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (PoolProtectedFile? raw in files)
            {
                if (raw == null || string.IsNullOrWhiteSpace(raw.Path))
                {
                    detail = "受保护文件条目为空";
                    return PoolProtectionError.InvalidEnvelope;
                }

                if (!IsSafeManifestPath(raw.Path))
                {
                    detail = "受保护文件路径非法";
                    return PoolProtectionError.PathNotAllowed;
                }

                if (raw.Length < 0 || !IsHexSha256(raw.Sha256))
                {
                    detail = "受保护文件摘要无效";
                    return PoolProtectionError.InvalidEnvelope;
                }

                string normalized = raw.Path.Replace('\\', '/');
                if (!seen.Add(normalized))
                {
                    detail = "受保护文件清单包含重复项";
                    return PoolProtectionError.InvalidEnvelope;
                }

                clean.Add(new PoolProtectedFile
                {
                    Path = normalized,
                    Length = raw.Length,
                    Sha256 = raw.Sha256.ToLowerInvariant()
                });
            }

            clean.Sort((a, b) => string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase));
            return PoolProtectionError.None;
        }

        private static PoolProtectionError VerifyFileEntry(
            string poolDir, PoolProtectedFile entry, out string detail)
        {
            detail = "";
            if (!TryResolveInside(poolDir, entry.Path, out string fullPath, out string normalized))
            {
                detail = "受保护文件路径非法：" + entry.Path;
                return PoolProtectionError.PathNotAllowed;
            }

            try
            {
                var fi = new FileInfo(fullPath);
                if (!fi.Exists)
                {
                    detail = "受保护文件缺失：" + normalized;
                    return PoolProtectionError.FileMissing;
                }

                if (fi.Length != entry.Length)
                {
                    detail = "受保护文件长度不符：" + normalized;
                    return PoolProtectionError.FileMismatch;
                }

                using FileStream fs = new FileStream(
                    fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                byte[] hash = SHA256.HashData(fs);
                string actual = Convert.ToHexString(hash).ToLowerInvariant();
                if (!string.Equals(actual, entry.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    detail = "受保护文件内容不符：" + normalized;
                    return PoolProtectionError.FileMismatch;
                }

                return PoolProtectionError.None;
            }
            catch (Exception ex)
            {
                detail = ex.Message;
                return PoolProtectionError.IoError;
            }
        }

        private static bool TryResolveInside(
            string poolDir, string relativePath, out string fullPath, out string normalized)
        {
            fullPath = "";
            normalized = "";
            if (string.IsNullOrWhiteSpace(poolDir) || string.IsNullOrWhiteSpace(relativePath))
                return false;
            if (!IsSafeManifestPath(relativePath)) return false;

            try
            {
                string root = NormalizeDir(poolDir);
                string combined = Path.GetFullPath(Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar)));
                if (!combined.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    return false;
                fullPath = combined;
                normalized = relativePath.Replace('\\', '/');
                return true;
            }
            catch { return false; }
        }

        private static bool IsSafeManifestPath(string relativePath)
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

        private static bool IsHexSha256(string? value)
        {
            if (value == null || value.Length != 64) return false;
            foreach (char c in value)
            {
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F')))
                    return false;
            }
            return true;
        }

        private static bool ValidatePasswordWrap(PoolPasswordWrap? wrap, out string detail)
        {
            detail = "";
            if (wrap == null)
            {
                detail = "缺少口令包装";
                return false;
            }

            if (!string.Equals(wrap.Algorithm, AesGcmAlgorithm, StringComparison.Ordinal)
                || !string.Equals(wrap.Kdf, Pbkdf2Kdf, StringComparison.Ordinal))
            {
                detail = "口令包装算法不受支持";
                return false;
            }

            if (wrap.Iterations < MinIterations || wrap.Iterations > MaxIterations)
            {
                detail = "口令迭代次数不受支持";
                return false;
            }

            if (!TryDecodeBase64(wrap.Salt, SaltSize, out _)
                || !TryDecodeBase64(wrap.Nonce, NonceSize, out _)
                || !TryDecodeBase64(wrap.Tag, TagSize, out _)
                || !TryDecodeBase64(wrap.Ciphertext, -1, out _))
            {
                detail = "口令包装数据无效";
                return false;
            }

            return true;
        }

        private static bool ValidateRecoveryWrap(PoolRecoveryWrap? wrap, out string detail)
        {
            detail = "";
            if (wrap == null)
            {
                detail = "缺少恢复包装";
                return false;
            }

            if (!string.Equals(wrap.Algorithm, AesGcmAlgorithm, StringComparison.Ordinal))
            {
                detail = "恢复包装算法不受支持";
                return false;
            }

            if (!TryDecodeBase64(wrap.Nonce, NonceSize, out _)
                || !TryDecodeBase64(wrap.Tag, TagSize, out _)
                || !TryDecodeBase64(wrap.Ciphertext, -1, out _))
            {
                detail = "恢复包装数据无效";
                return false;
            }

            return true;
        }

        private static bool TryDecodeBase64(string? text, int expectedLength, out byte[] bytes)
        {
            bytes = Array.Empty<byte>();
            if (string.IsNullOrWhiteSpace(text)) return false;
            try
            {
                byte[] decoded = Convert.FromBase64String(text);
                if (expectedLength > 0 && decoded.Length != expectedLength) return false;
                if (expectedLength < 0 && decoded.Length == 0) return false;
                bytes = decoded;
                return true;
            }
            catch { return false; }
        }

        private static bool TryImportPublicKey(string publicKeyBase64, out ECDsa? ecdsa, out string detail)
        {
            ecdsa = null;
            detail = "";
            byte[] publicKeyBytes;
            try
            {
                publicKeyBytes = Convert.FromBase64String(publicKeyBase64);
            }
            catch
            {
                detail = "公钥编码无效";
                return false;
            }

            try
            {
                ECDsa key = ECDsa.Create();
                key.ImportSubjectPublicKeyInfo(publicKeyBytes, out int read);
                if (read != publicKeyBytes.Length || key.KeySize != 256)
                {
                    key.Dispose();
                    detail = "公钥曲线不受支持";
                    return false;
                }
                ecdsa = key;
                return true;
            }
            catch
            {
                detail = "公钥无效";
                return false;
            }
        }

        private static bool TryUnwrapWithPassword(
            PoolPasswordWrap wrap, string password, out byte[] privateKey, out string detail)
        {
            privateKey = Array.Empty<byte>();
            detail = "";
            if (!TryDecodeBase64(wrap.Salt, SaltSize, out byte[] salt)
                || !TryDecodeBase64(wrap.Nonce, NonceSize, out byte[] nonce)
                || !TryDecodeBase64(wrap.Tag, TagSize, out byte[] tag)
                || !TryDecodeBase64(wrap.Ciphertext, -1, out byte[] cipher))
            {
                detail = "口令包装数据无效";
                return false;
            }

            byte[] passwordBytes = Encoding.UTF8.GetBytes(password);
            byte[] key = Array.Empty<byte>();
            try
            {
                key = Rfc2898DeriveBytes.Pbkdf2(
                    passwordBytes, salt, wrap.Iterations, HashAlgorithmName.SHA256, 32);
                byte[] plain = new byte[cipher.Length];
                using (var gcm = new AesGcm(key, TagSize))
                {
                    gcm.Decrypt(nonce, cipher, tag, plain, PasswordAad);
                }
                privateKey = plain;
                return true;
            }
            catch
            {
                detail = "密码错误或私钥包装损坏";
                return false;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(passwordBytes);
                if (key.Length > 0) CryptographicOperations.ZeroMemory(key);
            }
        }

        private static bool TryUnwrapRecovery(
            PoolRecoveryWrap wrap, byte[] recoverySecret, out byte[] privateKey, out string detail)
        {
            privateKey = Array.Empty<byte>();
            detail = "";
            if (!TryDecodeBase64(wrap.Nonce, NonceSize, out byte[] nonce)
                || !TryDecodeBase64(wrap.Tag, TagSize, out byte[] tag)
                || !TryDecodeBase64(wrap.Ciphertext, -1, out byte[] cipher))
            {
                detail = "恢复包装数据无效";
                return false;
            }

            try
            {
                byte[] plain = new byte[cipher.Length];
                using (var gcm = new AesGcm(recoverySecret, TagSize))
                {
                    gcm.Decrypt(nonce, cipher, tag, plain, RecoveryAad);
                }
                privateKey = plain;
                return true;
            }
            catch
            {
                detail = "恢复文件无效或恢复包装损坏";
                return false;
            }
        }

        private static PoolPasswordWrap CreatePasswordWrap(byte[] privateKey, string password)
        {
            byte[] salt = RandomNumberGenerator.GetBytes(SaltSize);
            byte[] nonce = RandomNumberGenerator.GetBytes(NonceSize);
            byte[] passwordBytes = Encoding.UTF8.GetBytes(password);
            byte[] key = Rfc2898DeriveBytes.Pbkdf2(
                passwordBytes, salt, Pbkdf2Iterations, HashAlgorithmName.SHA256, 32);
            try
            {
                byte[] cipher = new byte[privateKey.Length];
                byte[] tag = new byte[TagSize];
                using (var gcm = new AesGcm(key, TagSize))
                    gcm.Encrypt(nonce, privateKey, cipher, tag, PasswordAad);
                return new PoolPasswordWrap
                {
                    Algorithm = AesGcmAlgorithm,
                    Kdf = Pbkdf2Kdf,
                    Iterations = Pbkdf2Iterations,
                    Salt = Convert.ToBase64String(salt),
                    Nonce = Convert.ToBase64String(nonce),
                    Ciphertext = Convert.ToBase64String(cipher),
                    Tag = Convert.ToBase64String(tag)
                };
            }
            finally
            {
                CryptographicOperations.ZeroMemory(passwordBytes);
                CryptographicOperations.ZeroMemory(key);
            }
        }

        private static PoolRecoveryWrap CreateRecoveryWrap(byte[] privateKey, byte[] recoverySecret)
        {
            byte[] nonce = RandomNumberGenerator.GetBytes(NonceSize);
            byte[] cipher = new byte[privateKey.Length];
            byte[] tag = new byte[TagSize];
            using (var gcm = new AesGcm(recoverySecret, TagSize))
                gcm.Encrypt(nonce, privateKey, cipher, tag, RecoveryAad);
            return new PoolRecoveryWrap
            {
                Algorithm = AesGcmAlgorithm,
                Nonce = Convert.ToBase64String(nonce),
                Ciphertext = Convert.ToBase64String(cipher),
                Tag = Convert.ToBase64String(tag)
            };
        }

        private static bool PrivateMatchesPublic(byte[] privateKeyBytes, string publicKeyBase64, out string detail)
        {
            detail = "";
            try
            {
                using ECDsa key = ECDsa.Create();
                key.ImportPkcs8PrivateKey(privateKeyBytes, out int read);
                if (read != privateKeyBytes.Length || key.KeySize != 256)
                {
                    detail = "私钥无效";
                    return false;
                }

                string derived = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
                if (!string.Equals(derived, publicKeyBase64, StringComparison.Ordinal))
                {
                    detail = "私钥与公钥不匹配";
                    return false;
                }
                return true;
            }
            catch
            {
                detail = "私钥无效";
                return false;
            }
        }

        private static string BuildEnvelopeText(PoolProtectionPayload payload, ECDsa signer)
        {
            byte[] payloadBytes = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions);
            byte[] signature = signer.SignData(
                payloadBytes, HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            var env = new PoolProtectionEnvelope
            {
                Format = payload.Format,
                Payload = Convert.ToBase64String(payloadBytes),
                Signature = Convert.ToBase64String(signature)
            };
            return JsonSerializer.Serialize(env, JsonOptions);
        }

        private static string BuildRecoveryFileText(string poolId, string name, byte[] recoverySecret)
        {
            var data = new PoolRecoveryFileData
            {
                Format = RecoveryFileFormatVersion,
                Kind = RecoveryKind,
                PoolId = poolId,
                PoolName = name,
                Secret = Convert.ToBase64String(recoverySecret)
            };
            return JsonSerializer.Serialize(data, RecoveryJsonOptions);
        }

        private static bool TryReadRecoveryFile(
            string path, out PoolRecoveryFileData? recovery, out string detail)
        {
            recovery = null;
            detail = "";
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                {
                    detail = "恢复文件不存在";
                    return false;
                }

                string text = File.ReadAllText(path, Encoding.UTF8);
                PoolRecoveryFileData? data =
                    JsonSerializer.Deserialize<PoolRecoveryFileData>(text, JsonOptions);
                if (data == null || data.Format != RecoveryFileFormatVersion
                    || !string.Equals(data.Kind, RecoveryKind, StringComparison.Ordinal)
                    || string.IsNullOrWhiteSpace(data.PoolId))
                {
                    detail = "恢复文件格式无效";
                    return false;
                }

                recovery = data;
                return true;
            }
            catch (Exception ex)
            {
                detail = "读取恢复文件失败：" + ex.Message;
                return false;
            }
        }

        private static void WriteContainerAtomic(string poolDir, string text)
        {
            string path = Path.Combine(poolDir, ContainerFileName);
            string temp = Path.Combine(
                poolDir, ContainerFileName + ".tmp-" + Guid.NewGuid().ToString("N"));
            try
            {
                File.WriteAllText(temp, text, new UTF8Encoding(false));
                if (File.Exists(path))
                {
                    try { File.Replace(temp, path, null); }
                    catch { File.Move(temp, path, true); }
                }
                else
                {
                    File.Move(temp, path);
                }
            }
            catch
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                throw;
            }
        }

        private static void WriteText(string path, string text)
        {
            try
            {
                string? parent = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(parent) && !Directory.Exists(parent))
                    Directory.CreateDirectory(parent);
                File.WriteAllText(path, text, new UTF8Encoding(false));
            }
            catch
            {
                throw;
            }
        }

        private static string NormalizeDir(string dir)
        {
            return Path.GetFullPath(dir)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
    }
}
