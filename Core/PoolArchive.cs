using System;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace RandomDrawer
{
    /// <summary>
    /// 卡池目录的存储工具。
    ///
    /// ★ 新方案（不再使用 zip 打包）：
    ///   · data.txt              —— 明文数据（未启用保护时）
    ///   · data.lock             —— 新版保护容器（JSON 信封 + 签名载荷，含名单与受保护文件清单）
    ///   · 其他资源散落存放：
    ///       cover.*
    ///       personalization.json
    ///       illustrations/  avatars/  sounds/  backgrounds/
    ///
    /// 兼容旧格式：
    ///   · data.zip              —— 未加密 zip（含 data.txt + 资源）
    ///   · data.lock             —— 旧固定密钥加密文本，或 AES 包裹 Base64(zip)
    ///   首次访问旧格式卡池时自动解包资源；旧加密 zip 不落盘 data.txt、不再写出旧固定密钥容器，
    ///   首次需要密码的写操作由 PoolProtectionService 迁移为新版保护。
    /// </summary>
    public static class PoolArchive
    {
        public const string LockFileName = "data.lock";
        public const string ZipFileName = "data.zip";

        public const string IllustrationDir = "illustrations";
        public const string AvatarDir = "avatars";
        public const string SoundDir = "sounds";
        public const string BackgroundDir = "backgrounds";

        // ============================================================
        // 内部判定
        // ============================================================

        private static bool IsZipBytes(byte[] bytes)
        {
            return bytes != null
                && bytes.Length >= 4
                && bytes[0] == 0x50
                && bytes[1] == 0x4B
                && bytes[2] == 0x03
                && bytes[3] == 0x04;
        }

        /// <summary>data.lock 是否为旧版加密 zip（AES 加密 Base64(zip)）。</summary>
        private static bool IsLegacyEncryptedZip(string lockPath)
        {
            try
            {
                if (!File.Exists(lockPath)) return false;

                string encrypted = File.ReadAllText(lockPath);
                string base64;
                try { base64 = CryptoUtils.DecryptString(encrypted); }
                catch { return false; }

                try
                {
                    byte[] candidate = Convert.FromBase64String(base64);
                    return IsZipBytes(candidate);
                }
                catch { return false; }
            }
            catch { return false; }
        }

        private static bool HasScatteredContent(string poolDir)
        {
            bool hasDataTxt = File.Exists(Path.Combine(poolDir, "data.txt"));
            bool hasPers = File.Exists(Path.Combine(poolDir, "personalization.json"));

            bool hasCover = false;
            try { hasCover = PoolCover.GetCoverFiles(poolDir).Length > 0; } catch { }

            bool hasResourceSubDir =
                Directory.Exists(Path.Combine(poolDir, IllustrationDir)) ||
                Directory.Exists(Path.Combine(poolDir, AvatarDir)) ||
                Directory.Exists(Path.Combine(poolDir, SoundDir)) ||
                Directory.Exists(Path.Combine(poolDir, BackgroundDir));

            return hasDataTxt || hasPers || hasCover || hasResourceSubDir;
        }

        // ============================================================
        // 判断是否需要迁移
        // ============================================================

        public static bool NeedsUnpack(string poolDir)
        {
            if (string.IsNullOrEmpty(poolDir) || !Directory.Exists(poolDir)) return false;

            string lockPath = Path.Combine(poolDir, LockFileName);
            string zipPath = Path.Combine(poolDir, ZipFileName);

            // 新版签名容器不是旧压缩包，也绝不自动解包改写受保护内容。
            if (File.Exists(lockPath) && PoolProtection.HasNewFormatContainer(poolDir))
                return false;

            bool hasLegacyZip =
                File.Exists(zipPath) ||
                (File.Exists(lockPath) && IsLegacyEncryptedZip(lockPath));

            if (!hasLegacyZip) return false;

            return !HasScatteredContent(poolDir);
        }

        // ============================================================
        // 迁移旧 zip → 散落文件
        // ============================================================

        public static bool UnpackFromArchive(string poolDir)
        {
            try
            {
                if (string.IsNullOrEmpty(poolDir) || !Directory.Exists(poolDir)) return false;

                string lockPath = Path.Combine(poolDir, LockFileName);
                string zipPath = Path.Combine(poolDir, ZipFileName);

                // 新版签名容器已存在时，不允许旧包迁移覆盖受保护内容。
                if (File.Exists(lockPath) && PoolProtection.HasNewFormatContainer(poolDir))
                    return false;

                byte[] zipBytes = null;
                bool isEncryptedZip = false;

                if (File.Exists(zipPath))
                {
                    byte[] candidate = File.ReadAllBytes(zipPath);
                    if (IsZipBytes(candidate)) zipBytes = candidate;
                }

                if (zipBytes == null && File.Exists(lockPath) && IsLegacyEncryptedZip(lockPath))
                {
                    string encrypted = File.ReadAllText(lockPath);
                    string base64 = CryptoUtils.DecryptString(encrypted);
                    zipBytes = Convert.FromBase64String(base64);
                    isEncryptedZip = true;
                }

                if (zipBytes == null) return false;

                // 解包所有条目到磁盘
                using (var ms = new MemoryStream(zipBytes))
                using (var zip = new ZipArchive(ms, ZipArchiveMode.Read))
                {
                    string fullPool = Path.GetFullPath(poolDir)
                        .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                        + Path.DirectorySeparatorChar;

                    foreach (var entry in zip.Entries)
                    {
                        if (string.IsNullOrEmpty(entry.Name)) continue;

                        // 旧加密 zip 只解出封面/个性化等资源，名单继续留在原 data.lock 中读取；
                        // 不再把 data.txt 落盘后再写回旧固定密钥格式，避免新版本继续产出旧保护容器。
                        if (isEncryptedZip
                            && string.Equals(entry.FullName.Replace('\\', '/'), "data.txt", StringComparison.OrdinalIgnoreCase))
                            continue;

                        string rel = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
                        string destPath = Path.Combine(poolDir, rel);
                        string fullDest = Path.GetFullPath(destPath);

                        if (!fullDest.StartsWith(fullPool, StringComparison.OrdinalIgnoreCase)) continue;

                        string destDir = Path.GetDirectoryName(destPath);
                        if (!string.IsNullOrEmpty(destDir) && !Directory.Exists(destDir))
                            Directory.CreateDirectory(destDir);

                        using (var es = entry.Open())
                        using (var fs = new FileStream(destPath, FileMode.Create, FileAccess.Write))
                        {
                            es.CopyTo(fs);
                        }
                    }
                }

                // ★ 旧 zip 不直接删除，改名成 .bak 便于回滚（迁移出错/想拿回原包时可用）
                if (File.Exists(zipPath))
                {
                    try
                    {
                        string zipBak = zipPath + ".bak";
                        if (File.Exists(zipBak)) File.Delete(zipBak);
                        File.Move(zipPath, zipBak);
                    }
                    catch
                    {
                        try { File.Delete(zipPath); } catch { }
                    }
                }

                return true;
            }
            catch { return false; }
        }

        // ============================================================
        // 读取数据
        // ============================================================

        /// <summary>
        /// 读取卡池数据文本。
        /// 优先级：新版保护容器 data.lock → data.txt → data.lock（旧格式：加密文本 / 加密 zip）→ data.zip（旧）。
        /// </summary>
        public static string ReadDataTxtFromArchive(string poolDir)
        {
            return TryReadDataTxtFromArchive(poolDir, out string data, out _) ? data : null;
        }

        /// <summary>
        /// 读取卡池名单并给出失败原因。ContentLocked 表示容器结构有效但当前 Windows 用户没有本机密钥，
        /// 调用方应保留卡池占位并在用户明确操作时请求解锁，而不是把它当作空卡池删除。
        /// </summary>
        public static bool TryReadDataTxtFromArchive(
            string poolDir, out string data, out PoolProtectionError error)
        {
            data = null!;
            error = PoolProtectionError.NotFound;
            try
            {
                if (string.IsNullOrEmpty(poolDir) || !Directory.Exists(poolDir)) return false;

                string lockPath = Path.Combine(poolDir, LockFileName);
                string zipPath = Path.Combine(poolDir, ZipFileName);
                string txtPath = Path.Combine(poolDir, "data.txt");

                // 0) 新版签名容器：验签并校验受保护文件清单；失败时不得回退到其他数据源。
                if (File.Exists(lockPath) && PoolProtection.HasNewFormatContainer(poolDir))
                {
                    PoolProtectionError err = PoolProtection.TryReadProtected(
                        poolDir, out PoolProtectionPayload protectedPayload, out string detail);
                    if (err != PoolProtectionError.None) { error = err; return false; }
                    err = PoolProtectedFiles.VerifyAll(poolDir, protectedPayload, out detail);
                    if (err != PoolProtectionError.None) { error = err; return false; }

                    if (protectedPayload.Format == PoolProtection.FormatVersion)
                    {
                        err = PoolContentStore.TryReadData(protectedPayload, out string plain, out detail);
                        if (err != PoolProtectionError.None) { error = err; return false; }
                        data = plain;
                        error = PoolProtectionError.None;
                        return true;
                    }

                    data = protectedPayload.Data ?? "";
                    error = PoolProtectionError.None;
                    return true;
                }

                // 1) data.txt
                if (File.Exists(txtPath))
                {
                    try
                    {
                        data = CryptoUtils.ReadAllTextWithEncoding(txtPath);
                        error = PoolProtectionError.None;
                        return true;
                    }
                    catch { }
                }

                // 2) data.lock
                if (File.Exists(lockPath))
                {
                    // 2a) 旧格式：加密 zip
                    if (IsLegacyEncryptedZip(lockPath))
                    {
                        try
                        {
                            string encrypted = File.ReadAllText(lockPath);
                            string base64 = CryptoUtils.DecryptString(encrypted);
                            byte[] candidate = Convert.FromBase64String(base64);

                            using (var ms = new MemoryStream(candidate))
                            using (var zip = new ZipArchive(ms, ZipArchiveMode.Read))
                            {
                                var entry = zip.GetEntry("data.txt");
                                if (entry != null)
                                {
                                    using (var es = entry.Open())
                                    using (var sr = new StreamReader(es, Encoding.UTF8))
                                    {
                                        data = sr.ReadToEnd();
                                        error = PoolProtectionError.None;
                                        return true;
                                    }
                                }
                            }
                        }
                        catch { }
                    }

                    // 2b) 新格式：纯文本 AES 加密
                    try
                    {
                        data = CryptoUtils.DecryptString(File.ReadAllText(lockPath));
                        error = PoolProtectionError.None;
                        return true;
                    }
                    catch { }
                }

                // 3) data.zip（旧）
                if (File.Exists(zipPath))
                {
                    try
                    {
                        byte[] candidate = File.ReadAllBytes(zipPath);
                        if (IsZipBytes(candidate))
                        {
                            using (var ms = new MemoryStream(candidate))
                            using (var zip = new ZipArchive(ms, ZipArchiveMode.Read))
                            {
                                var entry = zip.GetEntry("data.txt");
                                if (entry != null)
                                {
                                    using (var es = entry.Open())
                                    using (var sr = new StreamReader(es, Encoding.UTF8))
                                    {
                                        data = sr.ReadToEnd();
                                        error = PoolProtectionError.None;
                                        return true;
                                    }
                                }
                            }
                        }
                    }
                    catch { }
                }

                error = PoolProtectionError.NotFound;
                return false;
            }
            catch
            {
                error = PoolProtectionError.IoError;
                return false;
            }
        }

        // ============================================================
        // 保存数据（新方案）
        // ============================================================

        /// <summary>
        /// 把内容保存到卡池目录：
        ///   encrypt=true  → 写 data.lock（AES 加密纯文本）
        ///   encrypt=false → 写 data.txt（UTF-8 无 BOM）
        /// 会一并清理 data.zip 与另一种数据源，保证只有一份数据。
        /// </summary>
        public static bool SaveData(string poolDir, string content, bool encrypt)
        {
            try
            {
                if (string.IsNullOrEmpty(poolDir) || !Directory.Exists(poolDir)) return false;
                content = content ?? "";

                string lockPath = Path.Combine(poolDir, LockFileName);
                string zipPath = Path.Combine(poolDir, ZipFileName);
                string txtPath = Path.Combine(poolDir, "data.txt");

                if (encrypt)
                {
                    // 旧固定密钥格式不再写出。新的受保护容器必须携带签名与密码包装，
                    // 统一经由 PoolProtection.CreateProtected / UpdateProtected 生成。
                    return false;
                }
                else
                {
                    File.WriteAllText(txtPath, content, new UTF8Encoding(false));
                    if (File.Exists(lockPath)) try { File.Delete(lockPath); } catch { }
                }

                if (File.Exists(zipPath)) try { File.Delete(zipPath); } catch { }

                return true;
            }
            catch { return false; }
        }

        // ============================================================
        // 删除 / 清理
        // ============================================================

        /// <summary>删除所有数据文件（data.lock / data.zip / data.txt）。</summary>
        public static void DeleteArchives(string poolDir)
        {
            try
            {
                if (string.IsNullOrEmpty(poolDir)) return;
                string lockPath = Path.Combine(poolDir, LockFileName);
                string zipPath = Path.Combine(poolDir, ZipFileName);
                string txtPath = Path.Combine(poolDir, "data.txt");

                if (File.Exists(lockPath)) try { File.Delete(lockPath); } catch { }
                if (File.Exists(zipPath)) try { File.Delete(zipPath); } catch { }
                if (File.Exists(txtPath)) try { File.Delete(txtPath); } catch { }
            }
            catch { }
        }

        // ============================================================
        // 资源路径处理
        // ============================================================

        /// <summary>
        /// 规范化所有资源路径：
        ///   · 输入：可能是绝对路径（旧数据或用户新选择）、也可能是相对路径
        ///   · 输出：保证只有【相对路径】或【空字符串】，绝不出现绝对路径
        ///   · 复制行为：将源文件复制到 poolDir/subDir/ 下（若尚未在目标位置）
        /// </summary>
        public static PersonalizationSettings NormalizeAssetPaths(
            PersonalizationSettings settings, string poolDir)
        {
            if (settings == null) return new PersonalizationSettings();
            var result = settings.Clone();
            if (string.IsNullOrEmpty(poolDir)) return result;

            if (!string.IsNullOrEmpty(result.GlobalSoundFile))
                result.GlobalSoundFile = NormalizeAssetPath(result.GlobalSoundFile, poolDir, SoundDir) ?? "";

            if (!string.IsNullOrEmpty(result.BackgroundImage))
                result.BackgroundImage = NormalizeAssetPath(result.BackgroundImage, poolDir, BackgroundDir) ?? "";

            if (result.Items != null)
            {
                foreach (var item in result.Items)
                {
                    if (item == null) continue;

                    if (!string.IsNullOrEmpty(item.AvatarFile))
                        item.AvatarFile = NormalizeAssetPath(item.AvatarFile, poolDir, AvatarDir) ?? "";

                    if (!string.IsNullOrEmpty(item.IllustrationFile))
                        item.IllustrationFile = NormalizeAssetPath(item.IllustrationFile, poolDir, IllustrationDir) ?? "";

                    if (!string.IsNullOrEmpty(item.SoundFile))
                        item.SoundFile = NormalizeAssetPath(item.SoundFile, poolDir, SoundDir) ?? "";
                }
            }
            return result;
        }

        /// <summary>
        /// 展开所有资源路径：relative → absolute（供磁盘加载使用）。
        /// ★ 兼容旧数据：若绝对路径文件不存在，尝试在 poolDir 下同名文件回退查找。
        /// </summary>
        public static PersonalizationSettings ExpandAssetPaths(
            PersonalizationSettings settings, string poolDir)
        {
            if (settings == null) return new PersonalizationSettings();
            var result = settings.Clone();
            if (string.IsNullOrEmpty(poolDir)) return result;

            result.GlobalSoundFile = ToDisplayAsset(poolDir, MakeAbsolute(poolDir, result.GlobalSoundFile));
            result.BackgroundImage = ToDisplayAsset(poolDir, MakeAbsolute(poolDir, result.BackgroundImage));

            if (result.Items != null)
            {
                foreach (var item in result.Items)
                {
                    if (item == null) continue;
                    item.AvatarFile = ToDisplayAsset(poolDir, MakeAbsolute(poolDir, item.AvatarFile));
                    item.IllustrationFile = ToDisplayAsset(poolDir, MakeAbsolute(poolDir, item.IllustrationFile));
                    item.SoundFile = ToDisplayAsset(poolDir, MakeAbsolute(poolDir, item.SoundFile));
                }
            }
            return result;
        }

        private static string ToDisplayAsset(string poolDir, string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            try
            {
                if (!File.Exists(path)) return path;
                return PoolContentStore.TryMaterializePath(path, out string display, out _)
                    ? display
                    : "";
            }
            catch { return path; }
        }

        // ============================================================
        // 内部工具
        // ============================================================

        private static string MakeAbsolute(string poolDir, string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            try
            {
                if (Path.IsPathRooted(path))
                {
                    if (File.Exists(path)) return path;

                    // ★ 旧数据兼容：绝对路径失效时，尝试在卡池目录下同名文件回退查找
                    if (!string.IsNullOrEmpty(poolDir))
                    {
                        string fileName = Path.GetFileName(path);
                        if (!string.IsNullOrEmpty(fileName))
                        {
                            string[] subDirs = { IllustrationDir, AvatarDir, SoundDir, BackgroundDir, "" };
                            foreach (var sub in subDirs)
                            {
                                string candidate = string.IsNullOrEmpty(sub)
                                    ? Path.Combine(poolDir, fileName)
                                    : Path.Combine(poolDir, sub, fileName);
                                if (File.Exists(candidate)) return candidate;
                            }
                        }
                    }
                    return path;
                }

                return Path.GetFullPath(Path.Combine(poolDir, path));
            }
            catch { return path; }
        }

        /// <summary>
        /// 将源路径规范化到 poolDir/subDir/ 下，返回 subDir/xxx 形式的相对路径。
        /// 返回 null 表示无法处理，调用方应清空该字段（绝不保留绝对路径）。
        /// </summary>
        private static string NormalizeAssetPath(string srcFile, string poolDir, string subDir)
        {
            if (string.IsNullOrEmpty(srcFile)) return null;
            if (string.IsNullOrEmpty(poolDir)) return null;

            string fileName = Path.GetFileName(srcFile);
            if (string.IsNullOrEmpty(fileName)) return null;

            try
            {
                string targetDir = Path.Combine(poolDir, subDir);
                string targetFile = Path.Combine(targetDir, fileName);
                string relPath = subDir + "/" + fileName;

                // 本会话解密缓存：同一路径已经是目标资源时无需再写一次
                if (PoolContentStore.TryMapDisplayPathToRelative(poolDir, srcFile, out string mapped)
                    && string.Equals(mapped, relPath, StringComparison.OrdinalIgnoreCase))
                    return relPath;

                string? sourceFull = null;
                if (Path.IsPathRooted(srcFile))
                {
                    if (File.Exists(srcFile)) sourceFull = Path.GetFullPath(srcFile);
                }
                else
                {
                    string candidate = Path.GetFullPath(Path.Combine(poolDir, srcFile));
                    if (File.Exists(candidate)) sourceFull = candidate;
                }

                if (sourceFull != null)
                {
                    if (string.Equals(sourceFull, Path.GetFullPath(targetFile),
                            StringComparison.OrdinalIgnoreCase))
                        return relPath;

                    string readableSource = sourceFull;
                    if (PoolContentStore.TryGetRelativePathInPool(poolDir, sourceFull, out string sourceRel))
                    {
                        if (!PoolContentStore.TryMaterializePoolFile(
                            poolDir, sourceRel, forceProtected: true, out readableSource, out _))
                            readableSource = "";
                    }
                    else if (!PoolContentStore.TryMaterializePath(sourceFull, out readableSource, out _))
                    {
                        readableSource = "";
                    }

                    if (!string.IsNullOrEmpty(readableSource))
                    {
                        if (PoolContentStore.TryWriteProtectedPoolFileFromSource(
                            poolDir, relPath, readableSource, out _))
                            return relPath;
                    }
                }

                if (File.Exists(targetFile))
                    return relPath;

                return null;
            }
            catch { return null; }
        }
    }
}