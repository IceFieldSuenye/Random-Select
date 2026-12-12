using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace RandomDrawer
{
    /// <summary>
    /// 更换音乐（3.82.0-Snapshot-9）：列出资源文件夹内的全部音乐，供用户选择要切换的曲目。
    /// 由「选项 → 常规 → 正在播放」旁的「更换」按钮打开。
    /// </summary>
    public partial class MusicSelectDialog : FloatingDialogBase
    {
        private sealed class TrackRow
        {
            public string RelativePath { get; set; } = "";
            public string Title { get; set; } = "";
            public string Subtitle { get; set; } = "";
            public bool IsPlaying { get; set; }
        }

        private readonly List<TrackRow> _rows = new List<TrackRow>();

        /// <summary>用户确认后要切换到的曲目（相对资源文件夹的路径）。</summary>
        public string SelectedPath { get; private set; } = "";

        public MusicSelectDialog()
        {
            InitializeComponent();

            Loaded += (s, e) =>
            {
                try { Keyboard.ClearFocus(); } catch { }
            };

            LoadTracks();
        }

        private void LoadTracks()
        {
            try
            {
                string resourcesDir = (App.ResourcesDir ?? "").Trim();
                string current = (App.LastMusicPath ?? "").Trim();
                List<string> tracks = MusicLibrary.Enumerate(resourcesDir);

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

                ListTracks.ItemsSource = _rows;
                EmptyPanel.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

                TrackRow? playing = _rows.FirstOrDefault(r => r.IsPlaying);
                if (playing != null)
                {
                    ListTracks.SelectedItem = playing;
                    ListTracks.ScrollIntoView(playing);
                }
                else if (_rows.Count > 0)
                {
                    ListTracks.SelectedIndex = 0;
                }
            }
            catch (Exception ex)
            {
                RuntimeLog.Error(ex, "加载更换音乐列表失败");
            }
        }

        private void ListTracks_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (ListTracks.SelectedItem is TrackRow) Ok_Click(sender, e);
        }

        private void Ok_Click(object sender, RoutedEventArgs e)
        {
            if (ListTracks.SelectedItem is not TrackRow row)
            {
                CustomMessageBox.Show(OwnerWindow,
                    LocalizationService.Get("Options.Sound.SelectEmpty"),
                    LocalizationService.Get("Dialogs.Common.Title.Info"),
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            SelectedPath = row.RelativePath;
            DialogResult = true;
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }
}
