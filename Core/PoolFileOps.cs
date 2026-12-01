using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;

namespace RandomDrawer
{
    /// <summary>卡池文件的批量操作（带进度回报），供主界面与选项页共用。</summary>
    public static class PoolFileOps
    {

        /// <summary>卡池是否设置了密码（目录下存在 data.lock）。</summary>
        public static bool IsPoolLocked(string poolDir)
        {
            try
            {
                return !string.IsNullOrEmpty(poolDir) && File.Exists(Path.Combine(poolDir, "data.lock"));
            }
            catch { return false; }
        }

        public static void DeleteWithProgress(string dir, Action<int, int, string> report)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;

            var files = new List<string>();
            var subDirs = new List<string>();

            void Collect(string d)
            {
                try
                {
                    foreach (var f in Directory.GetFiles(d)) files.Add(f);
                    foreach (var s in Directory.GetDirectories(d)) { subDirs.Add(s); Collect(s); }
                }
                catch { }
            }

            Collect(dir);

            int total = files.Count + subDirs.Count + 1;
            int done = 0;
            report?.Invoke(0, total, LocalizationService.Get("Progress.Deleting"));

            foreach (var f in files)
            {
                try
                {
                    File.SetAttributes(f, FileAttributes.Normal);
                    File.Delete(f);
                }
                catch { }

                done++;
                if (done % 8 == 0) report?.Invoke(done, total, LocalizationService.Get("Progress.DeletingFiles"));
            }

            foreach (var d in subDirs.OrderByDescending(x => x.Length))
            {
                try { Directory.Delete(d, true); } catch { }
                done++;
                if (done % 4 == 0) report?.Invoke(done, total, LocalizationService.Get("Progress.DeletingFolders"));
            }

            try { Directory.Delete(dir, true); } catch { }
            report?.Invoke(total, total, LocalizationService.Get("Progress.DeleteDone"));
        }

        public static void CopyWithProgress(string srcDir, string destDir, Action<int, int, string> report)
        {
            if (string.IsNullOrEmpty(srcDir) || !Directory.Exists(srcDir)) return;

            var files = new List<string>();

            void Collect(string d)
            {
                foreach (var f in Directory.GetFiles(d)) files.Add(f);
                foreach (var s in Directory.GetDirectories(d)) Collect(s);
            }

            Collect(srcDir);

            int total = Math.Max(1, files.Count);
            int done = 0;
            report?.Invoke(0, total, LocalizationService.Get("Progress.Copying"));

            foreach (var src in files)
            {
                string rel = Path.GetRelativePath(srcDir, src);
                string target = Path.Combine(destDir, rel);
                string targetDir = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(targetDir)) Directory.CreateDirectory(targetDir);

                File.Copy(src, target, true);
                done++;
                if (done % 8 == 0) report?.Invoke(done, total, LocalizationService.Get("Progress.CopyingFiles"));
            }

            report?.Invoke(total, total, LocalizationService.Get("Progress.CopyDone"));
        }
    }
}
