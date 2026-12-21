using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace RandomDrawer
{
    /// <summary>
    /// 受保护卡池的文件范围：哪些文件属于卡池基本信息、哪些属于运行状态或派生缓存。
    ///
    /// 受保护范围：
    ///   · 封面配置、批注、显示缓存、封面本体、圆角与默认封面标记、缩略图配置与图片；
    ///   · gacha_settings.ini、personalization.json；
    ///   · avatars / illustrations / sounds / backgrounds 目录下的全部文件；
    ///   · 名单本身不在此列，它保存在 data.lock 的签名载荷内。
    ///
    /// 不保护：History、history*.txt、gacha_state.ini、ui_state.ini、pool_list.ini、
    ///         cover_bg_blur.txt、旧数据源（data.txt / data.zip）、.bak、临时批注与 .rsrec。
    /// </summary>
    public static class PoolProtectedFiles
    {
        private static readonly string[] TopLevelFixedNames =
        {
            PoolCover.MetaFileName,
            PoolCover.OverlayFileName,
            PoolCover.PreviewFileName,
            PoolCover.RoundCoverFileName,
            PoolCover.DefaultCoverEditFileName,
            PoolCover.ThumbMetaFileName,
            PoolCover.ThumbFileName,
            PoolCover.ThumbAutoFileName,
            "gacha_settings.ini",
            "personalization.json"
        };

        private static readonly string[] ResourceDirectories =
        {
            PoolArchive.IllustrationDir,
            PoolArchive.AvatarDir,
            PoolArchive.SoundDir,
            PoolArchive.BackgroundDir
        };

        private static readonly string[] ExcludedNames =
        {
            PoolCover.MetaFileName,
            PoolCover.OverlayFileName,
            PoolCover.PreviewFileName,
            PoolCover.RoundCoverFileName,
            PoolCover.DefaultCoverEditFileName,
            PoolCover.ThumbMetaFileName,
            PoolCover.ThumbFileName,
            PoolCover.ThumbAutoFileName,
            PoolCover.BlurBackgroundFileName,
            PoolArchivesDataTxt,
            PoolArchivesDataZip
        };

        private const string PoolArchivesDataTxt = "data.txt";
        private const string PoolArchivesDataZip = "data.zip";

        /// <summary>
        /// 供签名的完整受保护文件清单。prepareCaches 为 true 时先从权威封面重建受保护的显示缓存
        /// （调用方必须已持有写权限）；随后再计算全部文件哈希。
        /// </summary>
        public static PoolProtectionError TryCollectForSigning(
            string poolDir, bool prepareCaches,
            out List<PoolProtectedFile> files, out string detail)
        {
            files = new List<PoolProtectedFile>();
            detail = "";
            try
            {
                if (string.IsNullOrWhiteSpace(poolDir) || !Directory.Exists(poolDir))
                {
                    detail = "卡池目录不存在";
                    return PoolProtectionError.NotFound;
                }

                if (prepareCaches) PoolCover.PrepareProtectedCaches(poolDir);

                List<string> paths = EnumerateCurrentProtectedPaths(poolDir);
                paths.Sort(StringComparer.OrdinalIgnoreCase);
                foreach (string path in paths)
                {
                    PoolProtectionError err = PoolProtection.TryComputeFileEntry(
                        poolDir, path, out PoolProtectedFile entry, out string oneDetail);
                    if (err != PoolProtectionError.None)
                    {
                        detail = oneDetail;
                        return err;
                    }
                    files.Add(entry);
                }

                return PoolProtectionError.None;
            }
            catch (Exception ex)
            {
                detail = ex.Message;
                return PoolProtectionError.IoError;
            }
        }

        /// <summary>
        /// 校验当前目录里是否出现了不在签名清单内的受保护文件。
        /// 缺失与内容变化由 PoolProtection.VerifyAllFiles 负责。
        /// </summary>
        public static PoolProtectionError VerifyInventory(
            string poolDir, PoolProtectionPayload payload, out string detail)
        {
            detail = "";
            try
            {
                if (payload?.Files == null)
                {
                    detail = "缺少受保护文件清单";
                    return PoolProtectionError.InvalidEnvelope;
                }

                foreach (string forbidden in new[] { PoolArchivesDataTxt, PoolArchivesDataZip })
                {
                    if (File.Exists(Path.Combine(poolDir, forbidden)))
                    {
                        detail = "受保护卡池存在另一份数据源：" + forbidden;
                        return PoolProtectionError.UnexpectedFile;
                    }
                }

                var expected = new HashSet<string>(
                    payload.Files.Select(f => f.Path.Replace('\\', '/')),
                    StringComparer.OrdinalIgnoreCase);

                foreach (string current in EnumerateCurrentProtectedPaths(poolDir))
                {
                    if (!expected.Contains(current.Replace('\\', '/')))
                    {
                        detail = "出现未在受保护清单中的文件：" + current;
                        return PoolProtectionError.UnexpectedFile;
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

        /// <summary>清单外文件检查 + 全部受保护文件存在性/长度/哈希检查。</summary>
        public static PoolProtectionError VerifyAll(
            string poolDir, PoolProtectionPayload payload, out string detail)
        {
            PoolProtectionError err = VerifyInventory(poolDir, payload, out detail);
            if (err != PoolProtectionError.None) return err;
            err = PoolProtection.VerifyAllFiles(poolDir, payload, out detail);
            if (err != PoolProtectionError.None) return err;

            if (payload.Format == PoolProtection.FormatVersion)
            {
                // 加密格式必须真正处于密文形态；防止旧流程把明文文件签进 Format 2 清单。
                foreach (PoolProtectedFile? entry in payload.Files)
                {
                    if (entry == null) continue;
                    string full = Path.Combine(
                        poolDir, entry.Path.Replace('/', Path.DirectorySeparatorChar));
                    if (!PoolContentCrypto.HasFileMagic(full))
                    {
                        detail = "受保护文件尚未加密：" + entry.Path;
                        return PoolProtectionError.ContentDecryptionFailed;
                    }
                }
            }

            return PoolProtectionError.None;
        }

        /// <summary>当前目录中属于受保护范围的文件相对路径（不核对清单）。</summary>
        public static List<string> EnumerateCurrentProtectedPaths(string poolDir)
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(poolDir) || !Directory.Exists(poolDir))
                return new List<string>();

            string root = Path.GetFullPath(poolDir)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            void AddFull(string full)
            {
                try
                {
                    if (string.IsNullOrEmpty(full)) return;
                    string fullPath = Path.GetFullPath(full);
                    if (!fullPath.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                        return;
                    string rel = Path.GetRelativePath(root, fullPath).Replace('\\', '/');
                    if (string.IsNullOrEmpty(rel) || rel.StartsWith("../", StringComparison.Ordinal)) return;
                    if (IsExcludedFileName(rel, Path.GetFileName(rel))) return;
                    result.Add(rel);
                }
                catch { }
            }

            foreach (string name in TopLevelFixedNames)
            {
                string full = Path.Combine(root, name);
                if (File.Exists(full)) AddFull(full);
            }

            // cover.txt 引用的封面可能是任意文件名。
            string metaCover = PoolCover.GetMetaCoverPath(root);
            if (!string.IsNullOrEmpty(metaCover)) AddFull(metaCover);

            try
            {
                foreach (string file in Directory.GetFiles(root, "cover.*"))
                {
                    string name = Path.GetFileName(file);
                    if (IsFixedCoverAuxName(name)) continue;
                    if (name.StartsWith("cover-overlay-", StringComparison.OrdinalIgnoreCase)) continue;
                    AddFull(file);
                }
            }
            catch { }

            foreach (string sub in ResourceDirectories)
            {
                string dir = Path.Combine(root, sub);
                if (!Directory.Exists(dir)) continue;
                try
                {
                    foreach (string file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                        AddFull(file);
                }
                catch { }
            }

            var list = result.ToList();
            list.Sort(StringComparer.OrdinalIgnoreCase);
            return list;
        }

        /// <summary>
        /// 一次性把当前受保护文件从明文替换为密文（已加密的文件跳过）。失败时尝试把本次加密的文件恢复为明文。
        /// 用于启用保护、Format 1 → Format 2 升级。调用方必须先把要签名的派生缓存准备好。
        /// </summary>
        public static PoolProtectionError SealAllForEncryption(
            string poolDir, string poolId, byte[] contentKey, out string detail)
        {
            return SealAllForEncryption(poolDir, poolId, contentKey, out _, out detail);
        }

        public static PoolProtectionError SealAllForEncryption(
            string poolDir, string poolId, byte[] contentKey,
            out List<string> sealedFiles, out string detail)
        {
            return SealFilesForEncryption(
                poolDir, EnumerateCurrentProtectedPaths(poolDir), poolId, contentKey,
                out sealedFiles, out detail);
        }

        /// <summary>按给定相对路径清单把明文受保护文件替换为密文；已加密的跳过。</summary>
        public static PoolProtectionError SealFilesForEncryption(
            string poolDir, IReadOnlyList<string> pathList, string poolId, byte[] contentKey,
            out List<string> sealedFiles, out string detail)
        {
            detail = "";
            sealedFiles = new List<string>();
            var encrypted = new List<string>();
            try
            {
                foreach (string relative in pathList ?? Array.Empty<string>())
                {
                    if (!TryResolveProtectedFile(poolDir, relative, out string full)) continue;
                    if (!File.Exists(full)) continue;
                    if (PoolContentCrypto.HasFileMagic(full)) continue;
                    if (!PoolContentCrypto.TryEncryptFile(
                        full, full, contentKey, poolId, relative.Replace('\\', '/'), out _, out detail))
                    {
                        RollbackSealedFiles(poolDir, poolId, contentKey, encrypted);
                        return PoolProtectionError.IoError;
                    }
                    encrypted.Add(relative.Replace('\\', '/'));
                }
                sealedFiles = encrypted;
                return PoolProtectionError.None;
            }
            catch (Exception ex)
            {
                RollbackSealedFiles(poolDir, poolId, contentKey, encrypted);
                detail = ex.Message;
                return PoolProtectionError.IoError;
            }
        }

        /// <summary>按已有相对路径清单计算密文清单，不重新枚举封面元数据。</summary>
        public static PoolProtectionError TryCollectFilesForSigning(
            string poolDir, IReadOnlyList<string> pathList,
            out List<PoolProtectedFile> files, out string detail)
        {
            files = new List<PoolProtectedFile>();
            detail = "";
            try
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string raw in pathList ?? Array.Empty<string>())
                {
                    if (!TryResolveProtectedFile(poolDir, raw, out _)) continue;
                    string normalized = raw.Replace('\\', '/');
                    if (!seen.Add(normalized)) continue;
                    PoolProtectionError err = PoolProtection.TryComputeFileEntry(
                        poolDir, normalized, out PoolProtectedFile entry, out string oneDetail);
                    if (err != PoolProtectionError.None)
                    {
                        detail = oneDetail;
                        return err;
                    }
                    files.Add(entry);
                }
                files.Sort((a, b) => string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase));
                return PoolProtectionError.None;
            }
            catch (Exception ex)
            {
                detail = ex.Message;
                return PoolProtectionError.IoError;
            }
        }

        private static bool TryResolveProtectedFile(
            string poolDir, string relativePath, out string fullPath)
        {
            fullPath = "";
            if (string.IsNullOrWhiteSpace(poolDir) || string.IsNullOrWhiteSpace(relativePath))
                return false;
            string rel = relativePath.Replace('\\', '/');
            if (rel.StartsWith("/", StringComparison.Ordinal) || rel.IndexOf(':') >= 0
                || rel.IndexOf('\0') >= 0) return false;
            foreach (string seg in rel.Split('/'))
            {
                if (seg.Length == 0 || seg == "." || seg == "..") return false;
            }
            try
            {
                string root = Path.GetFullPath(poolDir)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string combined = Path.GetFullPath(
                    Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)));
                if (!combined.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    return false;
                fullPath = combined;
                return true;
            }
            catch { return false; }
        }

        /// <summary>把指定文件从密文恢复为明文（仅处理本次新加密的文件）。</summary>
        public static PoolProtectionError UnsealFilesForEncryption(
            string poolDir, IEnumerable<string> relativePaths, string poolId,
            byte[] contentKey, out string detail)
        {
            detail = "";
            var decrypted = new List<string>();
            try
            {
                foreach (string relative in relativePaths ?? Array.Empty<string>())
                {
                    string full = Path.Combine(poolDir, relative.Replace('/', Path.DirectorySeparatorChar));
                    if (!File.Exists(full)) continue;
                    if (!PoolContentCrypto.HasFileMagic(full)) continue;
                    if (!PoolContentCrypto.TryDecryptFile(
                        full, full, contentKey, poolId, relative, out _, out detail))
                    {
                        RollbackUnsealedFiles(poolDir, poolId, contentKey, decrypted);
                        return PoolProtectionError.IoError;
                    }
                    decrypted.Add(relative);
                }
                return PoolProtectionError.None;
            }
            catch (Exception ex)
            {
                RollbackUnsealedFiles(poolDir, poolId, contentKey, decrypted);
                detail = ex.Message;
                return PoolProtectionError.IoError;
            }
        }

        /// <summary>
        /// 解除保护前把当前受保护文件从密文恢复为明文。失败时尝试把本次解密的文件重新加密。
        /// </summary>
        public static PoolProtectionError UnsealAllFromEncryption(
            string poolDir, string poolId, byte[] contentKey, out string detail)
        {
            detail = "";
            var decrypted = new List<string>();
            try
            {
                List<string> paths = EnumerateCurrentProtectedPaths(poolDir);
                foreach (string relative in paths)
                {
                    string full = Path.Combine(poolDir, relative.Replace('/', Path.DirectorySeparatorChar));
                    if (!File.Exists(full)) continue;
                    if (!PoolContentCrypto.HasFileMagic(full)) continue;
                    if (!PoolContentCrypto.TryDecryptFile(
                        full, full, contentKey, poolId, relative, out _, out detail))
                    {
                        RollbackUnsealedFiles(poolDir, poolId, contentKey, decrypted);
                        return PoolProtectionError.IoError;
                    }
                    decrypted.Add(relative);
                }
                return PoolProtectionError.None;
            }
            catch (Exception ex)
            {
                RollbackUnsealedFiles(poolDir, poolId, contentKey, decrypted);
                detail = ex.Message;
                return PoolProtectionError.IoError;
            }
        }

        private static void RollbackSealedFiles(
            string poolDir, string poolId, byte[] contentKey, List<string> sealedFiles)
        {
            for (int i = sealedFiles.Count - 1; i >= 0; i--)
            {
                try
                {
                    string relative = sealedFiles[i];
                    string full = Path.Combine(poolDir, relative.Replace('/', Path.DirectorySeparatorChar));
                    if (File.Exists(full))
                        PoolContentCrypto.TryDecryptFile(
                            full, full, contentKey, poolId, relative, out _, out _);
                }
                catch { }
            }
        }

        private static void RollbackUnsealedFiles(
            string poolDir, string poolId, byte[] contentKey, List<string> unsealedFiles)
        {
            for (int i = unsealedFiles.Count - 1; i >= 0; i--)
            {
                try
                {
                    string relative = unsealedFiles[i];
                    string full = Path.Combine(poolDir, relative.Replace('/', Path.DirectorySeparatorChar));
                    if (File.Exists(full))
                        PoolContentCrypto.TryEncryptFile(
                            full, full, contentKey, poolId, relative, out _, out _);
                }
                catch { }
            }
        }

        /// <summary>供测试与外部判断：某相对路径是否落在固定保护文件范围内。</summary>
        public static bool IsFixedProtectedFile(string relativePath)
        {
            string name = Path.GetFileName((relativePath ?? "").Replace('\\', '/'));
            return TopLevelFixedNames.Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// 该相对路径是否属于需要加密的内容范围。用于按路径判断一张图片 / INI / JSON 是否要解密。
        /// 加密后清单中新增的封面文件名也按清单判断，因此任意封面文件名都能进入范围。
        /// </summary>
        public static bool IsProtectedContentPath(string relativePath, PoolProtectionPayload? payload)
        {
            if (string.IsNullOrWhiteSpace(relativePath)) return false;
            string rel = relativePath.Replace('\\', '/').TrimStart('/');
            if (rel.Length == 0) return false;

            string[] segments = rel.Split('/');
            if (segments.Any(s => s.Length == 0 || s == "." || s == ".."))
                return false;
            if (rel.IndexOf(':') >= 0 || rel.IndexOf('\0') >= 0)
                return false;

            string name = segments[segments.Length - 1];
            if (IsExcludedFileName(rel, name)) return false;

            if (payload?.Files != null)
            {
                foreach (PoolProtectedFile? file in payload.Files)
                {
                    if (file == null || string.IsNullOrWhiteSpace(file.Path)) continue;
                    if (string.Equals(file.Path.Replace('\\', '/'), rel, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }

            if (segments.Length == 1)
            {
                if (TopLevelFixedNames.Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)))
                    return true;
                if (name.StartsWith("cover.", StringComparison.OrdinalIgnoreCase)
                    && !IsFixedCoverAuxName(name)
                    && !name.StartsWith("cover-overlay-", StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            foreach (string sub in ResourceDirectories)
            {
                if (rel.StartsWith(sub + "/", StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        private static bool IsExcludedFileName(string relativePath, string name)
        {
            if (string.IsNullOrEmpty(name)) return true;
            if (IsRecoveryFileName(relativePath)) return true;
            if (name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase)) return true;
            if (name.StartsWith(".rsenc-", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(name, PoolCover.BlurBackgroundFileName, StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(name, "data.txt", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(name, "data.zip", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(name, "data.lock", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(name, "secret_qa.lock", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(name, "gacha_state.ini", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(name, "ui_state.ini", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(name, "pool_list.ini", StringComparison.OrdinalIgnoreCase)) return true;
            if (name.StartsWith("history", StringComparison.OrdinalIgnoreCase)
                && name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static bool IsFixedCoverAuxName(string name)
        {
            return ExcludedNames.Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
        }

        private static bool IsRecoveryFileName(string relativePath)
        {
            try
            {
                return string.Equals(
                    Path.GetExtension(relativePath), PoolProtection.RecoveryExtension,
                    StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }
    }
}
