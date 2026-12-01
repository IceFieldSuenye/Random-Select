using System;
using System.IO;
using System.Linq;
using System.Windows;
using Microsoft.Win32;

namespace RandomDrawer
{
    /// <summary>
    /// 复制卡池：输入新名称并选择复制到的位置。
    /// </summary>
    public partial class CopyPoolDialog : FloatingDialogBase
    {
        public string PoolName { get; private set; } = "";
        public string TargetDir { get; private set; } = "";

        public CopyPoolDialog(string suggestedName, string defaultDir)
        {
            InitializeComponent();

            TxtName.Text = suggestedName ?? "";

            try
            {
                foreach (var dir in App.SearchDirectories)
                {
                    if (string.IsNullOrWhiteSpace(dir)) continue;
                    if (!App.IsValidDirectoryPath(dir)) continue;
                    ComboTarget.Items.Add(dir);
                }
            }
            catch { }

            ComboTarget.Text = defaultDir ?? "";

            Loaded += (s, e) =>
            {
                try
                {
                    TxtName.Focus();
                    TxtName.SelectAll();
                }
                catch { }
            };
        }

        private void Browse_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFolderDialog
            {
                Title = LocalizationService.Get("CopyPool.ChooseTargetTitle"),
                Multiselect = false
            };

            string current = (ComboTarget.Text ?? "").Trim();
            if (!string.IsNullOrEmpty(current) && Directory.Exists(current))
                dialog.InitialDirectory = current;

            if (dialog.ShowDialog(OwnerWindow) == true)
                ComboTarget.Text = dialog.FolderName;
        }

        private void Ok_Click(object sender, RoutedEventArgs e)
        {
            string name = (TxtName.Text ?? "").Trim();
            string dir = (ComboTarget.Text ?? "").Trim().Trim('"');

            if (string.IsNullOrWhiteSpace(name))
            {
                CustomMessageBox.Show(OwnerWindow, LocalizationService.Get("CopyPool.EmptyName"), LocalizationService.Get("Dialogs.Common.Title.Info"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                CustomMessageBox.Show(OwnerWindow,
                    LocalizationService.Format("CopyPool.InvalidNameFormat", PoolTextRules.InvalidFileNameCharsText),
                    LocalizationService.Get("CopyPool.InvalidNameTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (string.IsNullOrWhiteSpace(dir))
            {
                CustomMessageBox.Show(OwnerWindow, LocalizationService.Get("CopyPool.EmptyTarget"), LocalizationService.Get("Dialogs.Common.Title.Info"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            try { dir = Path.GetFullPath(dir); }
            catch
            {
                CustomMessageBox.Show(OwnerWindow, LocalizationService.Get("CopyPool.InvalidTarget"), LocalizationService.Get("Dialogs.Common.Title.Info"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (!App.IsDirectoryWritable(dir))
            {
                CustomMessageBox.Show(OwnerWindow, LocalizationService.Get("CopyPool.TargetNotWritable"), LocalizationService.Get("Dialogs.Common.Title.Info"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            PoolName = name;
            TargetDir = dir;
            DialogResult = true;
        }

        private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
    }
}
