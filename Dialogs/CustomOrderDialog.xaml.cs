using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RandomDrawer
{
    /// <summary>
    /// 3.81：自定义排序。左侧是「已排序」（按 Order 升序），右侧是「全部卡池」里还没排序的。
    /// 点右侧卡片追加到左侧末尾；左侧可上移 / 下移 / 移出；确定时写 pool_list.ini 的 Order。
    /// </summary>
    public partial class CustomOrderDialog : FloatingDialogBase
    {
        private static readonly HashSet<string> VideoExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".avi", ".mkv", ".mov", ".wmv", ".m4v", ".webm", ".flv", ".mpg", ".mpeg" };

        private readonly List<PoolInfo> _sorted = new List<PoolInfo>();
        private readonly List<PoolInfo> _unsorted = new List<PoolInfo>();
        private readonly IReadOnlyDictionary<string, PoolListMeta> _meta;

        private string _selectedDir = "";

        public CustomOrderDialog(List<PoolInfo> pools, Dictionary<string, PoolListMeta> meta)
        {
            InitializeComponent();

            _meta = meta ?? new Dictionary<string, PoolListMeta>();

            var snapshot = (pools ?? new List<PoolInfo>())
                .Where(p => p != null && !string.IsNullOrEmpty(p.Dir))
                .ToList();

            _sorted.AddRange(snapshot
                .Select(p => (Pool: p, Meta: PoolListMeta.Find(_meta, p.Dir)))
                .Where(x => x.Meta != null && x.Meta.Order > 0)
                .OrderBy(x => x.Meta.Order)
                .ThenBy(x => x.Pool.Name ?? x.Pool.UniqueName ?? "", StringComparer.CurrentCulture)
                .Select(x => x.Pool));

            _unsorted.AddRange(snapshot
                .Select(p => (Pool: p, Meta: PoolListMeta.Find(_meta, p.Dir)))
                .Where(x => x.Meta == null || x.Meta.Order <= 0)
                .OrderBy(x => x.Pool.Name ?? x.Pool.UniqueName ?? "", StringComparer.CurrentCulture)
                .Select(x => x.Pool));

            RefreshAll();

            Loaded += (s, e) =>
            {
                try
                {
                    if (ListSorted.Items.Count > 0) ListSorted.SelectedIndex = 0;
                }
                catch { }
            };
        }

        // ------------------------------------------------------------------
        // 刷新
        // ------------------------------------------------------------------
        private void RefreshAll()
        {
            RefreshSortedList();
            RefreshAllPanel();
            RefreshCounts();
        }

        private void RefreshSortedList()
        {
            ListSorted.Items.Clear();

            if (_sorted.Count == 0)
            {
                var empty = new ListBoxItem
                {
                    Content = new TextBlock
                    {
                        Text = LocalizationService.Get("Main.PoolCustom.EmptyLeft"),
                        FontSize = 13,
                        Foreground = ThemeManager.GetBrush("Fg_888888"),
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(2, 12, 2, 12),
                    },
                    IsEnabled = false,
                    Focusable = false,
                };
                ListSorted.Items.Add(empty);
                BtnMoveUp.IsEnabled = false;
                BtnMoveDown.IsEnabled = false;
                BtnRemoveSorted.IsEnabled = false;
                return;
            }

            int selectedIndex = -1;
            for (int i = 0; i < _sorted.Count; i++)
            {
                if (!string.IsNullOrEmpty(_selectedDir)
                    && string.Equals(_sorted[i].Dir, _selectedDir, StringComparison.OrdinalIgnoreCase))
                    selectedIndex = i;

                var item = new ListBoxItem
                {
                    Content = BuildSortedRow(_sorted[i], i + 1),
                    Tag = _sorted[i],
                    Height = 44,
                    Padding = new Thickness(4, 2, 4, 2),
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                };
                ListSorted.Items.Add(item);
            }

            if (selectedIndex >= 0) ListSorted.SelectedIndex = selectedIndex;
            UpdateMoveButtons();
        }

        private UIElement BuildSortedRow(PoolInfo pool, int number)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var numberText = new TextBlock
            {
                Text = number.ToString(),
                FontSize = 12,
                Foreground = ThemeManager.GetBrush("Fg_888888"),
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Right,
                Margin = new Thickness(0, 0, 8, 0),
            };
            Grid.SetColumn(numberText, 0);
            grid.Children.Add(numberText);

            var thumb = BuildThumbBorder(pool, 36, 4);
            thumb.Margin = new Thickness(0, 0, 8, 0);
            thumb.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(thumb, 1);
            grid.Children.Add(thumb);

            var name = new TextBlock
            {
                Text = pool.UniqueName ?? "",
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = ThemeManager.GetBrush("Fg_333333"),
            };
            Grid.SetColumn(name, 2);
            grid.Children.Add(name);

            var marks = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var meta = PoolListMeta.Find(_meta, pool.Dir);
            if (meta != null && meta.Starred)
            {
                marks.Children.Add(new TextBlock
                {
                    Text = "\uE735",
                    FontFamily = App.IconFontFamily,
                    FontSize = 12,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = ThemeManager.GetBrush("Fl_0078D7"),
                    Margin = new Thickness(6, 0, 0, 0),
                });
            }
            if (pool.IsLocked)
            {
                marks.Children.Add(new TextBlock
                {
                    Text = "\uE72E",
                    FontFamily = App.IconFontFamily,
                    FontSize = 12,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = ThemeManager.GetBrush("Fg_888888"),
                    Margin = new Thickness(6, 0, 0, 0),
                });
            }
            Grid.SetColumn(marks, 3);
            grid.Children.Add(marks);

            return grid;
        }

        private void RefreshAllPanel()
        {
            PanelAll.Children.Clear();

            if (_unsorted.Count == 0)
            {
                PanelAll.Children.Add(new TextBlock
                {
                    Text = LocalizationService.Get("Main.PoolCustom.EmptyRight"),
                    FontSize = 13,
                    Foreground = ThemeManager.GetBrush("Fg_888888"),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(2, 12, 2, 2),
                    Width = 300,
                });
                return;
            }

            foreach (var pool in _unsorted)
                PanelAll.Children.Add(BuildAllCard(pool));
        }

        private Button BuildAllCard(PoolInfo pool)
        {
            var host = new Grid();
            host.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            host.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var thumb = BuildThumbBorder(pool, 0, 6);
            thumb.Margin = new Thickness(4, 4, 4, 0);
            Grid.SetRow(thumb, 0);
            host.Children.Add(thumb);

            var name = new TextBlock
            {
                Text = pool.UniqueName ?? "",
                FontSize = 12,
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(4, 2, 4, 4),
                Foreground = ThemeManager.GetBrush("Fg_333333"),
            };
            Grid.SetRow(name, 1);
            host.Children.Add(name);

            var btn = new Button
            {
                Width = 96,
                Height = 84,
                Margin = new Thickness(0, 0, 8, 8),
                Padding = new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch,
                Background = ThemeManager.GetBrush("Bg_F0F0F0"),
                BorderBrush = ThemeManager.GetBrush("Bd_CCCCCC"),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                Content = host,
                Tag = pool,
                FocusVisualStyle = null,
            };
            btn.Click += (s, e) => MoveToSorted(pool);
            return btn;
        }

        private Border BuildThumbBorder(PoolInfo pool, double size, double radius)
        {
            var border = new Border
            {
                CornerRadius = new CornerRadius(radius),
                ClipToBounds = true,
                Background = ThemeManager.GetBrush("Bg_F0F0F0"),
            };
            if (size > 0)
            {
                border.Width = size;
                border.Height = size;
            }

            BitmapSource thumb = LoadThumb(pool);
            if (thumb != null)
            {
                border.Background = new ImageBrush(thumb) { Stretch = Stretch.UniformToFill };
                return border;
            }

            string initial = (pool.UniqueName ?? "").Trim();
            border.Child = new TextBlock
            {
                Text = initial.Length > 0 ? initial.Substring(0, 1) : "",
                FontSize = size > 0 ? 14 : 18,
                Foreground = ThemeManager.GetBrush("Fg_666666"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            return border;
        }

        private static BitmapSource LoadThumb(PoolInfo pool)
        {
            try
            {
                string path = PoolCover.GetThumbDisplayPathForDisplay(pool.Dir);
                if (string.IsNullOrEmpty(path) && !string.IsNullOrEmpty(pool.CoverPath)) path = pool.CoverPath;
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
                if (VideoExts.Contains(Path.GetExtension(path))) return null;
                return ThumbCache.Get(path, 96);
            }
            catch { return null; }
        }

        private void RefreshCounts()
        {
            int total = _sorted.Count + _unsorted.Count;
            TxtSortedTitle.Text = LocalizationService.Format("Main.PoolCustom.SortedTitleFormat", _sorted.Count, total);
            TxtAllTitle.Text = LocalizationService.Format("Main.PoolCustom.AllTitleFormat", _unsorted.Count);
            TxtUnsorted.Text = _unsorted.Count > 0
                ? LocalizationService.Format("Main.PoolCustom.UnsortedFormat", _unsorted.Count)
                : "";
            BtnAutoFill.IsEnabled = _unsorted.Count > 0;
            UpdateMoveButtons();
        }

        private void UpdateMoveButtons()
        {
            int index = ListSorted.SelectedIndex;
            bool hasSelection = index >= 0 && index < _sorted.Count;
            BtnMoveUp.IsEnabled = hasSelection && index > 0;
            BtnMoveDown.IsEnabled = hasSelection && index < _sorted.Count - 1;
            BtnRemoveSorted.IsEnabled = hasSelection;
        }

        // ------------------------------------------------------------------
        // 交互
        // ------------------------------------------------------------------
        private void ListSorted_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            int index = ListSorted.SelectedIndex;
            if (index >= 0 && index < _sorted.Count) _selectedDir = _sorted[index].Dir;
            UpdateMoveButtons();
        }

        private void MoveToSorted(PoolInfo pool)
        {
            if (pool == null) return;
            if (!_unsorted.Remove(pool)) return;

            _sorted.Add(pool);
            _selectedDir = pool.Dir;
            RefreshAll();
        }

        private void MoveUp_Click(object sender, RoutedEventArgs e)
        {
            int index = ListSorted.SelectedIndex;
            if (index <= 0 || index >= _sorted.Count) return;

            var item = _sorted[index];
            _sorted.RemoveAt(index);
            _sorted.Insert(index - 1, item);
            _selectedDir = item.Dir;
            RefreshAll();
        }

        private void MoveDown_Click(object sender, RoutedEventArgs e)
        {
            int index = ListSorted.SelectedIndex;
            if (index < 0 || index >= _sorted.Count - 1) return;

            var item = _sorted[index];
            _sorted.RemoveAt(index);
            _sorted.Insert(index + 1, item);
            _selectedDir = item.Dir;
            RefreshAll();
        }

        private void Remove_Click(object sender, RoutedEventArgs e)
        {
            int index = ListSorted.SelectedIndex;
            if (index < 0 || index >= _sorted.Count) return;

            var pool = _sorted[index];
            _sorted.RemoveAt(index);
            _unsorted.Add(pool);
            _unsorted.Sort((a, b) => StringComparer.CurrentCulture.Compare(
                a.Name ?? a.UniqueName ?? "", b.Name ?? b.UniqueName ?? ""));
            _selectedDir = "";
            RefreshAll();
        }

        private void AutoFill_Click(object sender, RoutedEventArgs e) => AutoFill();

        private void AutoFill()
        {
            if (_unsorted.Count == 0) return;

            _unsorted.Sort((a, b) => StringComparer.CurrentCulture.Compare(
                a.Name ?? a.UniqueName ?? "", b.Name ?? b.UniqueName ?? ""));
            _sorted.AddRange(_unsorted);
            _unsorted.Clear();
            RefreshAll();
        }

        private void Done_Click(object sender, RoutedEventArgs e)
        {
            if (_unsorted.Count > 0)
            {
                var result = CustomMessageBox.ShowCustom(
                    OwnerWindow,
                    LocalizationService.Format("Main.PoolCustom.UnsortedConfirm", _unsorted.Count),
                    LocalizationService.Get("Main.PoolCustom.Title"),
                    LocalizationService.Get("Main.PoolCustom.AutoFillAndSave"), "\uE74E",
                    LocalizationService.Get("Main.PoolCustom.BackToSort"), "\uE72B",
                    MessageBoxImage.Question,
                    LocalizationService.Get("Main.Common.Cancel"));

                if (result == MessageBoxResult.Yes) AutoFill();
                else return;   // No = 返回继续排序；Cancel = 取消
            }

            SaveOrder();
        }

        private void SaveAndClose()
        {
            DialogResult = true;
        }

        private void SaveOrder()
        {
            try
            {
                var ordersByDir = new Dictionary<string, Dictionary<string, int>>(StringComparer.OrdinalIgnoreCase);
                var counters = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

                foreach (var pool in _sorted)
                {
                    string searchDir = Path.GetDirectoryName(pool.Dir) ?? "";
                    string folder = Path.GetFileName(pool.Dir);
                    if (searchDir.Length == 0 || folder.Length == 0) continue;

                    if (!ordersByDir.TryGetValue(searchDir, out var orders))
                    {
                        orders = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                        ordersByDir[searchDir] = orders;
                    }

                    int next = counters.TryGetValue(searchDir, out int last) ? last + 10 : 10;
                    counters[searchDir] = next;
                    orders[folder] = next;
                }

                bool ok = ordersByDir.Count > 0;
                foreach (var kv in ordersByDir)
                {
                    if (!PoolListState.SaveOrder(kv.Key, kv.Value)) ok = false;
                }

                if (!ok)
                {
                    CustomMessageBox.Show(OwnerWindow,
                        LocalizationService.Get("Main.PoolCustom.SaveFailed"),
                        LocalizationService.Get("Main.Common.Hint"),
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                SaveAndClose();
            }
            catch (Exception ex)
            {
                RuntimeLog.Error(ex, "自定义排序：保存失败");
                CustomMessageBox.Show(OwnerWindow,
                    LocalizationService.Get("Main.PoolCustom.SaveFailed"),
                    LocalizationService.Get("Main.Common.Hint"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }
}
