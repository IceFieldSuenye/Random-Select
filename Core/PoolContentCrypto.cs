using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace RandomDrawer
{
    /// <summary>
    /// 受保护内容加密的密码学原语：内容密钥包装、名单加密、受保护文件的分块加密。
    /// 所有密钥和明文临时数据均不作为日志输出；调用方负责在使用后清零密钥。
    /// </summary>
    internal static class PoolContentCrypto
    {
        public const int ContentKeySize = 32;
        private const int SaltSize = 16;
        private const int NonceSize = 12;
        private const int TagSize = 16;
        private const int HeaderSize = 32;
        private const int ChunkSize = 1024 * 1024;
        private const int MaxChunkSize = 16 * 1024 * 1024;
        private const byte FileFormatVersion = 1;
        private const int ContentKeyWrapVersion = 1;
        private const int ContentDataVersion = 1;

        private static readonly byte[] FileMagic = Encoding.ASCII.GetBytes("RSENC2");
        private static readonly byte[] ContentKeyWrapAad =
            Encoding.UTF8.GetBytes("RandomSelect.PoolProtection.ContentKeyWrap.v2");
        private static readonly byte[] ContentKeyKdfInfo =
            Encoding.UTF8.GetBytes("RandomSelect.PoolProtection.ContentKey.v2");
        private static readonly byte[] DataKeyInfo =
            Encoding.UTF8.GetBytes("RandomSelect.PoolProtection.DataKey.v2");
        private static readonly byte[] DataAadPrefix =
            Encoding.UTF8.GetBytes("RandomSelect.PoolProtection.Data.v2");
        private static readonly byte[] FileKeyInfoPrefix =
            Encoding.UTF8.GetBytes("RandomSelect.PoolProtection.FileKey.v2\0");

        public static byte[] GenerateContentKey()
        {
            return RandomNumberGenerator.GetBytes(ContentKeySize);
        }

        public static PoolContentKeyWrap CreateKeyWrap(byte[] privateKeyPkcs8, byte[] contentKey)
        {
            if (privateKeyPkcs8 == null || privateKeyPkcs8.Length == 0)
                throw new ArgumentException("签名私钥为空", nameof(privateKeyPkcs8));
            if (contentKey == null || contentKey.Length != ContentKeySize)
                throw new ArgumentException("内容密钥长度无效", nameof(contentKey));

            byte[] salt = RandomNumberGenerator.GetBytes(SaltSize);
            byte[] nonce = RandomNumberGenerator.GetBytes(NonceSize);
            byte[] kek = DeriveKeyWrapKey(privateKeyPkcs8, salt);
            byte[] ciphertext = new byte[ContentKeySize];
            byte[] tag = new byte[TagSize];
            try
            {
                using AesGcm gcm = new AesGcm(kek, TagSize);
                gcm.Encrypt(nonce, contentKey, ciphertext, tag, ContentKeyWrapAad);
                return new PoolContentKeyWrap
                {
                    Algorithm = PoolProtection.AesGcmAlgorithm,
                    Kdf = PoolProtection.HkdfKdf,
                    Salt = Convert.ToBase64String(salt),
                    Nonce = Convert.ToBase64String(nonce),
                    Ciphertext = Convert.ToBase64String(ciphertext),
                    Tag = Convert.ToBase64String(tag)
                };
            }
            finally
            {
                CryptographicOperations.ZeroMemory(kek);
                CryptographicOperations.ZeroMemory(salt);
            }
        }

        public static bool TryUnwrapContentKey(
            byte[] privateKeyPkcs8, PoolContentKeyWrap? wrap, out byte[] contentKey, out string detail)
        {
            contentKey = Array.Empty<byte>();
            detail = "";
            if (wrap == null)
            {
                detail = "缺少内容密钥包装";
                return false;
            }

            if (!string.Equals(wrap.Algorithm, PoolProtection.AesGcmAlgorithm, StringComparison.Ordinal)
                || !string.Equals(wrap.Kdf, PoolProtection.HkdfKdf, StringComparison.Ordinal))
            {
                detail = "内容密钥包装算法不受支持";
                return false;
            }

            if (!TryDecodeBase64(wrap.Salt, SaltSize, out byte[] salt)
                || !TryDecodeBase64(wrap.Nonce, NonceSize, out byte[] nonce)
                || !TryDecodeBase64(wrap.Tag, TagSize, out byte[] tag)
                || !TryDecodeBase64(wrap.Ciphertext, ContentKeySize, out byte[] ciphertext))
            {
                detail = "内容密钥包装数据无效";
                return false;
            }

            byte[] kek = DeriveKeyWrapKey(privateKeyPkcs8, salt);
            byte[] plain = new byte[ContentKeySize];
            try
            {
                using AesGcm gcm = new AesGcm(kek, TagSize);
                gcm.Decrypt(nonce, ciphertext, tag, plain, ContentKeyWrapAad);
                contentKey = plain;
                plain = Array.Empty<byte>();
                return true;
            }
            catch
            {
                detail = "内容密钥无法解开";
                return false;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(kek);
                CryptographicOperations.ZeroMemory(plain);
            }
        }

        public static bool ValidateKeyWrap(PoolContentKeyWrap? wrap, out string detail)
        {
            detail = "";
            if (wrap == null)
            {
                detail = "缺少内容密钥包装";
                return false;
            }
            if (!string.Equals(wrap.Algorithm, PoolProtection.AesGcmAlgorithm, StringComparison.Ordinal)
                || !string.Equals(wrap.Kdf, PoolProtection.HkdfKdf, StringComparison.Ordinal))
            {
                detail = "内容密钥包装算法不受支持";
                return false;
            }
            if (!TryDecodeBase64(wrap.Salt, SaltSize, out _)
                || !TryDecodeBase64(wrap.Nonce, NonceSize, out _)
                || !TryDecodeBase64(wrap.Tag, TagSize, out _)
                || !TryDecodeBase64(wrap.Ciphertext, ContentKeySize, out _))
            {
                detail = "内容密钥包装数据无效";
                return false;
            }
            return true;
        }

        public static bool ValidateDataCipher(PoolContentCipher? cipher, out string detail)
        {
            detail = "";
            if (cipher == null)
            {
                detail = "名单密文为空";
                return false;
            }
            if (!string.Equals(cipher.Algorithm, PoolProtection.AesGcmAlgorithm, StringComparison.Ordinal))
            {
                detail = "名单密文算法不受支持";
                return false;
            }
            if (!TryDecodeBase64(cipher.Nonce, NonceSize, out _)
                || !TryDecodeBase64(cipher.Tag, TagSize, out _))
            {
                detail = "名单密文数据无效";
                return false;
            }
            if (!string.IsNullOrEmpty(cipher.Ciphertext)
                && !TryDecodeBase64(cipher.Ciphertext, 0, out _))
            {
                detail = "名单密文数据无效";
                return false;
            }
            return true;
        }

        public static string GetKeyWrapId(PoolContentKeyWrap? wrap)
        {
            if (wrap == null) return "";
            string text = string.Join("\u001f",
                wrap.Algorithm ?? "", wrap.Kdf ?? "", wrap.Salt ?? "",
                wrap.Nonce ?? "", wrap.Ciphertext ?? "", wrap.Tag ?? "");
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
        }

        public static PoolContentCipher EncryptData(byte[] contentKey, string poolId, string data)
        {
            if (contentKey == null || contentKey.Length != ContentKeySize)
                throw new ArgumentException("内容密钥长度无效", nameof(contentKey));
            string plainText = data ?? "";
            byte[] plain = Encoding.UTF8.GetBytes(plainText);
            byte[] dataKey = DeriveDataKey(contentKey, poolId ?? "");
            byte[] nonce = RandomNumberGenerator.GetBytes(NonceSize);
            byte[] ciphertext = new byte[plain.Length];
            byte[] tag = new byte[TagSize];
            try
            {
                using AesGcm gcm = new AesGcm(dataKey, TagSize);
                gcm.Encrypt(nonce, plain, ciphertext, tag, BuildDataAad(poolId ?? ""));
                return new PoolContentCipher
                {
                    Algorithm = PoolProtection.AesGcmAlgorithm,
                    Nonce = Convert.ToBase64String(nonce),
                    Ciphertext = Convert.ToBase64String(ciphertext),
                    Tag = Convert.ToBase64String(tag)
                };
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plain);
                CryptographicOperations.ZeroMemory(dataKey);
            }
        }

        public static bool TryDecryptData(
            byte[] contentKey, string poolId, PoolContentCipher? cipher, out string data, out string detail)
        {
            data = "";
            detail = "";
            if (contentKey == null || contentKey.Length != ContentKeySize)
            {
                detail = "内容密钥无效";
                return false;
            }
            if (cipher == null
                || !string.Equals(cipher.Algorithm, PoolProtection.AesGcmAlgorithm, StringComparison.Ordinal))
            {
                detail = "名单密文格式无效";
                return false;
            }

            if (!TryDecodeBase64(cipher.Nonce, NonceSize, out byte[] nonce)
                || !TryDecodeBase64(cipher.Tag, TagSize, out byte[] tag))
            {
                detail = "名单密文数据无效";
                return false;
            }

            byte[] ciphertext;
            if (string.IsNullOrEmpty(cipher.Ciphertext))
            {
                ciphertext = Array.Empty<byte>();
            }
            else if (!TryDecodeBase64(cipher.Ciphertext, -1, out ciphertext))
            {
                detail = "名单密文数据无效";
                return false;
            }

            byte[] dataKey = DeriveDataKey(contentKey, poolId ?? "");
            byte[] plain = new byte[ciphertext.Length];
            try
            {
                using AesGcm gcm = new AesGcm(dataKey, TagSize);
                gcm.Decrypt(nonce, ciphertext, tag, plain, BuildDataAad(poolId ?? ""));
                data = Encoding.UTF8.GetString(plain);
                return true;
            }
            catch
            {
                detail = "名单密文无法解开";
                return false;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plain);
                CryptographicOperations.ZeroMemory(dataKey);
            }
        }

        public static bool HasFileMagic(string path)
        {
            try
            {
                if (!File.Exists(path)) return false;
                using FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                if (fs.Length < FileMagic.Length) return false;
                byte[] magic = new byte[FileMagic.Length];
                int read = fs.Read(magic, 0, magic.Length);
                return read == magic.Length && magic.AsSpan().SequenceEqual(FileMagic);
            }
            catch { return false; }
        }

        public static bool HasFileMagic(byte[] data)
        {
            return data != null && data.Length >= FileMagic.Length
                && data.AsSpan(0, FileMagic.Length).SequenceEqual(FileMagic);
        }

        public static byte[] EncryptBytes(
            byte[] plainBytes, byte[] contentKey, string poolId, string relativePath)
        {
            using MemoryStream source = new MemoryStream(plainBytes ?? Array.Empty<byte>(), writable: false);
            using MemoryStream target = new MemoryStream();
            EncryptStream(source, plainBytes?.LongLength ?? 0, target, contentKey, poolId, relativePath);
            return target.ToArray();
        }

        public static bool TryDecryptBytes(
            byte[] encrypted, byte[] contentKey, string poolId, string relativePath,
            out byte[] plainBytes, out string detail)
        {
            plainBytes = Array.Empty<byte>();
            detail = "";
            try
            {
                if (encrypted == null)
                {
                    detail = "密文为空";
                    return false;
                }
                using MemoryStream source = new MemoryStream(encrypted, writable: false);
                using MemoryStream target = new MemoryStream();
                DecryptStream(source, target, contentKey, poolId, relativePath);
                plainBytes = target.ToArray();
                return true;
            }
            catch (Exception ex)
            {
                detail = "内容解密失败：" + ex.Message;
                return false;
            }
        }

        public static bool TryEncryptFile(
            string sourcePath, string targetPath, byte[] contentKey, string poolId,
            string relativePath, out long writtenLength, out string detail)
        {
            writtenLength = 0;
            detail = "";
            try
            {
                if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
                {
                    detail = "加密源文件不存在";
                    return false;
                }
                if (string.IsNullOrWhiteSpace(targetPath))
                {
                    detail = "加密目标路径为空";
                    return false;
                }

                string? parent = Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrEmpty(parent) && !Directory.Exists(parent))
                    Directory.CreateDirectory(parent);

                string temp = CreateTempPath(targetPath);
                try
                {
                    using (FileStream source = new FileStream(
                        sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (FileStream target = new FileStream(
                        temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        EncryptStream(source, source.Length, target, contentKey, poolId, relativePath);
                        target.Flush(true);
                        writtenLength = target.Length;
                    }

                    MoveOverwrite(temp, targetPath);
                    return true;
                }
                catch
                {
                    TryDelete(temp);
                    throw;
                }
            }
            catch (Exception ex)
            {
                detail = "内容加密失败：" + ex.Message;
                return false;
            }
        }

        public static bool TryDecryptFile(
            string sourcePath, string targetPath, byte[] contentKey, string poolId,
            string relativePath, out long writtenLength, out string detail)
        {
            writtenLength = 0;
            detail = "";
            try
            {
                if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
                {
                    detail = "解密源文件不存在";
                    return false;
                }
                if (string.IsNullOrWhiteSpace(targetPath))
                {
                    detail = "解密目标路径为空";
                    return false;
                }

                string? parent = Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrEmpty(parent) && !Directory.Exists(parent))
                    Directory.CreateDirectory(parent);

                string temp = CreateTempPath(targetPath);
                try
                {
                    using (FileStream source = new FileStream(
                        sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (FileStream target = new FileStream(
                        temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        DecryptStream(source, target, contentKey, poolId, relativePath);
                        target.Flush(true);
                        writtenLength = target.Length;
                    }

                    MoveOverwrite(temp, targetPath);
                    return true;
                }
                catch
                {
                    TryDelete(temp);
                    throw;
                }
            }
            catch (Exception ex)
            {
                detail = "内容解密失败：" + ex.Message;
                return false;
            }
        }

        private static void EncryptStream(
            Stream source, long plainLength, Stream target, byte[] contentKey,
            string poolId, string relativePath)
        {
            if (contentKey == null || contentKey.Length != ContentKeySize)
                throw new ArgumentException("内容密钥长度无效", nameof(contentKey));
            if (plainLength < 0) throw new ArgumentException("明文长度无效", nameof(plainLength));

            long chunkCount = plainLength == 0
                ? 1
                : (plainLength + ChunkSize - 1) / ChunkSize;
            if (chunkCount > uint.MaxValue)
                throw new InvalidOperationException("文件过大，无法分块加密");

            byte[] header = new byte[HeaderSize];
            FileMagic.CopyTo(header, 0);
            header[6] = FileFormatVersion;
            header[7] = 0;
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8, 4), ChunkSize);
            BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(12, 8), plainLength);
            RandomNumberGenerator.Fill(header.AsSpan(20, 12));

            byte[] fileKey = DeriveFileKey(contentKey, poolId, relativePath);
            byte[] aadBase = BuildFileAad(header, poolId, relativePath);
            byte[] nonce = new byte[NonceSize];
            byte[] chunk = new byte[ChunkSize];
            byte[] cipher = new byte[ChunkSize];
            byte[] tag = new byte[TagSize];
            try
            {
                target.Write(header, 0, header.Length);
                using AesGcm gcm = new AesGcm(fileKey, TagSize);
                long remaining = plainLength;
                uint chunkIndex = 0;
                do
                {
                    int count = remaining <= 0 ? 0 : (int)Math.Min((long)ChunkSize, remaining);
                    if (count > 0)
                    {
                        ReadExactly(source, chunk, count);
                        remaining -= count;
                    }

                    BuildChunkNonce(header, nonce, chunkIndex);
                    SetChunkIndex(aadBase, chunkIndex);
                    Span<byte> cipherSpan = count == 0 ? Span<byte>.Empty : cipher.AsSpan(0, count);
                    gcm.Encrypt(nonce, chunk.AsSpan(0, count), cipherSpan, tag, aadBase);
                    if (count > 0) target.Write(cipher, 0, count);
                    target.Write(tag, 0, tag.Length);
                    chunkIndex++;
                } while (remaining > 0);

                if (source.CanSeek && source.Position != source.Length)
                    throw new InvalidDataException("加密源文件在读取期间发生变化");
            }
            finally
            {
                CryptographicOperations.ZeroMemory(fileKey);
                CryptographicOperations.ZeroMemory(aadBase);
                CryptographicOperations.ZeroMemory(nonce);
                CryptographicOperations.ZeroMemory(chunk);
                CryptographicOperations.ZeroMemory(cipher);
                CryptographicOperations.ZeroMemory(tag);
            }
        }

        private static void DecryptStream(
            Stream source, Stream target, byte[] contentKey, string poolId, string relativePath)
        {
            if (contentKey == null || contentKey.Length != ContentKeySize)
                throw new ArgumentException("内容密钥长度无效", nameof(contentKey));

            byte[] header = new byte[HeaderSize];
            ReadExactly(source, header, HeaderSize);
            if (!header.AsSpan(0, FileMagic.Length).SequenceEqual(FileMagic))
                throw new InvalidDataException("不是受保护内容文件");
            if (header[6] != FileFormatVersion || header[7] != 0)
                throw new InvalidDataException("受保护内容文件版本不受支持");

            int chunkSize = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(8, 4));
            long plainLength = BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(12, 8));
            if (chunkSize <= 0 || chunkSize > MaxChunkSize || plainLength < 0)
                throw new InvalidDataException("受保护内容文件头无效");

            long chunkCount = plainLength == 0
                ? 1
                : (plainLength + chunkSize - 1) / chunkSize;
            if (chunkCount > uint.MaxValue)
                throw new InvalidDataException("受保护内容文件分块数无效");

            long expectedLength = HeaderSize + plainLength + chunkCount * TagSize;
            var sourceLength = TryGetLength(source);
            if (sourceLength.HasValue && sourceLength.Value != expectedLength)
                throw new InvalidDataException("受保护内容文件长度无效");

            byte[] fileKey = DeriveFileKey(contentKey, poolId, relativePath);
            byte[] aadBase = BuildFileAad(header, poolId, relativePath);
            byte[] nonce = new byte[NonceSize];
            byte[] cipher = new byte[chunkSize];
            byte[] tag = new byte[TagSize];
            byte[] plain = new byte[chunkSize];
            try
            {
                using AesGcm gcm = new AesGcm(fileKey, TagSize);
                long remaining = plainLength;
                uint chunkIndex = 0;
                do
                {
                    int count = (int)Math.Min((long)chunkSize, remaining);
                    if (count > 0) ReadExactly(source, cipher, count);
                    ReadExactly(source, tag, TagSize);
                    BuildChunkNonce(header, nonce, chunkIndex);
                    SetChunkIndex(aadBase, chunkIndex);
                    gcm.Decrypt(
                        nonce,
                        count == 0 ? ReadOnlySpan<byte>.Empty : cipher.AsSpan(0, count),
                        tag,
                        count == 0 ? Span<byte>.Empty : plain.AsSpan(0, count),
                        aadBase);
                    if (count > 0)
                    {
                        target.Write(plain, 0, count);
                        remaining -= count;
                    }
                    chunkIndex++;
                } while (remaining > 0);

                if (source.CanSeek && source.Position != source.Length)
                    throw new InvalidDataException("受保护内容文件包含多余数据");
            }
            finally
            {
                CryptographicOperations.ZeroMemory(fileKey);
                CryptographicOperations.ZeroMemory(aadBase);
                CryptographicOperations.ZeroMemory(nonce);
                CryptographicOperations.ZeroMemory(cipher);
                CryptographicOperations.ZeroMemory(tag);
                CryptographicOperations.ZeroMemory(plain);
            }
        }

        private static byte[] DeriveKeyWrapKey(byte[] privateKeyPkcs8, byte[] salt)
        {
            return HKDF.DeriveKey(
                HashAlgorithmName.SHA256, privateKeyPkcs8, ContentKeySize, salt, ContentKeyKdfInfo);
        }

        private static byte[] DeriveDataKey(byte[] contentKey, string poolId)
        {
            return HKDF.DeriveKey(
                HashAlgorithmName.SHA256, contentKey, ContentKeySize,
                Encoding.UTF8.GetBytes(poolId ?? ""), DataKeyInfo);
        }

        private static byte[] DeriveFileKey(byte[] contentKey, string poolId, string relativePath)
        {
            string normalized = NormalizeRelativePath(relativePath);
            byte[] info = new byte[FileKeyInfoPrefix.Length + Encoding.UTF8.GetByteCount(normalized)];
            FileKeyInfoPrefix.CopyTo(info, 0);
            Encoding.UTF8.GetBytes(normalized, 0, normalized.Length, info, FileKeyInfoPrefix.Length);
            return HKDF.DeriveKey(
                HashAlgorithmName.SHA256, contentKey, ContentKeySize,
                Encoding.UTF8.GetBytes(poolId ?? ""), info);
        }

        private static byte[] BuildDataAad(string poolId)
        {
            byte[] pool = Encoding.UTF8.GetBytes(poolId ?? "");
            byte[] aad = new byte[DataAadPrefix.Length + 1 + pool.Length];
            DataAadPrefix.CopyTo(aad, 0);
            aad[DataAadPrefix.Length] = 0;
            pool.CopyTo(aad, DataAadPrefix.Length + 1);
            return aad;
        }

        private static byte[] BuildFileAad(byte[] header, string poolId, string relativePath)
        {
            byte[] pool = Encoding.UTF8.GetBytes(poolId ?? "");
            string normalized = NormalizeRelativePath(relativePath);
            byte[] path = Encoding.UTF8.GetBytes(normalized);
            byte[] aad = new byte[header.Length + pool.Length + 1 + path.Length + 1 + 4];
            header.CopyTo(aad, 0);
            int offset = header.Length;
            pool.CopyTo(aad, offset);
            offset += pool.Length;
            aad[offset++] = 0;
            path.CopyTo(aad, offset);
            offset += path.Length;
            aad[offset] = 0;
            return aad;
        }

        private static void BuildChunkNonce(byte[] header, byte[] nonce, uint chunkIndex)
        {
            Buffer.BlockCopy(header, 20, nonce, 0, NonceSize);
            uint value = BinaryPrimitives.ReadUInt32LittleEndian(nonce.AsSpan(NonceSize - 4, 4)) ^ chunkIndex;
            BinaryPrimitives.WriteUInt32LittleEndian(nonce.AsSpan(NonceSize - 4, 4), value);
        }

        private static void SetChunkIndex(byte[] aad, uint chunkIndex)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(aad.AsSpan(aad.Length - 4, 4), chunkIndex);
        }

        private static void ReadExactly(Stream source, byte[] buffer, int count)
        {
            int read = 0;
            while (read < count)
            {
                int n = source.Read(buffer, read, count - read);
                if (n <= 0) throw new EndOfStreamException("受保护内容文件不完整");
                read += n;
            }
        }

        private static long? TryGetLength(Stream stream)
        {
            try { return stream.CanSeek ? stream.Length : null; }
            catch { return null; }
        }

        private static string NormalizeRelativePath(string? relativePath)
        {
            string path = (relativePath ?? "").Replace('\\', '/').TrimStart('/');
            return path.ToLowerInvariant();
        }

        private static string CreateTempPath(string targetPath)
        {
            string? parent = Path.GetDirectoryName(targetPath);
            if (string.IsNullOrEmpty(parent)) parent = ".";
            return Path.Combine(parent, ".rsenc-" + Guid.NewGuid().ToString("N") + ".tmp");
        }

        private static void MoveOverwrite(string temp, string targetPath)
        {
            try
            {
                if (File.Exists(targetPath))
                {
                    try { File.Replace(temp, targetPath, null); return; }
                    catch { File.Move(temp, targetPath, true); return; }
                }
                File.Move(temp, targetPath);
            }
            catch
            {
                TryDelete(temp);
                throw;
            }
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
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
    }
}
