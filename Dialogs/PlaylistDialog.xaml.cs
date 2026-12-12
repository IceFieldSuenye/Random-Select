using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using RandomDrawer.Messaging;

namespace RandomDrawer
{
    /// <summary>
    /// 播放列表（3.82.0-Snapshot-9）：列出资源文件夹内的音频，支持单曲循环 / 列表循环 / 随机播放，
    /// 并可拖动音频文件或点「导入音乐」把音频复制到资源文件夹。
    /// 未指定资源文件夹时不打开本窗口（由调用方提示用户先创建或指定）。
    /// </summary>
    public partial class PlaylistDialog : FloatingDialogBase
    {
        private sealed class TrackRow : INotifyPropertyChanged
        {
            public string RelativePath { get; set; } = "";
            public string Title { get; set; } = "";
            public string Subtitle { get; set; } = "";

            private bool _isPlaying;
            public bool IsPlaying
            {
                get => _isPlaying;
                set
                {
                    if (_isPlaying == value) return;
                    _isPlaying = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsPlaying)));
                }
            }

            public event PropertyChangedEventHandler? PropertyChanged;
        }

        private List<TrackRow> _rows = new List<TrackRow>();
        private bool _suppressSelection;
        private Action<AppMessages.CurrentMusicChanged> _onCurrentMusicChanged = null!;

        public PlaylistDialog()
        {
            InitializeComponent();

            Loaded += (s, e) =>
            {
                try { Keyboard.ClearFocus(); } catch { }
            };

            // 3.82.0-Snapshot-11：主窗口播放失败会清空当前曲目并广播空路径，
            // 这里同步去掉「正在播放」标记，避免弹窗内仍显示这首实际播不出来的音乐。
            _onCurrentMusicChanged = OnCurrentMusicChanged;
            MessageBus.Subscribe(_onCurrentMusicChanged);
            Unloaded += (s, e) =>
            {
                try { MessageBus.Unsubscribe(_onCurrentMusicChanged); } catch { }
            };

            ReloadTracks();
            UpdateModeButtons();
            ApplyResourceDirState();
        }

        private void OnCurrentMusicChanged(AppMessages.CurrentMusicChanged msg)
        {
            try
            {
                Dispatcher.Invoke(new Action(() =>
                {
                    string path = msg?.Path ?? "";
                    _suppressSelection = true;
                    try
                    {
                        foreach (TrackRow row in _rows)
                            row.IsPlaying = string.Equals(row.RelativePath, path, StringComparison.OrdinalIgnoreCase);

                        if (path.Length == 0)
                            ListTracks.SelectedItem = null;
                    }
                    finally
                    {
                        _suppressSelection = false;
                    }
                }));
            }
            catch { }
        }

        private static string ResourcesDir => (App.ResourcesDir ?? "").Trim();

        // ================================================================
        // 列表
        // ================================================================

        private void ReloadTracks()
        {
            _suppressSelection = true;
            try
            {
                string resourcesDir = ResourcesDir;
                string current = (App.LastMusicPath ?? "").Trim();
                List<string> tracks = MusicLibrary.Enumerate(resourcesDir);

                _rows = new List<TrackRow>(tracks.Count);
                foreach (string track in tracks)
                {
                    string title = MusicLibrary.GetDisplayName(resourcesDir, track);
                    _rows.Add(new TrackRow
                    {
                        RelativePath = track,
                        Title = title,
                        Subtitle = MusicLibrary.GetSubtitle(resourcesDir, track, title),
                        IsPlaying = string.Equals(track, current, StringComparison.OrdinalIgnoreCase)
                    });
                }

                ListTracks.ItemsSource = null;
                ListTracks.ItemsSource = _rows;
                EmptyPanel.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                TxtCount.Text = _rows.Count == 0
                    ? ""
                    : LocalizationService.Format("Options.Sound.PlaylistCountFormat", _rows.Count);

                TrackRow? playing = _rows.FirstOrDefault(r => r.IsPlaying);
                if (playing != null)
                {
                    ListTracks.SelectedItem = playing;
                    ListTracks.ScrollIntoView(playing);
                }
                else
                {
                    ListTracks.SelectedIndex = -1;
                }
            }
            catch (Exception ex)
            {
                RuntimeLog.Error(ex, "加载播放列表失败");
            }
            finally
            {
                _suppressSelection = false;
            }
        }

        private void ListTracks_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressSelection) return;
            if (ListTracks.SelectedItem is TrackRow row)
                PlayTrack(row.RelativePath);
        }

        private void ListTracks_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (ListTracks.SelectedItem is TrackRow row)
                PlayTrack(row.RelativePath);
        }

        /// <summary>切换当前播放曲目：保存配置并通知主窗口换曲，弹窗保持打开。</summary>
        private void PlayTrack(string relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath)) return;
            if (!MusicLibrary.HasResourcesDir())
            {
                ShowNoResourceDirWarning();
                return;
            }

            App.LastMusicPath = relativePath;
            App.IsMusicEnabled = true;
            App.MusicPlaybackFailed = false;
            App.SaveSettings();

            foreach (TrackRow row in _rows)
                row.IsPlaying = string.Equals(row.RelativePath, relativePath, StringComparison.OrdinalIgnoreCase);

            MessageBus.Publish(new AppMessages.MusicSettingsChanged());
        }

        // ================================================================
        // 播放模式
        // ================================================================

        private void ModeSingle_Click(object sender, RoutedEventArgs e) => SetMode(MusicPlayMode.SingleLoop);

        private void ModeList_Click(object sender, RoutedEventArgs e) => SetMode(MusicPlayMode.ListLoop);

        private void ModeShuffle_Click(object sender, RoutedEventArgs e) => SetMode(MusicPlayMode.Shuffle);

        private void SetMode(MusicPlayMode mode)
        {
            App.MusicPlayMode = mode;
            App.SaveSettings();
            UpdateModeButtons();
            MessageBus.Publish(new AppMessages.MusicSettingsChanged());
        }

        private void UpdateModeButtons()
        {
            ApplyModeButton(BtnModeSingle, App.MusicPlayMode == MusicPlayMode.SingleLoop);
            ApplyModeButton(BtnModeList, App.MusicPlayMode == MusicPlayMode.ListLoop);
            ApplyModeButton(BtnModeShuffle, App.MusicPlayMode == MusicPlayMode.Shuffle);
        }

        private static void ApplyModeButton(Button? button, bool active)
        {
            if (button == null) return;
            button.SetResourceReference(Control.BackgroundProperty, active ? "Bg_CCE8FF" : "Bg_FFFFFF");
            button.SetResourceReference(Control.BorderBrushProperty, active ? "Bd_0078D7" : "Bd_D0D0D0");
            button.SetResourceReference(Control.ForegroundProperty, active ? "Fg_0078D7" : "Fg_333333");
            button.BorderThickness = new Thickness(1);
            button.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }

        // ================================================================
        // 导入音乐（按钮 + 拖放）
        // ================================================================

        private void Import_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureResourceDir()) return;

            var dialog = new OpenFileDialog
            {
                Title = LocalizationService.Get("Options.Sound.ImportAudioTitle"),
                Filter = LocalizationService.SafeFilter(LocalizationService.Get("Options.Sound.ImportAudioFilter")),
                Multiselect = true
            };

            if (dialog.ShowDialog(OwnerWindow) == true)
                ImportFiles(dialog.FileNames, fromDrop: false);
        }

        private void DropArea_DragOver(object sender, DragEventArgs e)
        {
            bool hasAudio = HasAudioFiles(e);
            e.Effects = hasAudio ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
            SetDropHighlight(hasAudio);
        }

        private void DropArea_DragLeave(object sender, DragEventArgs e)
        {
            SetDropHighlight(false);
        }

        private void DropArea_Drop(object sender, DragEventArgs e)
        {
            SetDropHighlight(false);
            if (!EnsureResourceDir()) return;

            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (paths != null) ImportFiles(paths, fromDrop: true);
            }
            e.Handled = true;
        }

        private static bool HasAudioFiles(DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (paths != null)
                {
                    return paths.Any(p => !string.IsNullOrWhiteSpace(p)
                                          && File.Exists(p)
                                          && MusicLibrary.IsAudioFile(p));
                }
            }
            return false;
        }

        private bool _dropHighlighted;

        private void SetDropHighlight(bool highlight)
        {
            if (_dropHighlighted == highlight) return;
            _dropHighlighted = highlight;
            try
            {
                DropArea.SetResourceReference(Border.BorderBrushProperty, highlight ? "Bd_0078D7" : "Bd_E5E7EB");
                DropArea.SetResourceReference(Border.BackgroundProperty, highlight ? "Bg_E5F3FF" : "Bg_FFFFFF");
            }
            catch { }
        }

        private void ImportFiles(IEnumerable<string> paths, bool fromDrop)
        {
            string resourcesDir = ResourcesDir;
            var sourceList = (paths ?? Enumerable.Empty<string>())
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .ToList();
            if (sourceList.Count == 0) return;

            var imported = new List<string>();
            var failed = new List<string>();
            int skippedDirectories = 0;

            foreach (string path in sourceList)
            {
                try
                {
                    if (Directory.Exists(path)) { skippedDirectories++; continue; }
                    if (!File.Exists(path)) continue;

                    string? relative = MusicLibrary.ImportFile(path, resourcesDir, out string error);
                    if (string.IsNullOrEmpty(relative))
                        failed.Add(Path.GetFileName(path) + "：" + (error ?? ""));
                    else
                        imported.Add(relative);
                }
                catch (Exception ex)
                {
                    failed.Add(Path.GetFileName(path) + "：" + ex.Message);
                }
            }

            ReloadTracks();

            if (imported.Count > 0)
            {
                RuntimeLog.Info($"导入音频：{imported.Count} 首 -> {resourcesDir}");
                TrackRow? first = _rows.FirstOrDefault(r =>
                    imported.Any(p => string.Equals(p, r.RelativePath, StringComparison.OrdinalIgnoreCase)));
                if (first != null)
                {
                    ListTracks.SelectedItem = first;
                    ListTracks.ScrollIntoView(first);
                }

                ToastNotification.ShowSuccess(OwnerWindow,
                    LocalizationService.Format("Options.Sound.ImportCountSuccessFormat", imported.Count));
            }

            if (failed.Count > 0)
            {
                string detail = string.Join("\n", failed.Take(12));
                if (failed.Count > 12)
                    detail += "\n" + LocalizationService.Format("Options.Sound.ImportMoreFormat", failed.Count - 12);
                CustomMessageBox.Show(OwnerWindow,
                    LocalizationService.Format("Options.Sound.ImportFailedFormat", detail),
                    LocalizationService.Get("Options.Sound.ImportFailedTitle"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (imported.Count == 0 && skippedDirectories == 0)
            {
                // 拖入的文件没有任何可识别的音频格式
                ToastNotification.ShowWarning(OwnerWindow,
                    fromDrop
                        ? LocalizationService.Get("Options.Sound.DropNoAudio")
                        : LocalizationService.Get("Options.Sound.UnsupportedAudio"));
            }
        }

        // ================================================================
        // 资源文件夹状态
        // ================================================================

        private bool EnsureResourceDir()
        {
            if (MusicLibrary.HasResourcesDir()) return true;
            ShowNoResourceDirWarning();
            return false;
        }

        private void ShowNoResourceDirWarning()
        {
            CustomMessageBox.Show(OwnerWindow,
                LocalizationService.Get("Options.Sound.NoResDirPlaylistHint"),
                LocalizationService.Get("Options.Sound.PlaylistNoResDirTitle"),
                MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void ApplyResourceDirState()
        {
            bool hasDir = MusicLibrary.HasResourcesDir();
            BtnImport.IsEnabled = hasDir;
            TxtHint.Text = hasDir
                ? LocalizationService.Get("Options.Sound.PlaylistHint")
                : LocalizationService.Get("Options.Sound.NoResDirPlaylistHint");
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }

        /// <summary>「完成」：关闭播放列表（与旧「关闭」行为一致）。</summary>
        private void Done_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }

        /// <summary>打开资源文件夹，便于用户直接在资源管理器里整理音频。</summary>
        private void OpenFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string dir = ResourcesDir;
                if (dir.Length == 0 || !Directory.Exists(dir))
                {
                    ShowNoResourceDirWarning();
                    return;
                }

                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"")
                {
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                CustomMessageBox.Show(OwnerWindow,
                    LocalizationService.Format("Options.Sound.OpenFolderFailedFormat", ex.Message),
                    LocalizationService.Get("Main.Common.Error"),
                    MessageBoxButton.OK, MessageBoxImage.Hand);
            }
        }

        /// <summary>重新扫描资源文件夹并刷新列表（保留当前播放曲目的高亮）。</summary>
        private void Refresh_Click(object sender, RoutedEventArgs e)
        {
            ReloadTracks();
            if (_rows.Count > 0)
                ToastNotification.ShowSuccess(OwnerWindow,
                    LocalizationService.Format("Options.Sound.RefreshDoneFormat", _rows.Count));
            else
                ToastNotification.ShowWarning(OwnerWindow, LocalizationService.Get("Options.Sound.NoAudio"));
        }
    }
}
