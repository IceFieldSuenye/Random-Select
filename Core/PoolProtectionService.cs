using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Windows;
using Microsoft.Win32;

namespace RandomDrawer
{
    public sealed class PoolWriteAccessResult
    {
        public bool Allowed { get; set; }
        public bool Canceled { get; set; }
        public bool WasMigrated { get; set; }
        public PoolProtectionState State { get; set; }
        public PoolWriteAccess? Access { get; set; }
        public string Error { get; set; } = "";
    }

    public sealed class NewProtectionPromptResult
    {
        public string Password { get; set; } = "";
        public string RecoveryPath { get; set; } = "";
    }

    /// <summary>
    /// 保护卡池的高层操作与交互入口。
    ///
    /// 所有受保护写入都先取得 PoolWriteAccess（由密码解开私钥）；读取和抽取仍然无密码。
    /// 交互入口带内部测试注入点，便于冒烟测试绕过模态对话框。
    /// </summary>
    public static class PoolProtectionService
    {
        // 以下字段仅供冒烟测试注入；生产流程全部走真实对话框。
        internal static Func<string, string, PoolWriteAccess?>? WriteAccessPromptOverride;
        internal static Func<string, string, PoolWriteAccess?>? ReadUnlockPromptOverride;
        internal static Func<string, string, NewProtectionPromptResult?>? NewProtectionPromptOverride;
        internal static Func<string, string, int>? RecoverySkipPromptOverride;
        internal static Func<string, string, bool>? ConfirmOverride;
        internal static Func<string?>? OpenRecoveryFileOverride;
        internal static Func<string, string?>? SetPasswordPromptOverride;

        /// <summary>读取保护容器并校验完整受保护文件清单。失败时返回错误类型。</summary>
        public static PoolProtectionError VerifyForUse(
            string poolDir, out PoolProtectionPayload payload, out string detail)
        {
            payload = null!;
            PoolProtectionError err = PoolProtection.TryReadProtected(poolDir, out payload, out detail);
            if (err != PoolProtectionError.None)
            {
                payload = null!;
                return err;
            }

            err = PoolProtectedFiles.VerifyAll(poolDir, payload, out detail);
            if (err != PoolProtectionError.None)
            {
                payload = null!;
                return err;
            }

            return PoolProtectionError.None;
        }

        /// <summary>
        /// 写凭据本身已包含签名私钥；Format 2 时再补齐内容密钥并登记到本进程会话缓存，
        /// 使之后的封面、规则与个性化读写都使用同一个内容密钥。
        /// </summary>
        private static PoolProtectionError EnsureAccessHasContentKey(
            string poolDir, PoolProtectionPayload payload, PoolWriteAccess access, out string detail)
        {
            detail = "";
            if (payload.Format == PoolProtection.LegacyFormatVersion) return PoolProtectionError.None;
            if (access == null || access.IsDisposed)
            {
                detail = "写凭据无效";
                return PoolProtectionError.InvalidKey;
            }
            if (access.HasContentKey) return PoolProtectionError.None;

            if (!PoolContentStore.TryOpenLocalContentKey(payload, out byte[] localKey, out detail))
            {
                detail = string.IsNullOrEmpty(detail) ? "写凭据缺少内容密钥" : detail;
                return PoolProtectionError.InvalidKey;
            }
            try
            {
                access.AttachContentKey(localKey);
                return PoolProtectionError.None;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(localKey);
            }
        }

        private static PoolProtectionError CacheSessionKeyForAccess(
            PoolProtectionPayload payload, PoolWriteAccess access, byte[] contentKey, out string detail)
        {
            detail = "";
            if (payload.Format != PoolProtection.FormatVersion) return PoolProtectionError.None;
            if (contentKey == null || contentKey.Length == 0)
            {
                detail = "写凭据缺少内容密钥";
                return PoolProtectionError.InvalidKey;
            }
            if (!PoolContentStore.TryCacheSessionContentKey(payload, contentKey, out detail))
                return PoolProtectionError.ContentDecryptionFailed;
            return PoolProtectionError.None;
        }

        /// <summary>把当前写凭据的内容密钥保存为当前 Windows 用户的 DPAPI 本机密钥（失败不影响本次会话）。</summary>
        private static void RememberLocalContentKey(string poolDir, PoolWriteAccess? access)
        {
            try
            {
                if (access == null || access.IsDisposed || !access.HasContentKey) return;
                if (PoolProtection.TryReadProtected(poolDir, out PoolProtectionPayload payload, out _)
                    != PoolProtectionError.None) return;
                if (payload.Format != PoolProtection.FormatVersion) return;
                byte[]? key = access.CopyContentKey();
                if (key == null) return;
                try
                {
                    if (!PoolContentStore.TryStoreLocalContentKey(payload, key, out string detail)
                        && !string.IsNullOrEmpty(detail))
                    {
                        RuntimeLog.Warn("本机内容密钥保存失败：" + poolDir + "，" + detail);
                    }
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(key);
                }
            }
            catch { }
        }

        /// <summary>
        /// Format 1 → Format 2 升级：先准备派生缓存，再加密全部受保护文件并写入密文清单。
        /// 升级失败时把文件恢复为明文并保持原容器可读。
        /// </summary>
        private static PoolProtectionError PrepareWriteAccessForUse(
            string poolDir, PoolWriteAccess access, out string detail)
        {
            detail = "";
            PoolProtectionError err = PoolProtection.TryReadProtected(
                poolDir, out PoolProtectionPayload payload, out detail);
            if (err != PoolProtectionError.None) return err;

            if (payload.Format == PoolProtection.LegacyFormatVersion)
            {
                err = UpgradeV1ToV2(poolDir, access, null, null, out detail);
                if (err != PoolProtectionError.None) return err;
                return PoolProtectionError.None;
            }

            if (payload.Format != PoolProtection.FormatVersion)
            {
                detail = "不支持的容器版本";
                return PoolProtectionError.UnsupportedFormat;
            }

            err = EnsureAccessHasContentKey(poolDir, payload, access, out detail);
            if (err != PoolProtectionError.None) return err;

            byte[]? contentKey = access.CopyContentKey();
            if (contentKey == null)
            {
                detail = "写凭据缺少内容密钥";
                return PoolProtectionError.InvalidKey;
            }
            try
            {
                err = CacheSessionKeyForAccess(payload, access, contentKey, out detail);
                if (err != PoolProtectionError.None) return err;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(contentKey);
            }

            RememberLocalContentKey(poolDir, access);
            return PoolProtectionError.None;
        }

        private static PoolProtectionError UpgradeV1ToV2(
            string poolDir, PoolWriteAccess access, string? name, string? data, out string detail)
        {
            detail = "";
            try
            {
                if (access == null || access.IsDisposed)
                {
                    detail = "写凭据无效";
                    return PoolProtectionError.InvalidKey;
                }

                PoolProtectionError err = PoolProtection.TryReadProtected(
                    poolDir, out PoolProtectionPayload payload, out detail);
                if (err != PoolProtectionError.None) return err;

                if (payload.Format == PoolProtection.FormatVersion)
                {
                    return EnsureAccessHasContentKey(poolDir, payload, access, out detail);
                }
                if (payload.Format != PoolProtection.LegacyFormatVersion)
                {
                    detail = "不支持的容器版本";
                    return PoolProtectionError.UnsupportedFormat;
                }
                if (!string.Equals(payload.PoolId, access.PoolId, StringComparison.Ordinal)
                    || !string.Equals(payload.PublicKey, access.PublicKey, StringComparison.Ordinal))
                {
                    detail = "写凭据与卡池不匹配";
                    return PoolProtectionError.InvalidKey;
                }

                byte[] contentKey = PoolContentCrypto.GenerateContentKey();
                List<string> sealedFiles = new List<string>();
                try
                {
                    PoolCover.PrepareProtectedCaches(poolDir);
                    List<string> protectedPaths = PoolProtectedFiles.EnumerateCurrentProtectedPaths(poolDir);
                    err = PoolProtectedFiles.SealFilesForEncryption(
                        poolDir, protectedPaths, payload.PoolId, contentKey,
                        out sealedFiles, out detail);
                    if (err != PoolProtectionError.None) return err;

                    err = PoolProtectedFiles.TryCollectFilesForSigning(
                        poolDir, protectedPaths, out List<PoolProtectedFile> files, out detail);
                    if (err != PoolProtectionError.None)
                    {
                        PoolProtectedFiles.UnsealFilesForEncryption(
                            poolDir, sealedFiles, payload.PoolId, contentKey, out _);
                        return err;
                    }

                    err = PoolProtection.UpgradeToEncrypted(
                        poolDir, access, name, data, files, contentKey, out detail);
                    if (err != PoolProtectionError.None)
                    {
                        PoolProtectedFiles.UnsealFilesForEncryption(
                            poolDir, sealedFiles, payload.PoolId, contentKey, out _);
                        return err;
                    }

                    if (PoolProtection.TryReadProtected(poolDir, out PoolProtectionPayload upgraded, out _)
                        == PoolProtectionError.None)
                    {
                        PoolContentStore.TryCacheSessionContentKey(upgraded, contentKey, out _);
                    }
                    RememberLocalContentKey(poolDir, access);
                    if (PoolContentStore.EncryptLegacyBackupFiles(
                        poolDir, payload.PoolId, contentKey, out string backupDetail)
                        != PoolProtectionError.None)
                    {
                        RuntimeLog.Warn("旧格式备份加密失败：" + poolDir + "，" + backupDetail);
                    }
                    return PoolProtectionError.None;
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(contentKey);
                }
            }
            catch (Exception ex)
            {
                detail = ex.Message;
                return PoolProtectionError.IoError;
            }
        }

        /// <summary>
        /// 在受保护文件已被授权修改后，重新收集清单并签名。
        /// name/data 传 null 表示保留容器内原值；标题或名单改动时传入新值。
        /// </summary>
        public static PoolProtectionError ResignAfterProtectedEdit(
            string poolDir, PoolWriteAccess access,
            string? name, string? data, out string detail)
        {
            detail = "";
            try
            {
                if (access == null || access.IsDisposed)
                {
                    detail = "写凭据无效";
                    return PoolProtectionError.InvalidKey;
                }

                PoolProtectionError err = PoolProtection.TryReadProtected(
                    poolDir, out PoolProtectionPayload payload, out detail);
                if (err != PoolProtectionError.None) return err;

                if (payload.Format == PoolProtection.LegacyFormatVersion)
                    return UpgradeV1ToV2(poolDir, access, name, data, out detail);

                if (payload.Format != PoolProtection.FormatVersion)
                {
                    detail = "不支持的容器版本";
                    return PoolProtectionError.UnsupportedFormat;
                }

                err = EnsureAccessHasContentKey(poolDir, payload, access, out detail);
                if (err != PoolProtectionError.None) return err;

                byte[]? contentKey = access.CopyContentKey();
                if (contentKey == null)
                {
                    detail = "写凭据缺少内容密钥";
                    return PoolProtectionError.InvalidKey;
                }

                try
                {
                    PoolContentStore.TryCacheSessionContentKey(payload, contentKey, out _);
                    PoolCover.PrepareProtectedCaches(poolDir);

                    // 正常写入应已以密文落盘；这里只兜底密封被页面遗漏的明文受保护文件。
                    List<string> protectedPaths = PoolProtectedFiles.EnumerateCurrentProtectedPaths(poolDir);
                    err = PoolProtectedFiles.SealFilesForEncryption(
                        poolDir, protectedPaths, payload.PoolId, contentKey, out _, out detail);
                    if (err != PoolProtectionError.None) return err;

                    err = PoolProtectedFiles.TryCollectFilesForSigning(
                        poolDir, protectedPaths, out List<PoolProtectedFile> files, out detail);
                    if (err != PoolProtectionError.None) return err;

                    err = PoolProtection.UpdateProtected(
                        poolDir, access, name, data, files, null, out detail);
                    if (err == PoolProtectionError.None)
                        RememberLocalContentKey(poolDir, access);
                    return err;
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(contentKey);
                }
            }
            catch (Exception ex)
            {
                detail = ex.Message;
                return PoolProtectionError.IoError;
            }
        }

        /// <summary>
        /// 为当前未保护卡池启用保护。调用方已为用户选定的新密码和恢复文件取得路径。
        /// 旧 data.txt / data.zip / secret_qa.lock 会在成功前移到 .legacy.bak；失败会恢复原名。
        /// </summary>
        public static PoolProtectionError CreateProtectionForUnprotected(
            string poolDir, string name, string data, string password, string? recoveryPath,
            out PoolWriteAccess access, out string detail)
        {
            access = null!;
            detail = "";
            PoolProtectionInfo info = PoolProtection.Inspect(poolDir);
            if (info.State != PoolProtectionState.None)
            {
                detail = "只有未受保护的卡池才能直接启用保护";
                return PoolProtectionError.InvalidEnvelope;
            }

            var moved = new List<MovedFile>();
            List<string>? sealedFiles = null;
            string poolId = Guid.NewGuid().ToString("N");
            byte[] contentKey = PoolContentCrypto.GenerateContentKey();
            try
            {
                PoolCover.PrepareProtectedCaches(poolDir);
                List<string> protectedPaths = PoolProtectedFiles.EnumerateCurrentProtectedPaths(poolDir);

                PoolProtectionError err = PoolProtectedFiles.SealFilesForEncryption(
                    poolDir, protectedPaths, poolId, contentKey, out List<string> sealedList, out detail);
                if (err != PoolProtectionError.None) return err;
                sealedFiles = sealedList;

                err = PoolProtectedFiles.TryCollectFilesForSigning(
                    poolDir, protectedPaths, out List<PoolProtectedFile> files, out detail);
                if (err != PoolProtectionError.None)
                {
                    PoolProtectedFiles.UnsealFilesForEncryption(
                        poolDir, sealedFiles, poolId, contentKey, out _);
                    return err;
                }

                err = MoveLegacyArtifactsToBackup(poolDir, includeDataLock: false, moved, out detail);
                if (err != PoolProtectionError.None)
                {
                    PoolProtectedFiles.UnsealFilesForEncryption(
                        poolDir, sealedFiles, poolId, contentKey, out _);
                    return err;
                }

                err = PoolProtection.CreateProtectedEncrypted(
                    poolDir, name, data, files, password, recoveryPath, poolId, contentKey,
                    out access, out detail);
                if (err != PoolProtectionError.None)
                {
                    RestoreMovedFiles(moved, out _, out _);
                    if (sealedFiles != null)
                    {
                        PoolProtectedFiles.UnsealFilesForEncryption(
                            poolDir, sealedFiles, poolId, contentKey, out _);
                    }
                    return err;
                }

                RememberLocalContentKey(poolDir, access);
                if (PoolContentStore.EncryptLegacyBackupFiles(
                    poolDir, poolId, contentKey, out string backupDetail)
                    != PoolProtectionError.None)
                {
                    RuntimeLog.Warn("旧格式备份加密失败：" + poolDir + "，" + backupDetail);
                }
                return PoolProtectionError.None;
            }
            catch (Exception ex)
            {
                RestoreMovedFiles(moved, out _, out _);
                if (sealedFiles != null)
                {
                    try
                    {
                        PoolProtectedFiles.UnsealFilesForEncryption(
                            poolDir, sealedFiles, poolId, contentKey, out _);
                    }
                    catch { }
                }
                detail = ex.Message;
                return PoolProtectionError.IoError;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(contentKey);
            }
        }

        /// <summary>
        /// 旧固定密钥格式强制迁移。旧密码哈希存在时必须给出正确旧密码；哈希不存在时只有
        /// allowUnverifiedOldHash 为 true（用户明确确认后）才允许重新设置保护。
        /// </summary>
        public static PoolProtectionError MigrateLegacyPool(
            string poolDir, string oldPassword, string newPassword, string? recoveryPath,
            bool allowUnverifiedOldHash,
            out PoolWriteAccess access, out string detail)
        {
            access = null!;
            detail = "";
            string normalized = NormalizeDir(poolDir);
            string folderName = Path.GetFileName(normalized);
            PoolProtectionInfo info = PoolProtection.Inspect(poolDir);
            if (info.State != PoolProtectionState.Legacy)
            {
                detail = "卡池不是旧版受保护格式";
                return PoolProtectionError.UnsupportedFormat;
            }

            bool hasOldHash = CryptoUtils.HasPasswordHash(folderName);
            if (hasOldHash)
            {
                if (string.IsNullOrEmpty(oldPassword) || !CryptoUtils.VerifyPassword(folderName, oldPassword))
                {
                    detail = "旧密码验证失败";
                    return PoolProtectionError.WrongPassword;
                }
            }
            else if (!allowUnverifiedOldHash)
            {
                detail = "本机没有旧密码记录，需要明确确认后才能重新设置保护";
                return PoolProtectionError.WrongPassword;
            }

            string legacyData = "";
            try { legacyData = PoolArchive.ReadDataTxtFromArchive(poolDir); } catch { }
            if (string.IsNullOrEmpty(legacyData))
            {
                detail = "无法读取旧版卡池名单";
                return PoolProtectionError.InvalidEnvelope;
            }

            var moved = new List<MovedFile>();
            List<string>? sealedFiles = null;
            string poolId = Guid.NewGuid().ToString("N");
            byte[] contentKey = PoolContentCrypto.GenerateContentKey();
            try
            {
                PoolCover.PrepareProtectedCaches(poolDir);
                List<string> protectedPaths = PoolProtectedFiles.EnumerateCurrentProtectedPaths(poolDir);

                PoolProtectionError err = PoolProtectedFiles.SealFilesForEncryption(
                    poolDir, protectedPaths, poolId, contentKey, out List<string> sealedList, out detail);
                if (err != PoolProtectionError.None) return err;
                sealedFiles = sealedList;

                err = PoolProtectedFiles.TryCollectFilesForSigning(
                    poolDir, protectedPaths, out List<PoolProtectedFile> files, out detail);
                if (err != PoolProtectionError.None)
                {
                    PoolProtectedFiles.UnsealFilesForEncryption(
                        poolDir, sealedFiles, poolId, contentKey, out _);
                    return err;
                }

                // 旧 data.lock 也一并保留为 .legacy.bak；如果创建新容器失败则恢复原名。
                err = MoveLegacyArtifactsToBackup(poolDir, includeDataLock: true, moved, out detail);
                if (err != PoolProtectionError.None)
                {
                    PoolProtectedFiles.UnsealFilesForEncryption(
                        poolDir, sealedFiles, poolId, contentKey, out _);
                    return err;
                }

                err = PoolProtection.CreateProtectedEncrypted(
                    poolDir, info.Name, legacyData, files, newPassword, recoveryPath, poolId, contentKey,
                    out access, out detail);
                if (err != PoolProtectionError.None)
                {
                    RestoreMovedFiles(moved, out _, out _);
                    if (sealedFiles != null)
                    {
                        PoolProtectedFiles.UnsealFilesForEncryption(
                            poolDir, sealedFiles, poolId, contentKey, out _);
                    }
                    return err;
                }

                try { CryptoUtils.DeletePasswordHash(folderName); } catch { }
                RememberLocalContentKey(poolDir, access);
                if (PoolContentStore.EncryptLegacyBackupFiles(
                    poolDir, poolId, contentKey, out string backupDetail)
                    != PoolProtectionError.None)
                {
                    RuntimeLog.Warn("旧格式备份加密失败：" + poolDir + "，" + backupDetail);
                }
                return PoolProtectionError.None;
            }
            catch (Exception ex)
            {
                RestoreMovedFiles(moved, out _, out _);
                if (sealedFiles != null)
                {
                    try
                    {
                        PoolProtectedFiles.UnsealFilesForEncryption(
                            poolDir, sealedFiles, poolId, contentKey, out _);
                    }
                    catch { }
                }
                detail = ex.Message;
                return PoolProtectionError.IoError;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(contentKey);
            }
        }

        /// <summary>
        /// 解除保护：把名单写回 data.txt，旧签名容器改名为 .legacy.bak。
        /// 需要有效的写凭据；文件清单必须首先通过校验。
        /// </summary>
        public static PoolProtectionError UnprotectPool(
            string poolDir, PoolWriteAccess access, string data, out string detail)
        {
            detail = "";
            // 解除保护不再要求当前文件与旧清单逐字节一致：调用方已在进入编辑前验过密并校验过清单，
            // 页面内的改动属于授权修改；这里只验容器签名并确认写凭据属于该保护身份。
            PoolProtectionError err = PoolProtection.TryReadProtected(
                poolDir, out PoolProtectionPayload payload, out detail);
            if (err != PoolProtectionError.None) return err;

            if (access == null || access.IsDisposed
                || !string.Equals(payload.PoolId, access.PoolId, StringComparison.Ordinal)
                || !string.Equals(payload.PublicKey, access.PublicKey, StringComparison.Ordinal))
            {
                detail = "写凭据与卡池不匹配";
                return PoolProtectionError.InvalidKey;
            }

            if (payload.Format == PoolProtection.FormatVersion)
            {
                err = EnsureAccessHasContentKey(poolDir, payload, access, out detail);
                if (err != PoolProtectionError.None) return err;
            }

            string lockPath = Path.Combine(poolDir, PoolProtection.ContainerFileName);
            string txtPath = Path.Combine(poolDir, "data.txt");
            string backup = UniqueBackupPath(lockPath);
            List<string> protectedPaths = new List<string>();
            bool decryptedContent = false;
            byte[]? contentKey = null;
            bool oldTxtExisted = File.Exists(txtPath);
            byte[]? oldTxtBytes = null;
            try
            {
                if (payload.Format == PoolProtection.FormatVersion)
                {
                    contentKey = access.CopyContentKey();
                    if (contentKey == null)
                    {
                        detail = "写凭据缺少内容密钥";
                        return PoolProtectionError.InvalidKey;
                    }
                    protectedPaths = PoolProtectedFiles.EnumerateCurrentProtectedPaths(poolDir);
                    err = PoolProtectedFiles.UnsealFilesForEncryption(
                        poolDir, protectedPaths, payload.PoolId, contentKey, out detail);
                    if (err != PoolProtectionError.None) return err;
                    decryptedContent = true;
                }

                try
                {
                    if (oldTxtExisted)
                        oldTxtBytes = File.ReadAllBytes(txtPath);
                    string tmp = txtPath + ".tmp-" + Guid.NewGuid().ToString("N");
                    File.WriteAllText(tmp, data ?? "", new System.Text.UTF8Encoding(false));
                    if (File.Exists(txtPath)) File.Replace(tmp, txtPath, null);
                    else File.Move(tmp, txtPath);
                }
                catch
                {
                    RollbackUnprotectContent(poolDir, payload, protectedPaths, contentKey, decryptedContent);
                    throw;
                }

                try
                {
                    if (File.Exists(lockPath)) File.Move(lockPath, backup);
                }
                catch
                {
                    RollbackUnprotectContent(poolDir, payload, protectedPaths, contentKey, decryptedContent);
                    try
                    {
                        if (oldTxtExisted && oldTxtBytes != null)
                            File.WriteAllBytes(txtPath, oldTxtBytes);
                        else if (!oldTxtExisted && File.Exists(txtPath))
                            File.Delete(txtPath);
                    }
                    catch { }
                    throw;
                }

                if (payload.Format == PoolProtection.FormatVersion)
                {
                    if (contentKey != null && PoolContentStore.DecryptLegacyBackupFiles(
                        poolDir, payload.PoolId, contentKey, out string backupDetail)
                        != PoolProtectionError.None)
                    {
                        RuntimeLog.Warn("解除保护时旧格式备份解密失败：" + poolDir + "，" + backupDetail);
                    }
                    PoolContentStore.ForgetLocalContentKey(payload);
                }
                return PoolProtectionError.None;
            }
            catch (Exception ex)
            {
                detail = ex.Message;
                return PoolProtectionError.IoError;
            }
            finally
            {
                if (contentKey != null) CryptographicOperations.ZeroMemory(contentKey);
            }
        }

        private static void RollbackUnprotectContent(
            string poolDir, PoolProtectionPayload payload, List<string> protectedPaths,
            byte[]? contentKey, bool decryptedContent)
        {
            if (!decryptedContent || contentKey == null) return;
            try
            {
                PoolProtectedFiles.SealFilesForEncryption(
                    poolDir, protectedPaths, payload.PoolId, contentKey, out _, out _);
            }
            catch { }
        }

        /// <summary>
        /// 受保护池写入入口：需要密码（或恢复文件），返回可用写凭据；未保护池直接放行。
        /// 旧版保护池会在此完成旧密码验证并迁移到新格式。
        /// </summary>
        public static PoolWriteAccessResult RequireWriteAccess(string poolDir, string action, Window? owner = null)
        {
            var result = new PoolWriteAccessResult();
            if (string.IsNullOrWhiteSpace(poolDir))
            {
                result.Error = "卡池目录为空";
                return result;
            }

            PoolProtectionInfo info = PoolProtection.Inspect(poolDir);
            result.State = info.State;
            switch (info.State)
            {
                case PoolProtectionState.None:
                    result.Allowed = true;
                    return result;

                case PoolProtectionState.Protected:
                    return RequireProtectedAccess(poolDir, action, owner, info, result);

                case PoolProtectionState.Legacy:
                    return RequireLegacyMigration(poolDir, action, owner, info, result);

                default:
                    ShowInvalid(poolDir, owner, info);
                    result.Error = "受保护卡池损坏或被修改：" + info.Error + " " + info.Detail;
                    return result;
            }
        }

        /// <summary>
        /// 读取前的内容解锁。Format 2 且当前 Windows 用户没有本机内容密钥时，要求输入密码或使用恢复文件；
        /// 解锁后只保存内容密钥（不返还写私钥），因此本机可继续免密读取，修改仍需密码。
        /// Format 1、旧固定密钥格式与未保护卡池直接放行。
        /// </summary>
        public static PoolWriteAccessResult TryUnlockForRead(
            string poolDir, string action, Window? owner = null)
        {
            var result = new PoolWriteAccessResult();
            if (string.IsNullOrWhiteSpace(poolDir))
            {
                result.Error = "卡池目录为空";
                return result;
            }

            PoolProtectionInfo info = PoolProtection.Inspect(poolDir);
            result.State = info.State;
            if (info.State == PoolProtectionState.None || info.State == PoolProtectionState.Legacy)
            {
                result.Allowed = true;
                return result;
            }
            if (info.State == PoolProtectionState.Invalid)
            {
                ShowInvalid(poolDir, owner, info);
                result.Error = "受保护卡池损坏或被修改：" + info.Error + " " + info.Detail;
                return result;
            }

            PoolProtectionError verifyError = VerifyForUse(
                poolDir, out PoolProtectionPayload payload, out string verifyDetail);
            if (verifyError != PoolProtectionError.None)
            {
                ShowInvalid(poolDir, owner, new PoolProtectionInfo
                {
                    State = PoolProtectionState.Invalid,
                    Name = info.Name,
                    Error = verifyError,
                    Detail = verifyDetail
                });
                result.Error = "受保护卡池校验失败：" + verifyError + " " + verifyDetail;
                return result;
            }

            if (payload.Format == PoolProtection.LegacyFormatVersion)
            {
                result.Allowed = true;
                return result;
            }
            if (payload.Format != PoolProtection.FormatVersion)
            {
                result.Error = "不支持的容器版本";
                return result;
            }
            if (PoolContentStore.IsLocalContentAvailable(payload))
            {
                result.Allowed = true;
                return result;
            }

            Window? window = ResolveOwner(owner);
            string name = string.IsNullOrWhiteSpace(info.Name) ? Path.GetFileName(poolDir) : info.Name;
            string message = LocalizationService.Format(
                "PoolProtection.NeedPasswordFormat", action, name);

            PoolWriteAccess? readAccess = null;
            if (ReadUnlockPromptOverride != null)
            {
                readAccess = ReadUnlockPromptOverride(poolDir, action);
                if (readAccess == null)
                {
                    result.Canceled = true;
                    return result;
                }
            }
            else
            {
                var dialog = new PasswordDialog(message);
                if (window != null) dialog.Owner = window;
                bool? accepted = dialog.ShowDialog();
                if (dialog.ForgotPasswordRequested)
                {
                    string recoveryPath = SelectRecoveryFile(owner);
                    if (string.IsNullOrWhiteSpace(recoveryPath))
                    {
                        result.Canceled = true;
                        return result;
                    }

                    PoolProtectionError recError = PoolProtection.TryUnlockWithRecovery(
                        poolDir, recoveryPath, out PoolWriteAccess recoveryAccess, out string recDetail);
                    if (recError != PoolProtectionError.None)
                    {
                        ShowMessage(owner,
                            LocalizationService.Get("PoolProtection.RecoveryInvalidBody"),
                            LocalizationService.Get("PoolProtection.RecoveryInvalidTitle"),
                            MessageBoxImage.Error);
                        result.Error = "恢复读取失败：" + recError + " " + recDetail;
                        return result;
                    }
                    readAccess = recoveryAccess;
                }
                else if (accepted == true)
                {
                    PoolProtectionError unlockError = PoolProtection.TryUnlock(
                        poolDir, dialog.Password, out PoolWriteAccess passwordAccess, out string unlockDetail);
                    if (unlockError == PoolProtectionError.WrongPassword)
                    {
                        ShowMessage(owner, LocalizationService.Get("Main.Locked.PasswordError"),
                            LocalizationService.Get("Main.Common.Error"), MessageBoxImage.Error);
                        result.Error = "读取解锁失败：密码错误";
                        return result;
                    }
                    if (unlockError != PoolProtectionError.None)
                    {
                        ShowInvalid(poolDir, owner, new PoolProtectionInfo
                        {
                            State = PoolProtectionState.Invalid,
                            Name = name,
                            Error = unlockError,
                            Detail = unlockDetail
                        });
                        result.Error = "读取解锁失败：" + unlockError + " " + unlockDetail;
                        return result;
                    }
                    readAccess = passwordAccess;
                }
                else
                {
                    result.Canceled = true;
                    return result;
                }
            }

            if (readAccess == null)
            {
                result.Canceled = true;
                return result;
            }

            try
            {
                if (!string.Equals(readAccess.PoolId, payload.PoolId, StringComparison.Ordinal)
                    || !string.Equals(readAccess.PublicKey, payload.PublicKey, StringComparison.Ordinal))
                {
                    result.Error = "读取解锁凭据与卡池不匹配";
                    return result;
                }

                RememberLocalContentKey(poolDir, readAccess);
                PoolProtectionError dataError = PoolContentStore.TryReadData(
                    payload, out _, out string dataDetail);
                if (dataError != PoolProtectionError.None)
                {
                    result.Error = "读取解锁后仍无法解密内容：" + dataError + " " + dataDetail;
                    return result;
                }
                result.Allowed = true;
                return result;
            }
            finally
            {
                try { readAccess.Dispose(); } catch { }
            }
        }

        /// <summary>
        /// 交互式取得「设置密码 + 保存恢复文件」的结果。成功时才返回 true；取消返回 false。
        /// 恢复文件不能位于该卡池目录或任何已配置的卡池搜索目录内。
        /// </summary>
        public static bool TryPromptNewProtection(
            string poolDir, string poolName, Window? owner,
            out string password, out string recoveryPath, out bool canceled)
        {
            password = "";
            recoveryPath = "";
            canceled = false;

            if (NewProtectionPromptOverride != null)
            {
                NewProtectionPromptResult? testResult = NewProtectionPromptOverride(poolDir, poolName);
                if (testResult == null)
                {
                    canceled = true;
                    return false;
                }

                if (string.IsNullOrEmpty(testResult.Password))
                    return false;
                if (!string.IsNullOrWhiteSpace(testResult.RecoveryPath)
                    && IsInsideAnyCardPoolDirectory(poolDir, testResult.RecoveryPath))
                {
                    return false;
                }

                password = testResult.Password;
                recoveryPath = testResult.RecoveryPath ?? "";
                return true;
            }

            Window? window = ResolveOwner(owner);
            var pwd = new PasswordDialog(LocalizationService.Get("Password.Title.Set"), setPassword: true);
            if (window != null) pwd.Owner = window;
            if (pwd.ShowDialog() != true)
            {
                canceled = true;
                return false;
            }

            password = pwd.Password;
            string defaultName = PoolTransfer.SanitizeFolderName(poolName)
                                 + PoolProtection.RecoveryExtension;
            while (true)
            {
                var dialog = new SaveFileDialog
                {
                    Title = LocalizationService.Get("PoolProtection.RecoverySaveTitle"),
                    Filter = LocalizationService.Get("PoolProtection.RecoveryFilter"),
                    FileName = defaultName,
                    DefaultExt = PoolProtection.RecoveryExtension,
                    AddExtension = true,
                    OverwritePrompt = true
                };
                try
                {
                    string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                    if (!string.IsNullOrWhiteSpace(docs) && Directory.Exists(docs))
                        dialog.InitialDirectory = docs;
                }
                catch { }

                bool? saved = window != null ? dialog.ShowDialog(window) : dialog.ShowDialog();
                if (saved != true)
                {
                    int choice = PromptSkipRecovery(owner, poolName);
                    if (choice == 1)
                    {
                        recoveryPath = "";
                        return true;
                    }
                    if (choice < 0)
                    {
                        canceled = true;
                        password = "";
                        return false;
                    }
                    continue;
                }

                if (IsInsideAnyCardPoolDirectory(poolDir, dialog.FileName))
                {
                    ShowMessage(owner, LocalizationService.Get("PoolProtection.RecoveryInsidePool"),
                        LocalizationService.Get("PoolProtection.RecoveryTitle"),
                        MessageBoxImage.Warning);
                    continue;
                }

                recoveryPath = dialog.FileName;
                return true;
            }
        }

        // ============================================================
        // 交互流程
        // ============================================================

        private static PoolWriteAccessResult RequireProtectedAccess(
            string poolDir, string action, Window? owner, PoolProtectionInfo info,
            PoolWriteAccessResult result)
        {
            PoolProtectionError verifyError = VerifyForUse(
                poolDir, out PoolProtectionPayload payload, out string verifyDetail);
            if (verifyError != PoolProtectionError.None)
            {
                // 签名有效但清单文件被外部改动时，不允许持密码者顺手把篡改内容重新签进去。
                ShowInvalid(poolDir, owner, new PoolProtectionInfo
                {
                    State = PoolProtectionState.Invalid,
                    Name = info.Name,
                    Error = verifyError,
                    Detail = verifyDetail
                });
                result.Error = "受保护卡池校验失败：" + verifyError + " " + verifyDetail;
                return result;
            }

            if (WriteAccessPromptOverride != null)
            {
                PoolWriteAccess? testAccess = WriteAccessPromptOverride(poolDir, action);
                if (testAccess == null)
                {
                    result.Canceled = true;
                    return result;
                }

                if (!string.Equals(testAccess.PoolId, payload.PoolId, StringComparison.Ordinal)
                    || !string.Equals(testAccess.PublicKey, payload.PublicKey, StringComparison.Ordinal))
                {
                    result.Error = "测试写凭据与卡池不匹配";
                    return result;
                }

                PoolProtectionError prepareError = PrepareWriteAccessForUse(
                    poolDir, testAccess, out string prepareDetail);
                if (prepareError != PoolProtectionError.None)
                {
                    result.Error = "写凭据准备失败：" + prepareError + " " + prepareDetail;
                    return result;
                }

                result.Allowed = true;
                result.Access = testAccess;
                return result;
            }

            Window? window = ResolveOwner(owner);
            string name = string.IsNullOrWhiteSpace(info.Name) ? Path.GetFileName(poolDir) : info.Name;
            string message = LocalizationService.Format(
                "PoolProtection.NeedPasswordFormat", action, name);
            var dialog = new PasswordDialog(message);
            if (window != null) dialog.Owner = window;
            bool? accepted = dialog.ShowDialog();
            if (dialog.ForgotPasswordRequested)
                return RecoverAndContinue(poolDir, owner, result);

            if (accepted != true)
            {
                result.Canceled = true;
                return result;
            }

            PoolProtectionError unlockError = PoolProtection.TryUnlock(
                poolDir, dialog.Password, out PoolWriteAccess access, out string unlockDetail);
            if (unlockError == PoolProtectionError.None)
            {
                PoolProtectionError prepareError = PrepareWriteAccessForUse(
                    poolDir, access, out string prepareDetail);
                if (prepareError != PoolProtectionError.None)
                {
                    try { access.Dispose(); } catch { }
                    ShowInvalid(poolDir, owner, new PoolProtectionInfo
                    {
                        State = PoolProtectionState.Invalid,
                        Name = name,
                        Error = prepareError,
                        Detail = prepareDetail
                    });
                    result.Error = "写凭据准备失败：" + prepareError + " " + prepareDetail;
                    return result;
                }

                result.Allowed = true;
                result.Access = access;
                return result;
            }

            if (unlockError == PoolProtectionError.WrongPassword)
            {
                ShowMessage(owner, LocalizationService.Get("Main.Locked.PasswordError"),
                    LocalizationService.Get("Main.Common.Error"), MessageBoxImage.Error);
            }
            else
            {
                ShowInvalid(poolDir, owner, new PoolProtectionInfo
                {
                    State = PoolProtectionState.Invalid,
                    Name = name,
                    Error = unlockError,
                    Detail = unlockDetail
                });
            }
            result.Error = "解锁失败：" + unlockError + " " + unlockDetail;
            return result;
        }

        private static PoolWriteAccessResult RecoverAndContinue(
            string poolDir, Window? owner, PoolWriteAccessResult result)
        {
            string path = SelectRecoveryFile(owner);
            if (string.IsNullOrWhiteSpace(path))
            {
                result.Canceled = true;
                return result;
            }

            if (!TryPromptSetPassword(owner, out string newPassword, out bool canceled))
            {
                result.Canceled = canceled;
                return result;
            }

            PoolProtectionError err = PoolProtection.ResetPasswordWithRecovery(
                poolDir, path, newPassword, out PoolWriteAccess access, out string detail);
            if (err == PoolProtectionError.None)
            {
                PoolProtectionError prepareError = PrepareWriteAccessForUse(
                    poolDir, access, out string prepareDetail);
                if (prepareError == PoolProtectionError.None)
                {
                    result.Allowed = true;
                    result.Access = access;
                    return result;
                }
                try { access.Dispose(); } catch { }
                detail = prepareDetail;
                err = prepareError;
            }

            ShowMessage(owner,
                LocalizationService.Get("PoolProtection.RecoveryInvalidBody"),
                LocalizationService.Get("PoolProtection.RecoveryInvalidTitle"),
                MessageBoxImage.Error);
            result.Error = "恢复失败：" + err + " " + detail;
            return result;
        }

        private static PoolWriteAccessResult RequireLegacyMigration(
            string poolDir, string action, Window? owner, PoolProtectionInfo info,
            PoolWriteAccessResult result)
        {
            // 自动化测试模式下由统一注入点决定放行/取消，避免旧版迁移流程弹出模态框。
            if (WriteAccessPromptOverride != null)
            {
                PoolWriteAccess? testAccess = WriteAccessPromptOverride(poolDir, action);
                if (testAccess == null
                    || PoolProtection.Inspect(poolDir).State != PoolProtectionState.Protected)
                {
                    result.Canceled = testAccess == null;
                    return result;
                }
                result.Allowed = true;
                result.WasMigrated = true;
                result.State = PoolProtectionState.Protected;
                result.Access = testAccess;
                return result;
            }

            string normalized = NormalizeDir(poolDir);
            string folderName = Path.GetFileName(normalized);
            string name = string.IsNullOrWhiteSpace(info.Name) ? folderName : info.Name;
            bool hasOldHash = CryptoUtils.HasPasswordHash(folderName);
            string oldPassword = "";

            if (hasOldHash)
            {
                Window? window = ResolveOwner(owner);
                var dialog = new PasswordDialog(LocalizationService.Format(
                    "PoolProtection.LegacyNeedPasswordFormat", action, name));
                if (window != null) dialog.Owner = window;
                bool? accepted = dialog.ShowDialog();
                if (dialog.ForgotPasswordRequested)
                {
                    ShowMessage(owner, LocalizationService.Get("PoolProtection.LegacyQaRemoved"),
                        LocalizationService.Get("PoolProtection.LegacyTitle"),
                        MessageBoxImage.Information);
                    result.Canceled = true;
                    return result;
                }
                if (accepted != true)
                {
                    result.Canceled = true;
                    return result;
                }
                if (!CryptoUtils.VerifyPassword(folderName, dialog.Password))
                {
                    ShowMessage(owner, LocalizationService.Get("Main.Locked.PasswordError"),
                        LocalizationService.Get("Main.Common.Error"), MessageBoxImage.Error);
                    result.Error = "旧密码错误";
                    return result;
                }
                oldPassword = dialog.Password;
            }
            else
            {
                bool confirmed = Confirm(owner,
                    LocalizationService.Get("PoolProtection.LegacyNoHashTitle"),
                    LocalizationService.Format("PoolProtection.LegacyNoHashBody", name));
                if (!confirmed)
                {
                    result.Canceled = true;
                    return result;
                }
            }

            if (!TryPromptNewProtection(poolDir, name, owner,
                    out string newPassword, out string recoveryPath, out bool canceled))
            {
                result.Canceled = canceled;
                return result;
            }

            PoolProtectionError err = MigrateLegacyPool(
                poolDir, oldPassword, newPassword, recoveryPath,
                allowUnverifiedOldHash: !hasOldHash,
                out PoolWriteAccess access, out string detail);
            if (err != PoolProtectionError.None)
            {
                if (err == PoolProtectionError.WrongPassword)
                    ShowMessage(owner, LocalizationService.Get("Main.Locked.PasswordError"),
                        LocalizationService.Get("Main.Common.Error"), MessageBoxImage.Error);
                else
                    ShowMigrationError(owner, info.Name, err, detail);
                result.Error = "迁移失败：" + err + " " + detail;
                return result;
            }

            result.Allowed = true;
            result.WasMigrated = true;
            result.State = PoolProtectionState.Protected;
            result.Access = access;
            return result;
        }

        // ============================================================
        // 辅助
        // ============================================================

        private sealed class MovedFile
        {
            public string From { get; set; } = "";
            public string To { get; set; } = "";
        }

        private static PoolProtectionError MoveLegacyArtifactsToBackup(
            string poolDir, bool includeDataLock, List<MovedFile> moved, out string detail)
        {
            detail = "";
            var names = new List<string> { "data.txt", "data.zip", "secret_qa.lock" };
            if (includeDataLock) names.Add(PoolProtection.ContainerFileName);

            var local = new List<MovedFile>();
            try
            {
                foreach (string name in names)
                {
                    string from = Path.Combine(poolDir, name);
                    if (!File.Exists(from)) continue;
                    string to = UniqueBackupPath(from);
                    File.Move(from, to);
                    local.Add(new MovedFile { From = from, To = to });
                }
                moved.AddRange(local);
                return PoolProtectionError.None;
            }
            catch (Exception ex)
            {
                // 先回滚已经移动的文件，保证旧卡池仍可读取。
                for (int i = local.Count - 1; i >= 0; i--)
                {
                    try
                    {
                        if (!File.Exists(local[i].From) && File.Exists(local[i].To))
                            File.Move(local[i].To, local[i].From);
                    }
                    catch { }
                }
                detail = "备份旧数据文件失败：" + ex.Message;
                return PoolProtectionError.IoError;
            }
        }

        private static void RestoreMovedFiles(
            List<MovedFile> moved, out string error, out string detail)
        {
            error = "";
            detail = "";
            for (int i = moved.Count - 1; i >= 0; i--)
            {
                try
                {
                    if (!File.Exists(moved[i].From) && File.Exists(moved[i].To))
                        File.Move(moved[i].To, moved[i].From);
                }
                catch (Exception ex)
                {
                    if (string.IsNullOrEmpty(detail)) detail = ex.Message;
                }
            }
            if (!string.IsNullOrEmpty(detail)) error = "restore";
        }

        private static string UniqueBackupPath(string originalPath)
        {
            string candidate = originalPath + ".legacy.bak";
            if (!File.Exists(candidate)) return candidate;
            for (int i = 2; i < 1000; i++)
            {
                candidate = originalPath + ".legacy" + i + ".bak";
                if (!File.Exists(candidate)) return candidate;
            }
            return originalPath + ".legacy." + Guid.NewGuid().ToString("N") + ".bak";
        }

        /// <summary>
        /// 未保存恢复文件时的确认。返回 1 = 仍然启用，0 = 返回保存，-1 = 取消启用。
        /// </summary>
        private static int PromptSkipRecovery(Window? owner, string name)
        {
            if (RecoverySkipPromptOverride != null)
                return RecoverySkipPromptOverride(name, LocalizationService.Get("PoolProtection.RecoverySkipTitle"));
            Window? window = ResolveOwner(owner);
            MessageBoxResult result = CustomMessageBox.Show(
                window,
                LocalizationService.Format("PoolProtection.RecoverySkipBody", name),
                LocalizationService.Get("PoolProtection.RecoverySkipTitle"),
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Warning,
                yesText: LocalizationService.Get("PoolProtection.RecoverySkipConfirm"),
                noText: LocalizationService.Get("PoolProtection.RecoverySkipBack"));
            return result == MessageBoxResult.Yes ? 1 : result == MessageBoxResult.No ? 0 : -1;
        }

        private static bool Confirm(Window? owner, string title, string message)
        {
            if (ConfirmOverride != null) return ConfirmOverride(title, message);
            Window? window = ResolveOwner(owner);
            return CustomMessageBox.Show(window, message, title,
                MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;
        }

        private static bool TryPromptSetPassword(Window? owner, out string password, out bool canceled)
        {
            password = "";
            canceled = false;
            if (SetPasswordPromptOverride != null)
            {
                string? testPassword = SetPasswordPromptOverride(LocalizationService.Get("Password.Title.Set"));
                if (string.IsNullOrEmpty(testPassword))
                {
                    canceled = true;
                    return false;
                }
                password = testPassword;
                return true;
            }

            Window? window = ResolveOwner(owner);
            var dialog = new PasswordDialog(LocalizationService.Get("Password.Title.Set"), setPassword: true);
            if (window != null) dialog.Owner = window;
            if (dialog.ShowDialog() != true)
            {
                canceled = true;
                return false;
            }
            password = dialog.Password;
            return true;
        }

        private static string SelectRecoveryFile(Window? owner)
        {
            if (OpenRecoveryFileOverride != null)
                return OpenRecoveryFileOverride() ?? "";

            Window? window = ResolveOwner(owner);
            var dialog = new OpenFileDialog
            {
                Title = LocalizationService.Get("PoolProtection.RecoveryOpenTitle"),
                Filter = LocalizationService.Get("PoolProtection.RecoveryFilter"),
                CheckFileExists = true,
                Multiselect = false
            };
            bool? ok = window != null ? dialog.ShowDialog(window) : dialog.ShowDialog();
            return ok == true ? dialog.FileName : "";
        }

        private static void ShowInvalid(string poolDir, Window? owner, PoolProtectionInfo info)
        {
            string name = string.IsNullOrWhiteSpace(info.Name)
                ? Path.GetFileName(NormalizeDir(poolDir))
                : info.Name;
            ShowMessage(owner,
                LocalizationService.Format("PoolProtection.InvalidBodyFormat", name),
                LocalizationService.Get("PoolProtection.InvalidTitle"),
                MessageBoxImage.Error);
        }

        private static void ShowMigrationError(
            Window? owner, string name, PoolProtectionError error, string detail)
        {
            ShowMessage(owner,
                LocalizationService.Format("PoolProtection.MigrationFailedFormat", name),
                LocalizationService.Get("PoolProtection.InvalidTitle"),
                MessageBoxImage.Error);
        }

        private static void ShowMessage(Window? owner, string message, string title, MessageBoxImage image)
        {
            Window? window = ResolveOwner(owner);
            CustomMessageBox.Show(window, message, title, MessageBoxButton.OK, image);
        }

        private static Window? ResolveOwner(Window? owner)
        {
            try { return owner ?? Application.Current?.MainWindow; }
            catch { return owner; }
        }

        private static bool IsInsideAnyCardPoolDirectory(string poolDir, string path)
        {
            try
            {
                if (PoolProtection.IsPathInsideDirectory(poolDir, path)) return true;
                string full = Path.GetFullPath(path);
                string dir = NormalizeDir(poolDir);
                if (string.Equals(full, dir, StringComparison.OrdinalIgnoreCase)) return true;

                // 新保存位置在首次保存前还不在 App.SearchDirectories 中；卡池的父目录就是
                // 即将生效的卡池目录，因此恢复文件也不能放在那里（盘符根目录除外）。
                string parent = Path.GetDirectoryName(dir);
                string root = Path.GetPathRoot(dir);
                if (!string.IsNullOrEmpty(parent)
                    && !string.Equals(parent, root, StringComparison.OrdinalIgnoreCase)
                    && PoolProtection.IsPathInsideDirectory(parent, path))
                    return true;

                foreach (string search in App.SearchDirectories)
                {
                    if (string.IsNullOrWhiteSpace(search)) continue;
                    if (PoolProtection.IsPathInsideDirectory(search, path)) return true;
                }
            }
            catch { }
            return false;
        }

        private static string NormalizeDir(string dir)
        {
            return Path.GetFullPath(dir)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
    }
}
