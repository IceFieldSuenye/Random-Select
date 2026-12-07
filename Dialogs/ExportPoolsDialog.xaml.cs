using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace RandomDrawer
{
    /// <summary>
    /// 导出卡池：勾选若干卡池，打包成一个 zip。
    /// </summary>
    public partial class ExportPoolsDialog : FloatingDialogBase
    {
        private readonly List<(string Name, string Dir)> _pools;
        private readonly List<CheckBox> _checks = new List<CheckBox>();
        private bool _busy;

        public int ExportedCount { get; private set; }

        /// <summary>
        /// 导出时的默认文件名：单个卡池用卡池名；多个用「第一个卡池名称等N个卡池」。
        /// </summary>
        public static string BuildDefaultFileName(IReadOnlyList<string> poolNames)
        {
            if (poolNames == null || poolNames.Count == 0) return LocalizationService.Get("ExportPools.DefaultName");

            string first = PoolTransfer.SanitizeFolderName(poolNames[0]);
            return poolNames.Count == 1 ? first + ".zip" : LocalizationService.Format("ExportPools.NameFormat", first, poolNames.Count);
        }
        public ExportPoolsDialog(IEnumerable<(string Name, string Dir)> pools, string currentPoolDir)
        {
            InitializeComponent();

            _pools = pools?.ToList() ?? new List<(string, string)>();

            foreach (var pool in _pools)
            {
                var check = new CheckBox
                {
                    Content = pool.Name,
                    Margin = new Thickness(0, 6, 0, 6),
                    IsChecked = !string.IsNullOrEmpty(currentPoolDir)
                                && string.Equals(pool.Dir, currentPoolDir, StringComparison.OrdinalIgnoreCase)
                };
                check.Checked += SelectionChanged;
                check.Unchecked += SelectionChanged;
                _checks.Add(check);
                PoolListHost.Children.Add(check);
            }

            // 没有当前卡池时，默认全选
            if (!_checks.Any(c => c.IsChecked == true))
            {
                foreach (var c in _checks) c.IsChecked = true;
            }

            UpdateCount();
        }

        private void SelectionChanged(object sender, RoutedEventArgs e) => UpdateCount();

        private void UpdateCount()
        {
            int selected = _checks.Count(c => c.IsChecked == true);
            TxtCount.Text = LocalizationService.Format("ExportPools.CountFormat", selected, _checks.Count);
            if (!_busy) BtnExport.IsEnabled = selected > 0;
        }

        private void SelectAll_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            foreach (var c in _checks) c.IsChecked = true;
        }

        private void SelectNone_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            foreach (var c in _checks) c.IsChecked = false;
        }

        private async void Export_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;

            var selected = _checks.Where(c => c.IsChecked == true)
                                  .Select(c => _pools[_checks.IndexOf(c)])
                                  .ToList();

            if (selected.Count == 0)
            {
                CustomMessageBox.Show(OwnerWindow, LocalizationService.Get("ExportPools.NothingSelected"), LocalizationService.Get("Dialogs.Common.Title.Info"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // ★ 加密卡池：导出前逐个验证密码。验证通过后按「解密」导出
            //   （压缩包里是明文 data.txt，不含 data.lock 与密保文件）。
            var decryptDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pool in selected)
            {
                if (!PoolFileOps.IsPoolLocked(pool.Dir)) continue;

                var pwd = new PasswordDialog(LocalizationService.Format("ExportPools.PasswordPromptFormat", pool.Name))
                {
                    Owner = OwnerWindow
                };

                if (pwd.ShowDialog() != true)
                {
                    CustomMessageBox.Show(OwnerWindow, LocalizationService.Get("ExportPools.Cancelled"), LocalizationService.Get("Dialogs.Common.Title.Info"),
                        MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                string lockedName = System.IO.Path.GetFileName(pool.Dir);
                if (!CryptoUtils.VerifyPassword(lockedName, pwd.Password))
                {
                    CustomMessageBox.Show(OwnerWindow, LocalizationService.Format("ExportPools.WrongPasswordFormat", pool.Name), LocalizationService.Get("ExportPools.WrongPasswordTitle"),
                        MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }

                decryptDirs.Add(pool.Dir);
            }

            var dialog = new SaveFileDialog
            {
                Title = LocalizationService.Get("ExportPools.SaveTitle"),
                Filter = LocalizationService.SafeFilter(LocalizationService.Get("ExportPools.Filter")),
                DefaultExt = ".zip",
                AddExtension = true,
                FileName = BuildDefaultFileName(selected.Select(x => x.Name).ToList()),
                OverwritePrompt = true
            };

            if (dialog.ShowDialog(OwnerWindow) != true) return;

            SetBusy(true, selected.Count);

            var progress = new Progress<(int done, int total, string name)>(p =>
            {
                Progress.Value = p.total <= 0 ? 0 : p.done * 100.0 / p.total;
                TxtStatus.Text = LocalizationService.Format("ExportPools.ProgressFormat", p.done, p.total, p.name);
            });

            PoolTransfer.ExportResult result = null;
            try
            {
                result = await Task.Run(() => PoolTransfer.Export(
                    selected,
                    dialog.FileName,
                    (done, total, name) => ((IProgress<(int, int, string)>)progress).Report((done, total, name)),
                    decryptDirs));
            }
            catch (Exception ex)
            {
                result = new PoolTransfer.ExportResult();
                result.Errors.Add(ex.Message);
            }

            SetBusy(false, selected.Count);
            ExportedCount = result?.Exported ?? 0;

            try
            {
                RuntimeLog.Info("导出卡池"
                    + "：成功=" + ExportedCount
                    + "，失败=" + (result?.Errors?.Count ?? 0)
                    + "，解密导出=" + decryptDirs.Count
                    + "，文件=" + System.IO.Path.GetFileName(dialog.FileName ?? ""));
            }
            catch { }

            var message = new StringBuilder();
            message.AppendLine(LocalizationService.Format("ExportPools.SuccessFormat", ExportedCount));
            if (decryptDirs.Count > 0)
            {
                message.AppendLine();
                message.AppendLine(LocalizationService.Format("ExportPools.DecryptFormat", decryptDirs.Count));
            }
            message.AppendLine();
            message.AppendLine(LocalizationService.Get("ExportPools.SaveLocation"));
            message.AppendLine(dialog.FileName);

            if (result != null && result.Errors.Count > 0)
            {
                message.AppendLine();
                message.AppendLine(LocalizationService.Get("ExportPools.FailedList"));
                foreach (var error in result.Errors.Take(12))
                    message.AppendLine("· " + error);
                if (result.Errors.Count > 12)
                    message.AppendLine(LocalizationService.Format("ExportPools.MoreFormat", result.Errors.Count - 12));
            }

            CustomMessageBox.Show(OwnerWindow, message.ToString().TrimEnd(),
                ExportedCount > 0 ? LocalizationService.Get("ExportPools.DoneTitle") : LocalizationService.Get("ExportPools.FailedTitle"),
                MessageBoxButton.OK,
                ExportedCount > 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);

            if (ExportedCount > 0) DialogResult = true;
        }

        private void SetBusy(bool busy, int total)
        {
            _busy = busy;
            BtnExport.IsEnabled = !busy;
            BtnCancel.IsEnabled = !busy;
            BtnSelectAll.IsEnabled = !busy;
            BtnSelectNone.IsEnabled = !busy;

            Progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            TxtStatus.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            Progress.Value = busy ? 0 : 0;
            TxtStatus.Text = busy ? LocalizationService.Get("ExportPools.Preparing") : "";

            if (!busy) UpdateCount();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            DialogResult = false;
        }
    }
}
