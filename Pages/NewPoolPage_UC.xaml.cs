using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using RandomDrawer.Messaging;

namespace RandomDrawer
{
    public partial class NewPoolPage_UC : UserControl, IConfirmLeave, IPageAnimation
    {
        private string _selectedCoverPath = "";
        public void PlayEnterAsReverseAnimation(Action onComplete) => PlayEnterAnimation(onComplete);
        private string _editPoolName = null;
        private string _poolAbsoluteDir = "";
        /// <summary>已验密的受保护池写凭据；未保护池为 null。</summary>
        private PoolWriteAccess _writeAccess = null;
        private bool _isSyncing = false;
        private bool _isCoverChanged = false;
        private bool _coverRemoved = false;
        private string _selectedOverlayPath = "";
        private bool _coverBlurBackground;
        private bool _coverRound;
        // 3.77.0-snapshot-14：新建卡池时还没有目录，编辑「默认封面」的结果只能先记在内存里，
        // 等 TrySavePool 真正创建出目录后再落盘（否则一保存就丢）。
        private bool _useDefaultCoverEdit;
        // 当前预览是否正在显示未编辑的默认封面；用于名称输入时即时同步封面上的卡池名。
        private bool _showingDefaultCoverName;

        // 本页封面预览的 GIF / 视频播放状态
        private GifPlayer _coverGifPlayer;
        private string _coverVideoPath = "";
        private bool _coverVideoOpening;

        public string CurrentTitle { get; private set; } = LocalizationService.Get("NewPool.Title.Manage");

        private string _advancedGachaTargetDir = "";
        private string _snapshotBeforeAdvanced = null;

        private string _stateSnapshotAtOpen = "";
        private string _stateSnapshotAtSave = "";

        private PersonalizationSettings _personalizationSettings = new PersonalizationSettings();
        private string _personalizationTargetDir = "";
        private string _snapshotBeforePersonalization = null;

        private static readonly HashSet<string> VideoExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".avi", ".mkv", ".mov", ".wmv", ".m4v", ".webm", ".flv", ".mpg", ".mpeg" };

        private static readonly HashSet<string> ImageExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".tiff", ".tif", ".ico", ".jfif" };

        private Action<AppMessages.OpenPoolEditor> _onOpenPoolEditor;
        private Action<AppMessages.AdvancedGachaFinished> _onAdvancedGachaFinished;
        private Action<AppMessages.PersonalizationFinished> _onPersonalizationFinished;
        private Action<AppMessages.UiOptionsChanged> _onUiOptionsChanged;

        private Action<AppMessages.CoverEditorFinished> _onCoverEditorFinished;

        public NewPoolPage_UC()
        {
            InitializeComponent();

            _onCoverEditorFinished = OnCoverEditorFinished;
            MessageBus.Subscribe(_onCoverEditorFinished);
            PreviewGrid.AutoGeneratingColumn += PreviewGrid_AutoGeneratingColumn;
            ResetForNew();

            _onOpenPoolEditor = OnOpenPoolEditor;
            _onAdvancedGachaFinished = OnAdvancedGachaFinished;
            _onPersonalizationFinished = OnPersonalizationFinished;
            _onUiOptionsChanged = OnUiOptionsChanged;

            MessageBus.Subscribe(_onOpenPoolEditor);
            MessageBus.Subscribe(_onAdvancedGachaFinished);
            MessageBus.Subscribe(_onPersonalizationFinished);
            MessageBus.Subscribe(_onUiOptionsChanged);

            if (CoverVideoPreview != null)
            {
                CoverVideoPreview.MediaOpened += CoverVideoPreview_MediaOpened;
                CoverVideoPreview.MediaEnded += CoverVideoPreview_MediaEnded;
                CoverVideoPreview.MediaFailed += CoverVideoPreview_MediaFailed;
            }

            Loaded += (s, e) =>
            {
                ApplyHideOptions();
                UpdateCoverPreview();
            };
            Unloaded += (s, e) =>
            {
                StopCoverGifPlayback();
                StopCoverVideoPlayback();
            };
        }

        /// <summary>是否从主界面右键菜单进入：决定进出动画方向。</summary>
        private bool _fromMainPage = true;

        // 导航栏由 MainWindow 负责从上到下滑入；
        // 主界面进入时页面内容从下往上淡入，其它入口（选项-卡池-编辑）沿用原来的横向滑入。
        public void PlayEnterAnimation(Action onComplete)
        {
            if (_fromMainPage) SlideInAnimationHelper.PlaySlideIn(this, 0, 60, onComplete);
            else SlideInAnimationHelper.PlaySlideIn(this, 60, 0, onComplete);
        }

        public void PlayExitAnimation(Action onComplete)
        {
            // 3.42：从有导航栏的页面返回主界面时，统一「整个页面向下淡出」
            SlideInAnimationHelper.PlaySlideOut(this, 0, 60, onComplete);
        }

        public string UnsavedLabel => CurrentTitle;

        public bool HasUnsavedChanges()
        {
            if (string.IsNullOrEmpty(_stateSnapshotAtOpen)) return false;
            string current = BuildStateSnapshot();
            return current != _stateSnapshotAtOpen && current != _stateSnapshotAtSave;
        }

        /// <summary>
        /// 离开前确认：有未保存修改时弹「保存 / 不保存 / 取消」三选。
        /// 保存 = 先保存再离开（保存失败或校验不通过则留在页面）；不保存 = 直接离开；取消 = 留在页面。
        /// </summary>
        public bool CanLeave()
        {
            if (!HasUnsavedChanges()) return true;

            var choice = CustomMessageBox.ShowSaveChanges(Window.GetWindow(this),
                LocalizationService.Get("NewPool.UnsavedMessage"));

            switch (choice)
            {
                case SaveChoice.Save:
                    return TrySavePool(false);
                case SaveChoice.Discard:
                    return true;
                default:
                    return false;
            }
        }

        private string BuildStateSnapshot()
        {
            string personalizationFingerprint = "";
            try { personalizationFingerprint = System.Text.Json.JsonSerializer.Serialize(_personalizationSettings); }
            catch { }

            return string.Format("Name={0}|Save={1}|Cover={2}|Removed={3}|Lock={4}|Text={5}|Pers={6}",
                PoolNameBox?.Text ?? "",
                SaveLocationBox?.Text ?? "",
                _selectedCoverPath ?? "",
                _coverRemoved ? "1" : "0",
                (ChkLock?.IsChecked == true) ? "1" : "0",
                InputBox?.Text ?? "",
                personalizationFingerprint);
        }

        private void ResetSnapshots()
        {
            string s = BuildStateSnapshot();
            _stateSnapshotAtOpen = s;
            _stateSnapshotAtSave = s;
            _snapshotBeforeAdvanced = null;
            _snapshotBeforePersonalization = null;
        }

        private void MarkSaved() => _stateSnapshotAtSave = BuildStateSnapshot();

        private void OnOpenPoolEditor(AppMessages.OpenPoolEditor msg)
        {
            if (msg == null) return;
            _fromMainPage = msg.FromMainPage;

            PoolWriteAccess? access = msg.Access;
            if (!string.IsNullOrEmpty(msg.PoolDir))
            {
                PoolProtectionInfo info = PoolProtection.Inspect(msg.PoolDir);
                // 受保护池必须带写凭据；旧版/损坏状态由统一入口处理（旧版会在这里迁移）。
                if (info.State != PoolProtectionState.Protected
                    || access == null)
                {
                    if (info.State != PoolProtectionState.None)
                    {
                        PoolWriteAccessResult accessResult = PoolProtectionService.RequireWriteAccess(
                            msg.PoolDir, LocalizationService.Get("Main.Locked.ActionEdit"),
                            Window.GetWindow(this));
                        if (!accessResult.Allowed) return;
                        // 旧版保护会在 RequireWriteAccess 内迁移并返回新凭据。
                        access = accessResult.Access;
                    }
                    else
                    {
                        access = null;
                    }
                }
            }
            else
            {
                access = null;
            }

            Dispatcher.Invoke(new Action(() =>
            {
                if (string.IsNullOrEmpty(msg.PoolDir)) ResetForNew();
                else LoadForEdit(msg.PoolDir);
                _writeAccess = access;
                MessageBus.Publish(new AppMessages.NavigateTo("Pool"));
            }));
        }

        private void OnAdvancedGachaFinished(AppMessages.AdvancedGachaFinished msg)
        {
            if (msg == null) return;
            bool matches = PathEquals(msg.PoolDir, _advancedGachaTargetDir) || PathEquals(msg.PoolDir, _poolAbsoluteDir);
            if (!matches) return;

            Dispatcher.Invoke(new Action(() =>
            {
                _advancedGachaTargetDir = "";
                if (_snapshotBeforeAdvanced != null)
                {
                    _stateSnapshotAtOpen = _snapshotBeforeAdvanced;
                    _snapshotBeforeAdvanced = null;
                }

                if (!msg.Saved) return;
                if (string.IsNullOrEmpty(_poolAbsoluteDir) && !string.IsNullOrEmpty(msg.PoolDir))
                    _poolAbsoluteDir = msg.PoolDir;

                string settingsFile = Path.Combine(_poolAbsoluteDir, "gacha_settings.ini");
                var afterSave = GachaSettings.LoadSettingsFromFile(settingsFile);
                if (afterSave != null && afterSave.Enabled)
                {
                    RemoveProbabilityColumnSilently();
                    UpdateActiveStrategyDisplay();
                    _isSyncing = true;
                    ChkProbability.IsChecked = true;
                    _isSyncing = false;
                    if (App.IsAdvancedVisible)
                        BtnAdvanced.Visibility = Visibility.Visible;
                }
                else
                {
                    ActiveStrategyPanel.Visibility = Visibility.Collapsed;
                    BtnAdvanced.Visibility = Visibility.Collapsed;
                    _isSyncing = true;
                    ChkProbability.IsChecked = false;
                    _isSyncing = false;
                }
            }));
        }

        private void OnPersonalizationFinished(AppMessages.PersonalizationFinished msg)
        {
            if (msg == null) return;
            Dispatcher.Invoke(new Action(() =>
            {
                if (_snapshotBeforePersonalization != null)
                {
                    _stateSnapshotAtOpen = _snapshotBeforePersonalization;
                    _snapshotBeforePersonalization = null;
                }
                _personalizationTargetDir = "";
                if (!msg.Ok) return;
                _personalizationSettings = msg.Settings ?? new PersonalizationSettings();
                UpdatePersonalizationButtonDisplay();
            }));
        }

        private void OnUiOptionsChanged(AppMessages.UiOptionsChanged msg)
        {
            Dispatcher.Invoke(new Action(() => ApplyHideOptions()));
        }

        private void ResetForNew()
        {
            _editPoolName = null;
            _poolAbsoluteDir = "";
            _writeAccess = null;
            _advancedGachaTargetDir = "";
            _snapshotBeforeAdvanced = null;
            _personalizationTargetDir = "";
            _snapshotBeforePersonalization = null;
            _selectedCoverPath = "";
            _selectedOverlayPath = "";
            _isCoverChanged = false;
            _coverRemoved = false;
            _coverRound = false;
            _coverBlurBackground = false;
            _isSyncing = false;

            CurrentTitle = LocalizationService.Get("NewPool.Title.New");
            _personalizationSettings = new PersonalizationSettings();

            PoolNameBox.Text = "";
            UpdateCoverButtonText();
            ChkLock.IsChecked = false;
            ActiveStrategyPanel.Visibility = Visibility.Collapsed;
            BtnAdvanced.Visibility = Visibility.Collapsed;

            // ★ 只使用现有配置路径作为默认保存位置，不在这里创建任何目录；
            //   真正创建发生在用户点击「创建」按钮时。
            string defaultParent = null;
            try
            {
                defaultParent = App.SearchDirectories.FirstOrDefault(d => App.IsValidDirectoryPath(d));
            }
            catch { }

            if (string.IsNullOrEmpty(defaultParent))
                defaultParent = Path.Combine(App.BaseDir, "SelectBox");
            SaveLocationBox.Text = defaultParent;

            _isSyncing = true;
            ChkProbability.IsChecked = false;
            _isSyncing = false;

            InputBox.Text = LocalizationService.Format("NewPool.DefaultInputFormat",
                PoolTextRules.ObjectHeader, PoolTextRules.CategoryHeader);
            InputBox_TextChanged(null, null);

            PopulateSaveLocationCombo();
            UpdateRemoveCoverButtonVisibility();
            UpdateCoverPreview();
            UpdatePersonalizationButtonDisplay();
            ApplyHideOptions();
            ResetSnapshots();
            UpdateModeButtons();
        }

        /// <summary>3.81：按当前模式更新底部按钮 —— 新建时「创建」(E710)，修改时「保存」(E74E) + 「收藏卡池」。</summary>
        private void UpdateModeButtons()
        {
            try
            {
                bool editing = _editPoolName != null;

                if (TxtCreateSaveIcon != null) TxtCreateSaveIcon.Text = editing ? "\uE74E" : "\uE710";
                if (TxtCreateSaveLabel != null)
                    TxtCreateSaveLabel.Text = LocalizationService.Get(editing ? "NewPool.Save" : "NewPool.Create");

                if (BtnStarPool != null)
                    BtnStarPool.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;

                UpdateStarButton();
            }
            catch { }
        }

        /// <summary>3.81：刷新「收藏卡池 / 取消收藏」按钮的图标与文案。</summary>
        private void UpdateStarButton()
        {
            try
            {
                if (BtnStarPool == null) return;

                string dir = _poolAbsoluteDir;
                if (_editPoolName == null || string.IsNullOrEmpty(dir))
                {
                    BtnStarPool.Visibility = Visibility.Collapsed;
                    return;
                }

                string parent = Path.GetDirectoryName(dir) ?? "";
                string folder = Path.GetFileName(dir);
                var states = PoolListState.Load(parent);
                bool starred = states.TryGetValue(folder, out var st) && st.Starred;

                if (TxtStarPoolIcon != null) TxtStarPoolIcon.Text = starred ? "\uE734" : "\uE735";
                if (TxtStarPoolLabel != null)
                    TxtStarPoolLabel.Text = LocalizationService.Get(starred ? "NewPool.UnstarPool" : "NewPool.StarPool");
            }
            catch { }
        }

        /// <summary>3.81：修改卡池页直接收藏 / 取消收藏（写卡池目录的 pool_list.ini，主界面列表同步刷新）。</summary>
        private void ToggleStar_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_editPoolName == null) return;

                string dir = _poolAbsoluteDir;
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;

                string parent = Path.GetDirectoryName(dir) ?? "";
                string folder = Path.GetFileName(dir);
                var states = PoolListState.Load(parent);
                bool starred = states.TryGetValue(folder, out var st) && st.Starred;

                if (!PoolListState.SetStarred(parent, folder, !starred))
                {
                    CustomMessageBox.Show(Window.GetWindow(this),
                        LocalizationService.Get("Main.PoolList.StarSaveFailed"),
                        LocalizationService.Get("Main.Common.Hint"),
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                UpdateStarButton();
                MessageBus.Publish(new AppMessages.PoolListChanged());

                string message = LocalizationService.Format(
                    starred ? "Main.Toast.PoolUnstarred" : "Main.Toast.PoolStarred",
                    _editPoolName ?? "");
                ToastNotification.ShowSuccess(Window.GetWindow(this), message);
            }
            catch (Exception ex)
            {
                RuntimeLog.Error(ex, "修改卡池：切换收藏失败");
            }
        }

        private void LoadForEdit(string poolDir)
        {
            _editPoolName = Path.GetFileName(poolDir);
            _poolAbsoluteDir = poolDir;
            _advancedGachaTargetDir = "";
            _snapshotBeforeAdvanced = null;
            _personalizationTargetDir = "";
            _snapshotBeforePersonalization = null;
            _selectedCoverPath = "";
            _selectedOverlayPath = "";
            _isCoverChanged = false;
            _coverRemoved = false;
            _coverRound = false;
            _coverBlurBackground = false;
            _isSyncing = false;

            CurrentTitle = LocalizationService.Get("NewPool.Title.Edit");
            string displayName = PoolProtection.GetDisplayName(poolDir);
            PoolNameBox.Text = string.IsNullOrEmpty(displayName) ? _editPoolName : displayName;

            string parentDir = Path.GetDirectoryName(poolDir);
            if (App.IsValidDirectoryPath(parentDir)) SaveLocationBox.Text = parentDir;
            else
            {
                string defaultParent = App.SearchDirectories.FirstOrDefault(d =>
                    App.IsValidDirectoryPath(d));
                if (string.IsNullOrEmpty(defaultParent)) defaultParent = Path.Combine(App.BaseDir, "SelectBox");
                SaveLocationBox.Text = defaultParent;
            }

            try { if (PoolArchive.NeedsUnpack(poolDir)) PoolArchive.UnpackFromArchive(poolDir); } catch { }

            bool hasLockFile = File.Exists(Path.Combine(_poolAbsoluteDir, "data.lock"));
            try
            {
                InputBox.Text = PoolArchive.ReadDataTxtFromArchive(_poolAbsoluteDir) ?? "";
            }
            catch { InputBox.Text = ""; }
            ChkLock.IsChecked = hasLockFile;

            try
            {
                string persFile = Path.Combine(_poolAbsoluteDir, "personalization.json");
                if (File.Exists(persFile))
                {
                    var loaded = PersonalizationSettings.Load(persFile);
                    _personalizationSettings = PoolArchive.ExpandAssetPaths(loaded, _poolAbsoluteDir);
                }
                else _personalizationSettings = new PersonalizationSettings();
            }
            catch { _personalizationSettings = new PersonalizationSettings(); }

            bool hasStrategy = HasActiveGachaStrategy();
            bool hasProbColumn = HasProbabilityColumn();

            if (hasStrategy || hasProbColumn)
            {
                _isSyncing = true;
                ChkProbability.IsChecked = true;
                _isSyncing = false;
                if (App.IsAdvancedVisible)
                    BtnAdvanced.Visibility = Visibility.Visible;
                if (hasStrategy) UpdateActiveStrategyDisplay();
            }
            else
            {
                _isSyncing = true;
                ChkProbability.IsChecked = false;
                _isSyncing = false;
                BtnAdvanced.Visibility = Visibility.Collapsed;
                ActiveStrategyPanel.Visibility = Visibility.Collapsed;
            }

            InputBox_TextChanged(null, null);

            UpdateCoverButtonText();
            try
            {
                // ★ 编辑封面要用「原封面文件」，不能用 cover_preview.png（原图 + 批注的合成图）：
                //   否则保存时会把合成图当成新封面，批注被烤进底图、越存越糊。
                string originalCover = PoolCover.GetOriginalCoverPathForDisplay(_poolAbsoluteDir);
                if (string.IsNullOrEmpty(originalCover))
                {
                    var covers = PoolCover.GetCoverFilesForDisplay(_poolAbsoluteDir);
                    originalCover = covers.Length > 0 ? covers[0] : "";
                }
                if (!string.IsNullOrEmpty(originalCover))
                {
                    _selectedCoverPath = originalCover;
                    _selectedOverlayPath = PoolCover.GetOverlayPathForDisplay(_poolAbsoluteDir);
                    UpdateCoverButtonText();
                }

                // 「圆角封面 / 模糊背景」两个标记跟着卡池走，编辑页打开时要能看到当前状态
                _coverRound = PoolCover.IsRoundCover(_poolAbsoluteDir);
                _coverBlurBackground = PoolCover.IsBlurBackground(_poolAbsoluteDir);
            }
            catch { }

            PopulateSaveLocationCombo();
            UpdateRemoveCoverButtonVisibility();
            UpdateCoverPreview();
            UpdatePersonalizationButtonDisplay();
            ApplyHideOptions();
            ResetSnapshots();
            UpdateModeButtons();
        }

        private void ApplyHideOptions()
        {
            if (!App.IsProbabilityVisible)
            {
                ProbabilityOption.Visibility = Visibility.Collapsed;
                // ★ 修复：不再强制勾选概率，也不再重建文本加入概率列
                // 以保持底层数据逻辑和用户原样数据不被篡改，防止未知的校验报错
            }
            else
            {
                ProbabilityOption.Visibility = Visibility.Visible;
            }

            if (!App.IsAdvancedVisible)
            {
                BtnAdvanced.Visibility = Visibility.Collapsed;
            }
            else if (ChkProbability.IsChecked == true)
            {
                BtnAdvanced.Visibility = Visibility.Visible;
            }
        }

        private void PopulateSaveLocationCombo()
        {
            try
            {
                string currentText = SaveLocationBox.Text;
                SaveLocationBox.Items.Clear();
                foreach (var dir in App.SearchDirectories)
                {
                    if (string.IsNullOrWhiteSpace(dir)) continue;
                    if (!App.IsValidDirectoryPath(dir)) continue;
                    SaveLocationBox.Items.Add(dir);
                }
                SaveLocationBox.Text = currentText;
            }
            catch { }
        }

        /// <summary>当前是否已有封面（添加过自定义封面，或编辑过默认封面）。</summary>
        private bool HasAnyCover()
        {
            if (_coverRemoved) return false;
            if (!string.IsNullOrEmpty(_selectedCoverPath) && File.Exists(_selectedCoverPath)) return true;
            if (_useDefaultCoverEdit) return true;
            if (!string.IsNullOrEmpty(_poolAbsoluteDir) && Directory.Exists(_poolAbsoluteDir))
            {
                try
                {
                    if (PoolCover.HasDefaultCoverEdit(_poolAbsoluteDir)) return true;
                    if (PoolCover.GetCoverFilesForDisplay(_poolAbsoluteDir).Length > 0) return true;
                }
                catch { }
            }
            return false;
        }

        private void UpdateRemoveCoverButtonVisibility()
        {
            if (BtnRemoveCover == null) return;
            BtnRemoveCover.Visibility = HasAnyCover() ? Visibility.Visible : Visibility.Collapsed;
        }

        private void RemoveCover_Click(object sender, RoutedEventArgs e)
        {
            var r = CustomMessageBox.Show(Window.GetWindow(this),
                LocalizationService.Get("NewPool.RemoveCoverConfirm"),
                LocalizationService.Get("NewPool.RemoveCoverTitle"), MessageBoxButton.YesNo, MessageBoxImage.Question, yesText: LocalizationService.Get("NewPool.Delete"), noText: LocalizationService.Get("NewPool.Cancel"), yesIcon: "\uE74D");
            if (r != MessageBoxResult.Yes) return;

            _selectedCoverPath = "";
            _selectedOverlayPath = "";
            _useDefaultCoverEdit = false;
            _coverRemoved = true;
            _isCoverChanged = true;
            UpdateCoverButtonText();
            UpdateRemoveCoverButtonVisibility();
            UpdateCoverPreview();
        }

        private bool HasPersonalizationContent()
        {
            var s = _personalizationSettings;
            if (s == null) return false;

            if (s.SoundMode != SoundMode.None) return true;
            if (s.AnimationMode != AnimationMode.Full) return true;
            if (s.EffectiveBackgroundMode != BackgroundMode.Default) return true;
            if (!string.IsNullOrEmpty(s.BackgroundImage)) return true;
            if (!string.IsNullOrEmpty(s.GlobalSoundFile) && s.SoundMode == SoundMode.Global) return true;
            if (s.Items != null && s.Items.Count > 0) return true;
            return false;
        }

        private void UpdatePersonalizationButtonDisplay()
        {
            if (TxtPersonalizationStatus == null || TxtPersonalizationStatusIcon == null
                || PersonalizationStatus == null) return;
            int count = _personalizationSettings?.Items?.Count(i => i != null &&
                        (!string.IsNullOrEmpty(i.ColorHex)
                         || !string.IsNullOrEmpty(i.AvatarFile)
                         || !string.IsNullOrEmpty(i.IllustrationFile)
                         || !string.IsNullOrEmpty(i.SoundFile))) ?? 0;
            bool hasAnyConfig = _personalizationSettings != null &&
                (_personalizationSettings.SoundMode != SoundMode.None
                 || _personalizationSettings.EffectiveBackgroundMode != BackgroundMode.Default
                 || !string.IsNullOrEmpty(_personalizationSettings.BackgroundImage)
                 || _personalizationSettings.AnimationMode != AnimationMode.Full
                 || count > 0);

            if (hasAnyConfig)
            {
                // 3.82.2-Snapshot-9：有任意自定义设置（含仅全局声音 / 背景 / 动画）时，
                // 也要显示具体对象数量；此前 count=0 会回退为不带数字的「已自定义」。
                TxtPersonalizationStatus.Text = LocalizationService.Format("NewPool.PersonalizedFormat", count);
                TxtPersonalizationStatusIcon.Text = "\uE73E";
                PersonalizationStatus.Visibility = Visibility.Visible;
            }
            else
            {
                PersonalizationStatus.Visibility = Visibility.Collapsed;
            }
        }

        private void BtnPersonalization_Click(object sender, RoutedEventArgs e)
        {
            var dtView = PreviewGrid.ItemsSource as DataView;
            if (dtView == null || dtView.Table.Rows.Count == 0)
            {
                CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Get("NewPool.EmptyDrawTarget"), LocalizationService.Get("NewPool.WarningTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            DataTable dt = dtView.Table;
            if (dt.Columns.Count == 0) return;
            string objectColumn = dt.Columns[0].ColumnName;

            var objectNames = new List<string>();
            foreach (DataRow row in dt.Rows)
            {
                string name = (row[objectColumn]?.ToString() ?? "").Trim();
                if (!string.IsNullOrEmpty(name) && !objectNames.Contains(name))
                    objectNames.Add(name);
            }

            if (objectNames.Count == 0)
            {
                CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Get("NewPool.EmptyDrawTargetShort"), LocalizationService.Get("NewPool.WarningTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var otherHeaders = new List<string>();
            for (int i = 1; i < dt.Columns.Count; i++)
            {
                string h = dt.Columns[i].ColumnName;
                if (PoolTextRules.IsProbabilityHeader(h)) continue;
                otherHeaders.Add(h);
            }

            var otherValues = new Dictionary<string, Dictionary<string, string>>();
            foreach (DataRow row in dt.Rows)
            {
                string name = (row[objectColumn]?.ToString() ?? "").Trim();
                if (string.IsNullOrEmpty(name)) continue;
                if (!otherValues.ContainsKey(name)) otherValues[name] = new Dictionary<string, string>();
                for (int i = 1; i < dt.Columns.Count; i++)
                {
                    string h = dt.Columns[i].ColumnName;
                    if (PoolTextRules.IsProbabilityHeader(h)) continue;
                    otherValues[name][h] = (row[h]?.ToString() ?? "").Trim();
                }
            }

            string targetPoolDir = _poolAbsoluteDir;
            if (string.IsNullOrEmpty(targetPoolDir))
            {
                string poolName = (PoolNameBox.Text ?? "").Trim();
                string saveLocation = (SaveLocationBox.Text ?? "").Trim();
                if (!string.IsNullOrEmpty(poolName) && !string.IsNullOrEmpty(saveLocation) && App.IsValidDirectoryPath(saveLocation))
                    targetPoolDir = Path.Combine(EnsureSelectBoxSuffix(saveLocation), poolName);
                else targetPoolDir = Path.Combine(App.AppDataDir, "_temp_personalization");
            }

            _personalizationTargetDir = targetPoolDir;
            _snapshotBeforePersonalization = _stateSnapshotAtOpen;
            _stateSnapshotAtOpen = BuildStateSnapshot();

            MessageBus.Publish(new AppMessages.OpenPersonalization(
                objectNames, otherHeaders, otherValues,
                _personalizationSettings?.Clone() ?? new PersonalizationSettings(),
                targetPoolDir, _writeAccess));
            MessageBus.Publish(new AppMessages.NavigateTo("Personalization"));
        }

        private static string NormalizePath(string p)
        {
            if (string.IsNullOrWhiteSpace(p)) return "";
            try { return Path.GetFullPath(p).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
            catch { return p.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
        }

        private static bool PathEquals(string a, string b) => string.Equals(NormalizePath(a), NormalizePath(b), StringComparison.OrdinalIgnoreCase);

        private static string EnsureSelectBoxSuffix(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return path;
            try
            {
                string trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (trimmed.Length == 2 && trimmed[1] == ':') trimmed += Path.DirectorySeparatorChar;
                if (string.IsNullOrEmpty(trimmed)) return path;
                string leaf = Path.GetFileName(trimmed);
                if (string.Equals(leaf, "SelectBox", StringComparison.OrdinalIgnoreCase)) return trimmed;
                return Path.Combine(trimmed, "SelectBox");
            }
            catch { return path; }
        }

        private static void EnsureSearchDirectory(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return;
            if (!App.IsValidDirectoryPath(dir)) return;
            try
            {
                string normalized = NormalizePath(dir);
                foreach (var existing in App.SearchDirectories)
                    if (PathEquals(existing, normalized)) return;
                App.SearchDirectories.Add(dir);
                App.SaveSettings();
            }
            catch { }
        }

        private static bool TryMoveDirectory(string sourceDir, string destDir, out string errorMsg)
        {
            errorMsg = null;
            try { Directory.Move(sourceDir, destDir); return true; } catch { }
            bool copyOk = false;
            try { CopyDirectoryRecursive(sourceDir, destDir); copyOk = true; }
            catch (Exception ex)
            {
                try { if (Directory.Exists(destDir)) Directory.Delete(destDir, true); } catch { }
                errorMsg = LocalizationService.Format("NewPool.MovePoolFailed", ex.Message);
                return false;
            }
            if (copyOk) { try { Directory.Delete(sourceDir, true); } catch { } }
            return true;
        }

        private static void CopyDirectoryRecursive(string sourceDir, string destDir)
        {
            Directory.CreateDirectory(destDir);
            foreach (var file in Directory.GetFiles(sourceDir))
                File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)), true);
            foreach (var subDir in Directory.GetDirectories(sourceDir))
                CopyDirectoryRecursive(subDir, Path.Combine(destDir, Path.GetFileName(subDir)));
        }

        private void BrowseSaveLocation_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFolderDialog { Title = LocalizationService.Get("NewPool.ChooseSaveFolder"), Multiselect = false };
            string cur = (SaveLocationBox.Text ?? "").Trim();
            if (Directory.Exists(cur)) { try { dlg.InitialDirectory = cur; } catch { } }
            if (dlg.ShowDialog() != true) return;

            string newDir = dlg.FolderName;
            if (string.IsNullOrWhiteSpace(newDir)) return;
            newDir = EnsureSelectBoxSuffix(newDir);

            if (!App.IsValidDirectoryPath(newDir))
            {
                CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Format("NewPool.InvalidDir", newDir), LocalizationService.Get("NewPool.InvalidDirTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (!App.IsDirectoryWritable(newDir))
            {
                CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Format("NewPool.NotWritable", newDir), LocalizationService.Get("NewPool.NotWritableTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            SaveLocationBox.Text = newDir;
        }

        private bool HasActiveGachaStrategy()
        {
            try
            {
                if (string.IsNullOrEmpty(_poolAbsoluteDir)) return false;
                string file = Path.Combine(_poolAbsoluteDir, "gacha_settings.ini");
                if (!File.Exists(file)) return false;
                var s = GachaSettings.LoadSettingsFromFile(file);
                return s != null && s.Enabled;
            }
            catch { return false; }
        }

        private void UpdateActiveStrategyDisplay()
        {
            try
            {
                if (string.IsNullOrEmpty(_poolAbsoluteDir)) return;
                string file = Path.Combine(_poolAbsoluteDir, "gacha_settings.ini");
                if (File.Exists(file))
                {
                    var s = GachaSettings.LoadSettingsFromFile(file);
                    if (s != null && s.Enabled)
                    {
                        TxtActiveStrategy.Text = LocalizationService.Format("NewPool.AdvancedEnabledFormat", RandomDrawer.LocalizationService.PresetDisplayName(s.PresetName));
                        ActiveStrategyPanel.Visibility = Visibility.Visible;
                        return;
                    }
                }
                ActiveStrategyPanel.Visibility = Visibility.Collapsed;
            }
            catch { ActiveStrategyPanel.Visibility = Visibility.Collapsed; }
        }

        private bool HasProbabilityColumn()
        {
            var lines = InputBox.Text.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length == 0) return false;
            var firstLineParts = lines[0].Split(new[] { ' ', '\t', '\u3000' }, StringSplitOptions.RemoveEmptyEntries);
            return firstLineParts.Any(PoolTextRules.IsProbabilityHeader);
        }

        private Dictionary<string, List<string>> BuildCategoryMap()
        {
            var map = new Dictionary<string, List<string>>();
            var dtView = PreviewGrid.ItemsSource as DataView;
            if (dtView == null) return map;
            DataTable dt = dtView.Table;
            string categoryColumn = null;
            foreach (DataColumn column in dt.Columns)
            {
                if (PoolTextRules.IsCategoryHeader(column.ColumnName)) { categoryColumn = column.ColumnName; break; }
            }
            if (categoryColumn == null) return map;
            string objectColumn = dt.Columns[0].ColumnName;
            foreach (DataRow row in dt.Rows)
            {
                string category = row[categoryColumn]?.ToString() ?? "";
                string obj = row[objectColumn]?.ToString() ?? "";
                if (string.IsNullOrEmpty(category) || string.IsNullOrEmpty(obj)) continue;
                if (!map.ContainsKey(category)) map[category] = new List<string>();
                if (!map[category].Contains(obj)) map[category].Add(obj);
            }
            return map;
        }

        private string LoadOriginalPoolContent()
        {
            try
            {
                if (string.IsNullOrEmpty(_poolAbsoluteDir)) return null;
                return PoolArchive.ReadDataTxtFromArchive(_poolAbsoluteDir);
            }
            catch { }
            return null;
        }

        private string NormalizeContent(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("\r\n", "\n").Replace("\r", "\n").Trim();
        }

        private bool HasPoolContentChanged()
        {
            string original = LoadOriginalPoolContent();
            if (original == null) return false;
            return NormalizeContent(StripProbColumn(original)) != NormalizeContent(StripProbColumn(InputBox.Text));
        }

        private string StripProbColumn(string content)
        {
            if (string.IsNullOrEmpty(content)) return content;
            try
            {
                var lines = content.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None).ToList();
                if (lines.Count == 0) return content;
                var firstLineParts = lines[0].Split(new[] { ' ', '\t', '\u3000' }, StringSplitOptions.RemoveEmptyEntries);
                int probIndex = Array.FindIndex(firstLineParts, PoolTextRules.IsProbabilityHeader);
                if (probIndex < 0) return content;
                var newLines = new List<string>();
                for (int i = 0; i < lines.Count; i++)
                {
                    var parts = lines[i].Split(new[] { ' ', '\t', '\u3000' }, StringSplitOptions.RemoveEmptyEntries).ToList();
                    if (probIndex >= 0 && probIndex < parts.Count) parts.RemoveAt(probIndex);
                    newLines.Add(string.Join(" ", parts));
                }
                return string.Join("\n", newLines);
            }
            catch { return content; }
        }

        private static string NormalizeObjectName(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            string s = value.Normalize(NormalizationForm.FormC).Trim();
            return s.Replace("\u200B", "").Replace("\uFEFF", "");
        }

        /// <summary>
        /// 检查表格内容里有没有会让数据错位的符号（|、Tab、空格、全角空格、换行）。
        /// 卡池数据用空格分隔列、历史记录用 | 和 Tab 分隔字段，这些符号出现在内容里会导致
        /// 历史记录、表格错位或整行显示异常，所以在保存前拦下来。
        /// </summary>
        private bool ValidateIllegalSymbols(DataTable dt)
        {
            if (PoolTextRules.TryBuildIssueReport(dt, out string report)) return true;

            CustomMessageBox.Show(Window.GetWindow(this), report,
                LocalizationService.Get("NewPool.ValidationFailed"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        private bool ValidateDuplicateObjects(DataTable dt)
        {
            if (dt == null || dt.Columns.Count == 0) return true;
            string objectColumn = dt.Columns[0].ColumnName;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var duplicates = new List<string>();
            foreach (DataRow row in dt.Rows)
            {
                string obj = NormalizeObjectName(row[objectColumn]?.ToString());
                if (string.IsNullOrEmpty(obj)) continue;
                if (!seen.Add(obj)) { if (!duplicates.Contains(obj)) duplicates.Add(obj); }
            }
            if (duplicates.Count == 0) return true;

            // 完整列出所有重复对象，避免用户反复查找
            string listText = string.Join("\n", duplicates.Select(x => "  • " + x));

            CustomMessageBox.Show(Window.GetWindow(this),
                LocalizationService.Format("NewPool.DuplicateObjects", objectColumn, listText),
                LocalizationService.Get("NewPool.ValidationFailed"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        private bool ValidateCategoryColumn(DataTable dt)
        {
            if (dt == null) return true;
            string categoryColumn = null;
            foreach (DataColumn column in dt.Columns)
            {
                if (PoolTextRules.IsCategoryHeader(column.ColumnName)) { categoryColumn = column.ColumnName; break; }
            }
            if (categoryColumn == null) return true;
            string objectColumn = dt.Columns[0].ColumnName;
            var missing = new List<string>();
            foreach (DataRow row in dt.Rows)
            {
                string cat = (row[categoryColumn]?.ToString() ?? "").Trim();
                if (!string.IsNullOrEmpty(cat)) continue;
                string obj = (row[objectColumn]?.ToString() ?? "").Trim();
                if (string.IsNullOrEmpty(obj)) continue;
                missing.Add(obj);
            }
            if (missing.Count == 0) return true;

            string listText = string.Join("\n", missing.Select(x => "  • " + x));

            var r = CustomMessageBox.Show(Window.GetWindow(this),
                LocalizationService.Format("NewPool.MissingCategory", listText),
                LocalizationService.Get("NewPool.WarningTitle"), MessageBoxButton.YesNo, MessageBoxImage.Warning, yesText: LocalizationService.Get("NewPool.Continue"), noText: LocalizationService.Get("NewPool.Cancel"), yesIcon: "\uE73E");
            return r == MessageBoxResult.Yes;
        }

        private bool ValidateAdvancedSettingsAfterEdit(Dictionary<string, List<string>> categoryMap)
        {
            string gachaFile = Path.Combine(_poolAbsoluteDir, "gacha_settings.ini");
            if (!File.Exists(gachaFile)) return true;
            var settings = GachaSettings.LoadSettingsFromFile(gachaFile);
            if (settings == null || !settings.Enabled) return true;
            if (!HasPoolContentChanged()) return true;

            string reason = GetAdvancedSettingsInvalidReason(settings, categoryMap);
            if (reason != null)
            {
                var r = CustomMessageBox.Show(Window.GetWindow(this),
                    LocalizationService.Format("NewPool.RuleStale", reason),
                    LocalizationService.Get("NewPool.RuleStaleTitle"), MessageBoxButton.YesNo, MessageBoxImage.Warning, yesText: LocalizationService.Get("NewPool.ResetRules"), noText: LocalizationService.Get("NewPool.Cancel"), yesIcon: "\uE72C");
                if (r != MessageBoxResult.Yes) return false;

                try { File.Delete(gachaFile); } catch { }
                try
                {
                    string stateFile = Path.Combine(_poolAbsoluteDir, "gacha_state.ini");
                    if (File.Exists(stateFile)) File.Delete(stateFile);
                }
                catch { }

                ActiveStrategyPanel.Visibility = Visibility.Collapsed;
                BtnAdvanced.Visibility = Visibility.Collapsed;
                _isSyncing = true;
                ChkProbability.IsChecked = false;
                _isSyncing = false;

                // 规则文件属于受保护内容：页面不在最终保存路径里时也必须立刻重签，
                // 否则后续目录校验/保存失败会让清单与磁盘不一致。
                if (_writeAccess != null)
                {
                    PoolProtectionError signError = PoolProtectionService.ResignAfterProtectedEdit(
                        _poolAbsoluteDir, _writeAccess, null, null, out string signDetail);
                    if (signError != PoolProtectionError.None)
                    {
                        ShowProtectionSaveError(signDetail);
                        return false;
                    }
                }
                return true;
            }

            var r2 = CustomMessageBox.Show(Window.GetWindow(this),
                LocalizationService.Get("NewPool.RuleMismatch"),
                LocalizationService.Get("NewPool.RuleMismatchTitle"), MessageBoxButton.YesNo, MessageBoxImage.Warning, yesText: LocalizationService.Get("NewPool.Continue"), noText: LocalizationService.Get("NewPool.Cancel"), yesIcon: "\uE73E");
            return r2 == MessageBoxResult.Yes;
        }

        private string GetAdvancedSettingsInvalidReason(GachaSettings settings, Dictionary<string, List<string>> categoryMap)
        {
            if (settings == null) return null;
            if (settings.PresetName == "蔚蓝档案（旧）" || settings.PresetName == "蔚蓝档案（新）")
                return GetBAInvalidReason(settings, categoryMap);
            return GetHSRInvalidReason(settings, categoryMap);
        }

        private string GetHSRInvalidReason(GachaSettings settings, Dictionary<string, List<string>> categoryMap)
        {
            if (string.IsNullOrEmpty(settings.FiveStarCategory) || !categoryMap.ContainsKey(settings.FiveStarCategory))
                return LocalizationService.Format("NewPool.Rule.MissingFiveStarCategory", settings.FiveStarCategory);
            if (categoryMap[settings.FiveStarCategory].Count < 2)
                return LocalizationService.Format("NewPool.Rule.FewFiveStarCategory", settings.FiveStarCategory);
            if (!string.IsNullOrEmpty(settings.FiveStarUpObject) && !categoryMap[settings.FiveStarCategory].Contains(settings.FiveStarUpObject))
                return LocalizationService.Format("NewPool.Rule.Up5Missing", settings.FiveStarUpObject);
            if (string.IsNullOrEmpty(settings.FourStarCategory) || !categoryMap.ContainsKey(settings.FourStarCategory))
                return LocalizationService.Format("NewPool.Rule.MissingFourStarCategory", settings.FourStarCategory);
            if (categoryMap[settings.FourStarCategory].Count < 2)
                return LocalizationService.Format("NewPool.Rule.FewFourStarCategory", settings.FourStarCategory);

            var up4 = (settings.FourStarUpObjects ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim()).Where(x => !string.IsNullOrEmpty(x)).ToList();
            foreach (var up in up4)
                if (!categoryMap[settings.FourStarCategory].Contains(up))
                    return LocalizationService.Format("NewPool.Rule.Up4Missing", up);
            if (up4.Count > categoryMap[settings.FourStarCategory].Count - 1)
                return LocalizationService.Get("NewPool.Rule.Up4TooMany");

            bool has3Star = categoryMap.Any(kvp =>
                kvp.Key != settings.FiveStarCategory && kvp.Key != settings.FourStarCategory && kvp.Value.Count > 0);
            if (!has3Star) return LocalizationService.Get("NewPool.Rule.Missing3Star");
            return null;
        }

        private string GetBAInvalidReason(GachaSettings settings, Dictionary<string, List<string>> categoryMap)
        {
            if (string.IsNullOrEmpty(settings.BA3StarCategory) || !categoryMap.ContainsKey(settings.BA3StarCategory))
                return LocalizationService.Format("NewPool.Rule.MissingBA3Category", settings.BA3StarCategory);
            if (categoryMap[settings.BA3StarCategory].Count < 2)
                return LocalizationService.Format("NewPool.Rule.FewBA3Category", settings.BA3StarCategory);
            if (string.IsNullOrEmpty(settings.BA2StarCategory) || !categoryMap.ContainsKey(settings.BA2StarCategory))
                return LocalizationService.Format("NewPool.Rule.MissingBA2Category", settings.BA2StarCategory);
            if (categoryMap[settings.BA2StarCategory].Count < 2)
                return LocalizationService.Format("NewPool.Rule.FewBA2Category", settings.BA2StarCategory);

            var threeList = categoryMap[settings.BA3StarCategory];
            if (settings.BAPoolType == "限时招募")
            {
                if (!string.IsNullOrEmpty(settings.BAUp3Star) && !threeList.Contains(settings.BAUp3Star))
                    return LocalizationService.Format("NewPool.Rule.Up3Missing", settings.BAUp3Star);
            }
            else if (settings.BAPoolType == "庆典招募")
            {
                var mainUps = (settings.BAMainUp3Stars ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Where(x => !string.IsNullOrEmpty(x)).ToList();
                var subUps = (settings.BASubUp3Stars ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Where(x => !string.IsNullOrEmpty(x)).ToList();
                foreach (var up in mainUps.Concat(subUps))
                    if (!threeList.Contains(up)) return LocalizationService.Format("NewPool.Rule.Up3Missing", up);
            }

            bool has1Star = categoryMap.Any(kvp =>
                kvp.Key != settings.BA3StarCategory && kvp.Key != settings.BA2StarCategory && kvp.Value.Count > 0);
            if (!has1Star) return LocalizationService.Get("NewPool.Rule.Missing1Star");
            return null;
        }

        private void BtnAdvanced_Click(object sender, RoutedEventArgs e)
        {
            if (!App.IsAdvancedVisible) return;

            var map = BuildCategoryMap();
            if (map.Count == 0)
            {
                // ★ 不再用页面里的常驻小提示，改成点击时校验 + 弹窗，并直接提供「立即添加」
                var choice = CustomMessageBox.ShowCustom(Window.GetWindow(this),
                    LocalizationService.Get("NewPool.NeedCategory") +
                    LocalizationService.Get("NewPool.AddCategoryConfirm"),
                    LocalizationService.Get("NewPool.NeedCategoryTitle"), LocalizationService.Get("NewPool.AddNow"), "\uE710", LocalizationService.Get("NewPool.Cancel"), "\uE711", MessageBoxImage.Warning);

                if (choice != MessageBoxResult.Yes) return;
                if (!AddCategoryColumnToInput()) return;

                map = BuildCategoryMap();
                if (map.Count == 0)
                {
                    CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Get("NewPool.CategoryAdded"), LocalizationService.Get("NewPool.WarningTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
            }

            string targetPoolDir = _poolAbsoluteDir;
            if (string.IsNullOrEmpty(targetPoolDir))
            {
                string poolName = (PoolNameBox.Text ?? "").Trim();
                string saveLocation = (SaveLocationBox.Text ?? "").Trim();
                if (!string.IsNullOrEmpty(poolName) && !string.IsNullOrEmpty(saveLocation) && App.IsValidDirectoryPath(saveLocation))
                    targetPoolDir = Path.Combine(EnsureSelectBoxSuffix(saveLocation), poolName);
                else targetPoolDir = Path.Combine(App.AppDataDir, "_temp_gacha");
            }

            _advancedGachaTargetDir = targetPoolDir;
            _snapshotBeforeAdvanced = _stateSnapshotAtOpen;
            _stateSnapshotAtOpen = BuildStateSnapshot();

            string settingsFile = Path.Combine(targetPoolDir, "gacha_settings.ini");
            var initial = File.Exists(settingsFile) ? GachaSettings.LoadSettingsFromFile(settingsFile) : null;

            bool hasColors = _personalizationSettings != null && _personalizationSettings.Items != null &&
                             _personalizationSettings.Items.Any(x => !string.IsNullOrEmpty(x.ColorHex));

            MessageBus.Publish(new AppMessages.OpenAdvancedGacha(
                targetPoolDir, map, initial, hasColors, _writeAccess));
            MessageBus.Publish(new AppMessages.NavigateTo("AdvancedGacha"));
        }

        private void RemoveProbabilityColumnSilently()
        {
            try
            {
                var lines = InputBox.Text.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.RemoveEmptyEntries).ToList();
                if (lines.Count == 0) return;
                var firstLineParts = lines[0].Split(new[] { ' ', '\t', '\u3000' }, StringSplitOptions.RemoveEmptyEntries);
                if (!firstLineParts.Any(PoolTextRules.IsProbabilityHeader)) return;
                int probIndex = Array.FindIndex(firstLineParts, PoolTextRules.IsProbabilityHeader);
                var newLines = new List<string>();
                for (int i = 0; i < lines.Count; i++)
                {
                    var parts = lines[i].Split(new[] { ' ', '\t', '\u3000' }, StringSplitOptions.RemoveEmptyEntries).ToList();
                    if (probIndex >= 0 && probIndex < parts.Count) parts.RemoveAt(probIndex);
                    newLines.Add(string.Join(" ", parts));
                }
                _isSyncing = true;
                InputBox.Text = string.Join(Environment.NewLine, newLines);
                _isSyncing = false;
                InputBox_TextChanged(null, null);
            }
            catch { }
        }

        /// <summary>「添加封面 / 修改封面」：打开封面编辑页（带页面切换动画）。</summary>
        private void EditCover_Click(object sender, RoutedEventArgs e)
        {
            MessageBus.Publish(new AppMessages.OpenCoverEditor(
                _poolAbsoluteDir ?? "", _selectedCoverPath ?? "", _writeAccess));
            MessageBus.Publish(new AppMessages.NavigateTo("CoverEditor"));
        }

        private void OnCoverEditorFinished(AppMessages.CoverEditorFinished msg)
        {
            if (msg == null || !msg.Saved) return;
            // 3.77.0-snapshot-14：编辑「默认封面」时没有封面文件，CoverPath 为空但同样要保存。
            if (string.IsNullOrEmpty(msg.CoverPath) && !msg.UseDefaultCover) return;

            // 主界面也可能打开封面编辑页：只处理「从本页发起」的结果，避免写到别的卡池
            if (!string.IsNullOrEmpty(msg.PoolDir) && !PathEquals(msg.PoolDir, _poolAbsoluteDir)) return;

            Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    _selectedCoverPath = msg.CoverPath;
                    // 3.77.0-snapshot-14：编辑的是「默认封面」时没有封面文件，记下这个状态，
                    // 保存卡池时（目录创建之后）再写 cover_default_edit.txt + 批注层。
                    _useDefaultCoverEdit = msg.UseDefaultCover;
                    // 3.31：视频 / GIF 的批注也保留（编辑页已按视频尺寸渲染透明批注层，主界面播放时叠加显示）
                    _selectedOverlayPath = msg.OverlayPath;   // 批注覆盖层（透明 PNG）
                    _coverBlurBackground = msg.BlurBackground;
                    _coverRound = msg.RoundCover;
                    _coverRemoved = false;
                    _isCoverChanged = true;
                    UpdateCoverButtonText();
                    UpdateRemoveCoverButtonVisibility();
                    UpdateCoverPreview();

                    // 编辑已有卡池时，「保存封面」当场落盘：封面已经不是「未保存的修改」，
                    // 同步把脏标记清掉，避免返回时再被问一次要不要保存。
                    if (!string.IsNullOrEmpty(_poolAbsoluteDir) && Directory.Exists(_poolAbsoluteDir))
                    {
                        ApplyCoverToPoolDir(_poolAbsoluteDir);
                        if (_writeAccess != null)
                        {
                            PoolProtectionError signError = PoolProtectionService.ResignAfterProtectedEdit(
                                _poolAbsoluteDir, _writeAccess, null, null, out string signDetail);
                            if (signError != PoolProtectionError.None)
                            {
                                RuntimeLog.Error("卡池页：封面编辑后重签失败：" + _poolAbsoluteDir + "，" + signError + " " + signDetail);
                                CustomMessageBox.Show(Window.GetWindow(this),
                                    LocalizationService.Format("PoolProtection.ResignFailedFormat", signDetail),
                                    LocalizationService.Get("Main.Common.Error"),
                                    MessageBoxButton.OK, MessageBoxImage.Error);
                                return;
                            }
                        }
                        MarkSaved();
                        MessageBus.Publish(new AppMessages.PoolListChanged());
                    }

                    // ★ 不要在这里再发 NavigateBack：封面编辑页保存后自己会返回，
                    //   多发一次会把刚回到的卡池页再弹走，并触发一次「未保存的修改」。
                }
                catch (Exception ex)
                {
                    RuntimeLog.Error(ex, "应用封面编辑结果失败");
                }
            }));
        }

        /// <summary>把当前封面状态（删除 / 新封面 / 批注层 / 模糊背景 / 圆角）写进卡池目录。</summary>
        private void ApplyCoverToPoolDir(string poolDir)
        {
            if (string.IsNullOrEmpty(poolDir)) return;

            try
            {
                if (_coverRemoved)
                {
                    try { PoolCover.RemoveCover(poolDir); } catch { }
                    return;
                }

                // 3.77.0-snapshot-14：只编辑了「默认封面」（没有自己的封面文件）—— 写编辑标记 + 批注层。
                // 新建卡池时目录还没建，这里是在 TrySavePool 建好目录之后才被调用，所以能正常落盘。
                if (_useDefaultCoverEdit && (string.IsNullOrEmpty(_selectedCoverPath) || !File.Exists(_selectedCoverPath)))
                {
                    try { PoolCover.SetDefaultCoverEdit(poolDir, true); } catch { }
                    string defaultOverlay = (!string.IsNullOrEmpty(_selectedOverlayPath) && File.Exists(_selectedOverlayPath))
                        ? _selectedOverlayPath
                        : "";
                    try { PoolCover.SaveOverlay(poolDir, defaultOverlay); } catch { }
                    try { _selectedOverlayPath = PoolCover.GetOverlayPathForDisplay(poolDir); } catch { }
                    return;
                }

                if (!_isCoverChanged || string.IsNullOrEmpty(_selectedCoverPath) || !File.Exists(_selectedCoverPath)) return;

                string ext = Path.GetExtension(_selectedCoverPath).ToLowerInvariant();
                if (!VideoExts.Contains(ext) && !ImageExts.Contains(ext)) return;

                // ★ 先写封面再写批注层：SaveOverlay 会用「新封面 + 批注」重建 cover_preview.png，
                //   而 SaveCover 会删掉旧的合成图；顺序反了会把刚重建好的合成图删掉（批注看不见）。
                //   SaveCover 不会误删临时批注 PNG：cover-overlay-* 已在 PoolCover.GetCoverFiles 里排除。
                try { PoolCover.SaveCover(poolDir, _selectedCoverPath); } catch { }

                // 只把 PNG / 空路径交给 SaveOverlay：空路径 = 清掉旧批注层，PNG = 新批注层
                string overlayExt = string.IsNullOrEmpty(_selectedOverlayPath)
                    ? ""
                    : Path.GetExtension(_selectedOverlayPath).ToLowerInvariant();
                if (overlayExt == "" || overlayExt == ".png")
                {
                    try { PoolCover.SaveOverlay(poolDir, _selectedOverlayPath); } catch { }
                }
                // 3.75：临时批注 PNG 保存后会被自动清理。这里改成卡池里的正式副本，
                // 之后再点「保存」（编辑已有卡池 → 保存）时不会因为源文件没了而把批注清掉。
                try { _selectedOverlayPath = PoolCover.GetOverlayPathForDisplay(poolDir); } catch { }
                // 3.31：模糊背景改为全局设置，清掉旧版本留下的 per-pool 标记
                try { PoolCover.SetBlurBackground(poolDir, false); } catch { }
                try { PoolCover.SetRoundCover(poolDir, _coverRound); } catch { }
            }
            catch (Exception ex)
            {
                RuntimeLog.Error(ex, "保存封面失败");
            }
        }

        private void CoverPreviewBorder_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            try
            {
                if (CoverPreviewClip != null)
                    CoverPreviewClip.Rect = new Rect(0, 0, Math.Max(0, e.NewSize.Width), Math.Max(0, e.NewSize.Height));
                UpdateDefaultCoverNameScale();
            }
            catch { }
        }

        private void PreviewFrame_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            try
            {
                if (PreviewFrameClip != null)
                    PreviewFrameClip.Rect = new Rect(0, 0, Math.Max(0, e.NewSize.Width), Math.Max(0, e.NewSize.Height));
            }
            catch { }
        }

        /// <summary>当前预览应叠加的批注层路径；删除封面后不显示。</summary>
        private string ResolveCoverOverlayPath()
        {
            if (_coverRemoved) return "";
            if (!string.IsNullOrEmpty(_selectedOverlayPath) && File.Exists(_selectedOverlayPath))
                return _selectedOverlayPath;
            if (!string.IsNullOrEmpty(_poolAbsoluteDir) && Directory.Exists(_poolAbsoluteDir))
            {
                try
                {
                    string overlay = PoolCover.GetOverlayPathForDisplay(_poolAbsoluteDir);
                    if (!string.IsNullOrEmpty(overlay) && File.Exists(overlay)) return overlay;
                }
                catch { }
            }
            return "";
        }

        private void ApplyCoverPreviewBitmaps(BitmapSource baseBmp, BitmapSource overlayBmp)
        {
            ImgCoverPreview.Source = baseBmp;
            ImgCoverPreview.Visibility = baseBmp != null ? Visibility.Visible : Visibility.Collapsed;
            if (ImgCoverOverlay != null)
            {
                ImgCoverOverlay.Source = overlayBmp;
                ImgCoverOverlay.Visibility = overlayBmp != null ? Visibility.Visible : Visibility.Collapsed;
            }
            if (CoverPlaceholder != null)
                CoverPlaceholder.Visibility = baseBmp == null ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>
        /// 刷新封面预览：直接显示卡池当前封面（原封面 + 批注层），不再套用卡片缩略图；
        /// GIF 逐帧播放，视频先显示默认封面再在界面空闲时取首帧；删除封面后回到默认封面。
        /// </summary>
        private void UpdateCoverPreview()
        {
            try
            {
                if (ImgCoverPreview == null) return;
                StopCoverGifPlayback();
                StopCoverVideoPlayback();
                // 先隐藏默认封面名称；只有真正回退到默认封面时才由 ApplyDefaultCoverPreview 重新显示
                UpdateDefaultCoverName(false);

                bool hasCustom = !_coverRemoved && !string.IsNullOrEmpty(_selectedCoverPath)
                                 && File.Exists(_selectedCoverPath);
                string basePath = hasCustom ? _selectedCoverPath : "";

                // 编辑已有卡池但尚未记住封面路径时，直接读取卡池的原封面
                if (!hasCustom && !_coverRemoved && !string.IsNullOrEmpty(_poolAbsoluteDir) && Directory.Exists(_poolAbsoluteDir))
                {
                    try
                    {
                        string original = PoolCover.GetOriginalCoverPathForDisplay(_poolAbsoluteDir);
                        if (string.IsNullOrEmpty(original))
                        {
                            var covers = PoolCover.GetCoverFilesForDisplay(_poolAbsoluteDir);
                            original = covers.Length > 0 ? covers[0] : "";
                        }
                        if (!string.IsNullOrEmpty(original) && File.Exists(original))
                        {
                            basePath = original;
                            hasCustom = true;
                        }
                    }
                    catch { }
                }

                string baseExt = hasCustom ? Path.GetExtension(basePath).ToLowerInvariant() : "";
                bool baseIsVideo = hasCustom && VideoExts.Contains(baseExt);
                bool baseIsGif = hasCustom && baseExt == ".gif";

                if (hasCustom && !baseIsVideo && !baseIsGif)
                {
                    BitmapSource bmp = PoolCover.LoadCoverFirstFrame(basePath);
                    if (bmp != null)
                    {
                        BitmapSource overlayBmp = null;
                        string overlay = ResolveCoverOverlayPath();
                        if (!string.IsNullOrEmpty(overlay))
                            overlayBmp = PoolCover.LoadCoverFirstFrame(overlay);
                        ApplyCoverPreviewBitmaps(bmp, overlayBmp);
                        return;
                    }
                }

                if (baseIsGif)
                {
                    BitmapSource overlayBmp = null;
                    string overlay = ResolveCoverOverlayPath();
                    if (!string.IsNullOrEmpty(overlay) && File.Exists(overlay))
                        overlayBmp = PoolCover.LoadCoverFirstFrame(overlay);
                    if (StartCoverGifPlayback(basePath, overlayBmp)) return;

                    // GIF 解码失败时退回静态首帧
                    BitmapSource gifFrame = PoolCover.LoadCoverFirstFrame(basePath);
                    if (gifFrame != null)
                    {
                        ApplyCoverPreviewBitmaps(gifFrame, overlayBmp);
                        return;
                    }
                }

                if (baseIsVideo)
                {
                    BitmapSource overlayBmp = null;
                    string overlay = ResolveCoverOverlayPath();
                    if (!string.IsNullOrEmpty(overlay) && File.Exists(overlay))
                        overlayBmp = PoolCover.LoadCoverFirstFrame(overlay);
                    if (StartCoverVideoPlayback(basePath, overlayBmp)) return;

                    // 视频无法开始时保留首帧静态图
                    BitmapSource frame = PoolCover.LoadCoverFirstFrame(basePath);
                    if (frame != null)
                    {
                        ApplyCoverPreviewBitmaps(frame, overlayBmp);
                        return;
                    }
                }

                ApplyDefaultCoverPreview();
            }
            catch { }
        }

        /// <summary>显示默认封面（编辑过默认封面时叠加批注层）。</summary>
        private void ApplyDefaultCoverPreview()
        {
            BitmapSource baseBmp = EmbeddedImageLoader.Load("Assets/default_cover.jpg");
            BitmapSource overlayBmp = null;
            if (!_coverRemoved)
            {
                bool defaultEdited = _useDefaultCoverEdit;
                if (!defaultEdited && !string.IsNullOrEmpty(_poolAbsoluteDir) && Directory.Exists(_poolAbsoluteDir))
                {
                    try { defaultEdited = PoolCover.HasDefaultCoverEdit(_poolAbsoluteDir); } catch { }
                }
                if (defaultEdited)
                {
                    string overlay = ResolveCoverOverlayPath();
                    if (!string.IsNullOrEmpty(overlay))
                        overlayBmp = PoolCover.LoadCoverFirstFrame(overlay);
                }
            }
            ApplyCoverPreviewBitmaps(baseBmp, overlayBmp);
            // 名称已被画进批注位图时不再叠加（与主界面默认封面一致），其余情况显示当前输入的卡池名
            UpdateDefaultCoverName(overlayBmp == null);
        }

        /// <summary>同步默认封面上的卡池名与输入框文字；只在当前预览确实显示未编辑的默认封面时可见。</summary>
        private void UpdateDefaultCoverName(bool showingDefaultCover)
        {
            _showingDefaultCoverName = showingDefaultCover;
            if (TxtDefaultCoverName == null) return;
            string name = (PoolNameBox?.Text ?? "").Trim();
            bool show = showingDefaultCover && name.Length > 0;
            TxtDefaultCoverName.Text = show ? name : "";
            TxtDefaultCoverName.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show) UpdateDefaultCoverNameScale();
        }

        /// <summary>按默认封面在当前预览中的实际显示宽度，套用统一的名称样式。</summary>
        private void UpdateDefaultCoverNameScale()
        {
            try
            {
                if (TxtDefaultCoverName == null || TxtDefaultCoverName.Visibility != Visibility.Visible) return;
                FrameworkElement host = CoverPreviewBorder?.Child as FrameworkElement;
                BitmapSource defaultBmp = EmbeddedImageLoader.Load("Assets/default_cover.jpg");
                if (host == null || defaultBmp == null) return;
                DefaultCoverNameStyle.Apply(TxtDefaultCoverName, host.ActualWidth, host.ActualHeight,
                    defaultBmp.PixelWidth, defaultBmp.PixelHeight);
            }
            catch { }
        }

        private void PoolNameBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdateDefaultCoverName(_showingDefaultCoverName);
        }

        /// <summary>
        /// 播放 GIF 封面：复用与主界面 / 预览弹窗相同的 GifPlayer（共享帧缓存与计时器），
        /// 通过 Rectangle 的 ImageBrush 逐帧更新，批注层仍在上方叠加。解码失败返回 false。
        /// </summary>
        private bool StartCoverGifPlayback(string path, BitmapSource overlayBmp)
        {
            try
            {
                if (CoverGifPreview == null) return false;
                var player = new GifPlayer(path);
                if (!player.HasFrames)
                {
                    player.Stop();
                    return false;
                }

                player.Brush.Stretch = Stretch.Uniform;
                _coverGifPlayer = player;
                player.Host = CoverGifPreview;
                CoverGifPreview.Fill = player.Brush;
                CoverGifPreview.Visibility = Visibility.Visible;
                if (ImgCoverPreview != null)
                {
                    ImgCoverPreview.Source = null;
                    ImgCoverPreview.Visibility = Visibility.Collapsed;
                }
                if (ImgCoverOverlay != null)
                {
                    ImgCoverOverlay.Source = overlayBmp;
                    ImgCoverOverlay.Visibility = overlayBmp != null ? Visibility.Visible : Visibility.Collapsed;
                }
                if (CoverPlaceholder != null) CoverPlaceholder.Visibility = Visibility.Collapsed;
                return true;
            }
            catch
            {
                StopCoverGifPlayback();
                return false;
            }
        }

        private void StopCoverGifPlayback()
        {
            try
            {
                if (_coverGifPlayer != null)
                {
                    _coverGifPlayer.Stop();
                    _coverGifPlayer = null;
                }
                if (CoverGifPreview != null)
                {
                    CoverGifPreview.Fill = null;
                    CoverGifPreview.Visibility = Visibility.Collapsed;
                }
            }
            catch { }
        }

        /// <summary>
        /// 播放视频封面：静音循环，先显示默认封面 + 批注占位，首帧就绪后再切到视频层。
        /// 返回是否已开始加载（失败时由调用方退回静态首帧）。
        /// </summary>
        private bool StartCoverVideoPlayback(string path, BitmapSource overlayBmp)
        {
            try
            {
                if (CoverVideoPreview == null || string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
                StopCoverVideoPlayback();

                ApplyCoverPreviewBitmaps(EmbeddedImageLoader.Load("Assets/default_cover.jpg"), overlayBmp);

                _coverVideoPath = path;
                _coverVideoOpening = true;
                // 先让视频层处于可见状态（它在封面图下方，被默认封面遮住），
                // 否则 MediaElement 可能一直不触发 MediaOpened；首帧就绪后再隐藏封面图
                CoverVideoPreview.Visibility = Visibility.Visible;
                CoverVideoPreview.Source = new Uri(path, UriKind.Absolute);
                CoverVideoPreview.Play();
                return true;
            }
            catch (Exception ex)
            {
                RuntimeLog.Error(ex, "加载封面视频预览失败");
                StopCoverVideoPlayback();
                return false;
            }
        }

        private void CoverVideoPreview_MediaOpened(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!_coverVideoOpening || CoverVideoPreview == null || CoverVideoPreview.Source == null) return;
                _coverVideoOpening = false;
                CoverVideoPreview.Position = TimeSpan.Zero;
                CoverVideoPreview.Visibility = Visibility.Visible;
                if (ImgCoverPreview != null) ImgCoverPreview.Visibility = Visibility.Collapsed;
                CoverVideoPreview.Play();
            }
            catch { }
        }

        private void CoverVideoPreview_MediaEnded(object sender, RoutedEventArgs e)
        {
            try
            {
                if (CoverVideoPreview == null || string.IsNullOrEmpty(_coverVideoPath)) return;
                CoverVideoPreview.Position = TimeSpan.Zero;
                CoverVideoPreview.Play();
            }
            catch { }
        }

        private void CoverVideoPreview_MediaFailed(object sender, ExceptionRoutedEventArgs e)
        {
            try
            {
                if (CoverVideoPreview == null || CoverVideoPreview.Source == null) return;
                string path = _coverVideoPath;
                StopCoverVideoPlayback();

                BitmapSource frame = PoolCover.LoadCoverFirstFrame(path);
                if (frame != null)
                {
                    BitmapSource overlayBmp = null;
                    string overlay = ResolveCoverOverlayPath();
                    if (!string.IsNullOrEmpty(overlay) && File.Exists(overlay))
                        overlayBmp = PoolCover.LoadCoverFirstFrame(overlay);
                    ApplyCoverPreviewBitmaps(frame, overlayBmp);
                    return;
                }
                ApplyDefaultCoverPreview();
            }
            catch { }
        }

        private void StopCoverVideoPlayback()
        {
            try
            {
                _coverVideoOpening = false;
                _coverVideoPath = "";
                if (CoverVideoPreview != null)
                {
                    CoverVideoPreview.Stop();
                    CoverVideoPreview.Source = null;
                    CoverVideoPreview.Visibility = Visibility.Collapsed;
                }
            }
            catch { }
        }

        private void UpdateCoverButtonText()
        {
            try
            {
                if (BtnEditCover == null) return;
                // 3.77.0-snapshot-14：编辑过默认封面也算「已有封面」，按钮文案改成「编辑封面」。
                BtnEditCover.Content = LocalizationService.Get(HasAnyCover() ? "NewPool.EditCover" : "NewPool.AddCover");
            }
            catch { }
        }
        private void SelectFile_Click(object sender, RoutedEventArgs e)
        {
            OpenFileDialog ofd = new OpenFileDialog { Filter = LocalizationService.SafeFilter(LocalizationService.Get("NewPool.TextFileFilter")) };
            if (ofd.ShowDialog() != true) return;

            string extension = Path.GetExtension(ofd.FileName).ToLowerInvariant();
            if (!IsSupportedDataFile(ofd.FileName))
            {
                CustomMessageBox.Show(Window.GetWindow(this),
                    LocalizationService.Format("NewPool.UnsupportedDataFileFormat", extension),
                    LocalizationService.Get("NewPool.UnsupportedFormatTitle"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            try
            {
                string text = CryptoUtils.ReadAllTextWithEncoding(ofd.FileName);
                if (extension == ".csv")
                {
                    if (!TryConvertCsvToPoolText(text, out string poolText))
                    {
                        CustomMessageBox.Show(Window.GetWindow(this),
                            LocalizationService.Get("NewPool.CsvImportFailed"),
                            LocalizationService.Get("NewPool.UnsupportedFormatTitle"),
                            MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                    text = poolText;
                }
                InputBox.Text = text;
            }
            catch (Exception ex)
            {
                CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Format("NewPool.ReadFileFailed", ex.Message), LocalizationService.Get("NewPool.Error"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>导入数据仅支持 TXT 与 CSV 文件。</summary>
        private static bool IsSupportedDataFile(string path)
        {
            string ext = Path.GetExtension(path ?? "").ToLowerInvariant();
            return ext == ".txt" || ext == ".csv";
        }

        /// <summary>
        /// 把 CSV 内容转成卡池文本格式：列之间用空格分隔，每行一个抽取对象。
        /// 支持逗号分隔与双引号包裹（引号内 "" 表示一个 "）。
        /// 卡池数据不允许字段内出现 |、Tab、空格、换行；空单元格只在末尾列允许（缺省为空）。
        /// </summary>
        private static bool TryConvertCsvToPoolText(string csvText, out string poolText)
        {
            poolText = "";
            if (string.IsNullOrEmpty(csvText)) return true;

            string text = csvText.TrimStart('\uFEFF');
            var rows = new List<List<string>>();
            var row = new List<string>();
            var field = new StringBuilder();
            bool inQuotes = false;

            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (inQuotes)
                {
                    if (c == '"')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '"')
                        {
                            field.Append('"');
                            i++;
                        }
                        else inQuotes = false;
                    }
                    else field.Append(c);
                }
                else if (c == '"')
                {
                    inQuotes = true;
                }
                else if (c == ',')
                {
                    row.Add(field.ToString());
                    field.Clear();
                }
                else if (c == '\r' || c == '\n')
                {
                    if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                    row.Add(field.ToString());
                    field.Clear();
                    rows.Add(row);
                    row = new List<string>();
                }
                else
                {
                    field.Append(c);
                }
            }

            if (field.Length > 0 || row.Count > 0)
            {
                row.Add(field.ToString());
                rows.Add(row);
            }

            var lines = new List<string>();
            foreach (var csvRow in rows)
            {
                int lastFilled = csvRow.Count - 1;
                while (lastFilled >= 0 && string.IsNullOrWhiteSpace(csvRow[lastFilled])) lastFilled--;

                var parts = new List<string>();
                for (int i = 0; i <= lastFilled; i++)
                {
                    string value = (csvRow[i] ?? "").Trim();
                    if (value.Length == 0) return false;
                    if (value.IndexOfAny(PoolTextRules.IllegalChars) >= 0) return false;
                    parts.Add(value);
                }
                if (parts.Count == 0) continue;
                lines.Add(string.Join(" ", parts));
            }

            poolText = string.Join(Environment.NewLine, lines);
            return true;
        }

        private void ChkProbability_Checked(object sender, RoutedEventArgs e)
        {
            if (App.IsAdvancedVisible)
                BtnAdvanced.Visibility = Visibility.Visible;
            if (_isSyncing) return;
            RebuildTextWithProbability(false);
        }

        private void ChkProbability_Unchecked(object sender, RoutedEventArgs e)
        {
            if (_isSyncing) return;

            if (HasActiveGachaStrategy())
            {
                // 在本页关闭概率抽取时，可直接一并停用已启用的高级抽卡规则
                var disable = CustomMessageBox.Show(Window.GetWindow(this),
                    LocalizationService.Get("NewPool.AdvancedEnabledInfo"),
                    LocalizationService.Get("NewPool.WarningTitle"), MessageBoxButton.YesNo, MessageBoxImage.Question,
                    yesText: LocalizationService.Get("NewPool.DisableAdvanced"), noText: LocalizationService.Get("NewPool.Cancel"),
                    yesIcon: "\uE73E", noIcon: "\uE711");
                if (disable != MessageBoxResult.Yes)
                {
                    _isSyncing = true;
                    ChkProbability.IsChecked = true;
                    _isSyncing = false;
                    return;
                }

                DisableActiveGachaStrategy();
                ActiveStrategyPanel.Visibility = Visibility.Collapsed;
            }

            if (!HasProbabilityColumn())
            {
                BtnAdvanced.Visibility = Visibility.Collapsed;
                ActiveStrategyPanel.Visibility = Visibility.Collapsed;
                return;
            }

            var result = CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Get("NewPool.RemoveProbability"), LocalizationService.Get("NewPool.WarningTitle"),
                    MessageBoxButton.YesNo, MessageBoxImage.Question, yesText: LocalizationService.Get("NewPool.Delete"), noText: LocalizationService.Get("NewPool.Keep"), yesIcon: "\uE74D", noIcon: "\uE73E");
            if (result == MessageBoxResult.Yes)
            {
                RebuildTextWithProbability(true);
                BtnAdvanced.Visibility = Visibility.Collapsed;
                ActiveStrategyPanel.Visibility = Visibility.Collapsed;
            }
            else
            {
                // 选择「保留」：开关保持关闭，「概率」列保留在文本里
                BtnAdvanced.Visibility = Visibility.Collapsed;
                ActiveStrategyPanel.Visibility = Visibility.Collapsed;
            }
        }

        /// <summary>
        /// 在卡池编辑页直接停用高级抽卡规则：保留已填写的规则配置，只把启用状态改为关闭并写回文件。
        /// </summary>
        private void DisableActiveGachaStrategy()
        {
            try
            {
                if (string.IsNullOrEmpty(_poolAbsoluteDir)) return;
                string file = Path.Combine(_poolAbsoluteDir, "gacha_settings.ini");
                if (!File.Exists(file)) return;
                var settings = GachaSettings.LoadSettingsFromFile(file);
                if (settings == null) return;
                settings.Enabled = false;
                GachaSettings.SaveSettingsToFile(settings, file);

                if (_writeAccess != null)
                {
                    PoolProtectionError err = PoolProtectionService.ResignAfterProtectedEdit(
                        _poolAbsoluteDir, _writeAccess, null, null, out string detail);
                    if (err != PoolProtectionError.None)
                        RuntimeLog.Error("停用高级抽卡规则后重签失败：" + err + " " + detail);
                }
            }
            catch (Exception ex)
            {
                RuntimeLog.Error(ex, "停用高级抽卡规则失败");
            }
        }

        private void RebuildTextWithProbability(bool removeProbColumn)
        {
            if (_isSyncing) return;
            var lines = InputBox.Text.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.RemoveEmptyEntries).ToList();
            if (lines.Count == 0) return;
            bool textChanged = false;

            if (ChkProbability.IsChecked == true)
            {
                var firstLineParts = lines[0].Split(new[] { ' ', '\t', '\u3000' }, StringSplitOptions.RemoveEmptyEntries);
                if (!firstLineParts.Any(PoolTextRules.IsProbabilityHeader))
                {
                    lines[0] = lines[0].TrimEnd() + " " + PoolTextRules.ProbabilityHeader;
                    textChanged = true;
                }
            }
            else if (removeProbColumn)
            {
                var firstLineParts = lines[0].Split(new[] { ' ', '\t', '\u3000' }, StringSplitOptions.RemoveEmptyEntries);
                if (firstLineParts.Any(PoolTextRules.IsProbabilityHeader))
                {
                    var newLines = new List<string>();
                    int probIndex = Array.FindIndex(firstLineParts, PoolTextRules.IsProbabilityHeader);
                    for (int i = 0; i < lines.Count; i++)
                    {
                        var parts = lines[i].Split(new[] { ' ', '\t', '\u3000' }, StringSplitOptions.RemoveEmptyEntries).ToList();
                        if (probIndex >= 0 && probIndex < parts.Count) parts.RemoveAt(probIndex);
                        newLines.Add(string.Join(" ", parts));
                    }
                    lines = newLines;
                    textChanged = true;
                }
            }

            if (textChanged)
            {
                _isSyncing = true;
                InputBox.Text = string.Join(Environment.NewLine, lines);
                _isSyncing = false;
                InputBox_TextChanged(null, null);
            }
        }

        /// <summary>
        /// 在输入框里补一列「分类」，每行默认填 1。
        /// 只在「点击高级但还没有分类列」时调用，改完立即重建预览表格。
        /// </summary>
        private bool AddCategoryColumnToInput()
        {
            try
            {
                var lines = (InputBox.Text ?? "").Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.RemoveEmptyEntries).ToList();
                if (lines.Count == 0)
                {
                    // 完全空的卡池：给一个带表头的最小结构
                    InputBox.Text = PoolTextRules.ObjectHeader + " " + PoolTextRules.CategoryHeader;
                    InputBox_TextChanged(null, null);
                    return true;
                }

                var sb = new StringBuilder();
                sb.Append(lines[0].TrimEnd()).Append(" ").Append(PoolTextRules.CategoryHeader);
                for (int i = 1; i < lines.Count; i++)
                {
                    string line = lines[i].TrimEnd();
                    if (line.Length == 0) continue;
                    sb.Append("\r\n").Append(line);
                }

                InputBox.Text = sb.ToString();
                InputBox_TextChanged(null, null);
                return true;
            }
            catch { return false; }
        }

        private void InputBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_isSyncing) return;
            _isSyncing = true;
            try
            {
                string raw = InputBox.Text;
                var lines = raw.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.RemoveEmptyEntries).ToList();
                DataTable dt = new DataTable();
                if (lines.Count == 0) { PreviewGrid.ItemsSource = null; return; }
                var firstLineParts = lines[0].Split(new[] { ' ', '\t', '\u3000' }, StringSplitOptions.RemoveEmptyEntries);
                int columnCount = firstLineParts.Length;
                if (columnCount == 0) { PreviewGrid.ItemsSource = null; return; }

                for (int i = 0; i < columnCount; i++)
                {
                    string header = firstLineParts[i];
                    if (string.IsNullOrEmpty(header)) header = LocalizationService.Format("NewPool.ColumnFallbackFormat", i + 1);
                    if (dt.Columns.Contains(header)) header = $"{header}_{i}";
                    dt.Columns.Add(header, typeof(string));
                }

                for (int i = 1; i < lines.Count; i++)
                {
                    var parts = lines[i].Split(new[] { ' ', '\t', '\u3000' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length == 0) continue;
                    DataRow row = dt.NewRow();
                    for (int j = 0; j < columnCount; j++) row[j] = j < parts.Length ? parts[j] : "";
                    dt.Rows.Add(row);
                }
                PreviewGrid.ItemsSource = dt.DefaultView;
                Dispatcher.BeginInvoke(new Action(ResetPreviewGridColumnWidths), DispatcherPriority.Background);
            }
            catch { }
            finally { _isSyncing = false; }
        }

        private void PreviewGrid_CellEditEnding(object sender, DataGridCellEditEndingEventArgs e)
        {
            if (_isSyncing) return;
            if (e.EditAction != DataGridEditAction.Commit) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_isSyncing) return;
                _isSyncing = true;
                try
                {
                    try { PreviewGrid.CommitEdit(DataGridEditingUnit.Cell, true); } catch { }
                    try { PreviewGrid.CommitEdit(DataGridEditingUnit.Row, true); } catch { }
                    var dtView = PreviewGrid.ItemsSource as DataView;
                    if (dtView == null) return;
                    foreach (DataRowView drv in dtView) { if (drv.IsEdit) drv.EndEdit(); }

                    DataTable dt = dtView.Table;
                    StringBuilder sb = new StringBuilder();
                    sb.AppendLine(string.Join(" ", dt.Columns.Cast<DataColumn>().Select(c => c.ColumnName)));
                    foreach (DataRow row in dt.Rows)
                        sb.AppendLine(string.Join(" ", row.ItemArray.Select(i => i?.ToString() ?? "")));

                    string newText = sb.ToString().Trim();
                    if (!string.Equals(InputBox.Text, newText, StringComparison.Ordinal))
                        InputBox.Text = newText;
                    ResetPreviewGridColumnWidths();
                }
                catch { }
                finally { _isSyncing = false; }
            }), DispatcherPriority.Background);
        }

        private void PreviewGrid_AutoGeneratingColumn(object sender, DataGridAutoGeneratingColumnEventArgs e)
        {
            try
            {
                e.Column.MinWidth = 80;
                e.Column.Width = new DataGridLength(1, DataGridLengthUnitType.Auto);
            }
            catch { }
        }

        private void ResetPreviewGridColumnWidths()
        {
            try
            {
                if (PreviewGrid == null || PreviewGrid.Columns == null) return;
                foreach (var column in PreviewGrid.Columns)
                {
                    column.Width = new DataGridLength(0);
                    column.Width = new DataGridLength(1, DataGridLengthUnitType.Auto);
                }
            }
            catch { }
        }

        private void Cancel_Click(object sender, RoutedEventArgs e) => MessageBus.Publish(new AppMessages.NavigateBack());

        private bool TryParseProbabilityValue(string raw, out double value)
        {
            value = 0;
            if (string.IsNullOrWhiteSpace(raw)) { value = 0; return true; }
            string s = raw.Trim();
            bool hasPercent = s.EndsWith("%");
            if (hasPercent) s = s.TrimEnd('%').Trim();
            if (!double.TryParse(s, out double v)) return false;
            if (hasPercent) v = v / 100.0;
            value = v;
            return true;
        }

        private void Create_Click(object sender, RoutedEventArgs e) => TrySavePool(true);

        /// <summary>
        /// 保存卡池（新建或修改）。返回 true 表示保存成功（校验失败 / 用户取消时为 false）。
        /// </summary>
        private bool TrySavePool(bool navigateBackOnSuccess)
        {
            string poolName = (PoolNameBox.Text ?? "").Trim();
            if (string.IsNullOrEmpty(poolName))
            {
                CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Get("NewPool.EnterName"), LocalizationService.Get("NewPool.WarningTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            if (poolName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                CustomMessageBox.Show(Window.GetWindow(this),
                    LocalizationService.Format("NewPool.InvalidNameChars", PoolTextRules.InvalidFileNameCharsText),
                    LocalizationService.Get("NewPool.InvalidNameTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            string nameRuleErrorKey = GetPoolNameRuleErrorKey(poolName);
            if (nameRuleErrorKey != null)
            {
                CustomMessageBox.Show(Window.GetWindow(this),
                    LocalizationService.Get(nameRuleErrorKey),
                    LocalizationService.Get("NewPool.InvalidNameTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            // ★ 先提交正在编辑的单元格，确保查重与保存使用的是用户刚输入的名称
            try { PreviewGrid.CommitEdit(DataGridEditingUnit.Cell, true); } catch { }
            try { PreviewGrid.CommitEdit(DataGridEditingUnit.Row, true); } catch { }

            var dtView = PreviewGrid.ItemsSource as DataView;
            if (dtView == null || dtView.Table.Rows.Count == 0)
            {
                CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Get("NewPool.EmptyDrawTargetShort"), LocalizationService.Get("NewPool.WarningTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            string saveLocation = (SaveLocationBox.Text ?? "").Trim();
            if (string.IsNullOrEmpty(saveLocation))
            {
                CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Get("NewPool.ChooseSaveLocation"), LocalizationService.Get("NewPool.WarningTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            saveLocation = EnsureSelectBoxSuffix(saveLocation);
            if (!App.IsValidDirectoryPath(saveLocation))
            {
                CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Format("NewPool.SaveLocationInvalid", saveLocation), LocalizationService.Get("NewPool.SaveLocationInvalidTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            if (!App.IsDirectoryWritable(saveLocation))
            {
                CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Format("NewPool.SaveLocationNotWritable", saveLocation), LocalizationService.Get("NewPool.SaveLocationNotWritableTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            if (!ValidateIllegalSymbols(dtView.Table)) return false;

            if (!ValidateDuplicateObjects(dtView.Table)) return false;

            string probabilityColumn = null;
            foreach (DataColumn column in dtView.Table.Columns)
            {
                if (PoolTextRules.IsProbabilityHeader(column.ColumnName)) { probabilityColumn = column.ColumnName; break; }
            }

            if (ChkProbability.IsChecked == true && !HasActiveGachaStrategy() && HasProbabilityColumn()
                && probabilityColumn != null)
            {
                DataTable dt = dtView.Table;
                double sum = 0;
                foreach (DataRow row in dt.Rows)
                {
                    string probStr = row[probabilityColumn]?.ToString() ?? "";
                    if (!TryParseProbabilityValue(probStr, out double prob))
                    {
                        CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Format("NewPool.InvalidProbFormat", probStr), LocalizationService.Get("NewPool.ValidationFailed"), MessageBoxButton.OK, MessageBoxImage.Error);
                        return false;
                    }
                    sum += prob;
                }
                if (Math.Abs(sum - 1.0) > 0.001)
                {
                    CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Format("NewPool.ProbSumFormat", sum), LocalizationService.Get("NewPool.ValidationFailed"), MessageBoxButton.OK, MessageBoxImage.Error);
                    return false;
                }
            }

            if (!ValidateCategoryColumn(dtView.Table)) return false;

            if (_editPoolName != null)
            {
                var categoryMap = BuildCategoryMap();
                if (!ValidateAdvancedSettingsAfterEdit(categoryMap)) return false;
            }

            bool isLocked = ChkLock.IsChecked == true;
            string rawText = InputBox.Text.Trim();
            bool isNewPool = _editPoolName == null;

            PoolProtectionInfo startInfo = isNewPool
                ? new PoolProtectionInfo { State = PoolProtectionState.None }
                : PoolProtection.Inspect(_poolAbsoluteDir);

            // 旧版保护 / 损坏状态 / 缺少写凭据的受保护池统一走入口校验（旧版会迁移）。
            if (!isNewPool && startInfo.State != PoolProtectionState.None
                && (startInfo.State != PoolProtectionState.Protected || _writeAccess == null))
            {
                PoolWriteAccessResult gate = PoolProtectionService.RequireWriteAccess(
                    _poolAbsoluteDir, LocalizationService.Get("Main.Locked.ActionEdit"), Window.GetWindow(this));
                if (!gate.Allowed) return false;
                _writeAccess = gate.Access;
                startInfo = PoolProtection.Inspect(_poolAbsoluteDir);
            }

            bool wasProtected = startInfo.State == PoolProtectionState.Protected;
            if (!isNewPool && startInfo.State != PoolProtectionState.None && !wasProtected)
                return false;

            if (wasProtected && _writeAccess == null)
            {
                PoolWriteAccessResult gate = PoolProtectionService.RequireWriteAccess(
                    _poolAbsoluteDir, LocalizationService.Get("Main.Locked.ActionEdit"), Window.GetWindow(this));
                if (!gate.Allowed) return false;
                _writeAccess = gate.Access;
            }

            bool wantsUnprotect = wasProtected && !isLocked;
            bool wantsEnableProtection = isLocked && !wasProtected;

            // 受保护池改名不移动物理目录；解除保护 / 普通卡池仍按名称作为目录名。
            string physicalName = isNewPool
                ? poolName
                : ((wasProtected && isLocked)
                    ? Path.GetFileName(_poolAbsoluteDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                    : poolName);
            string finalPoolDir = Path.Combine(saveLocation, physicalName);

            string newPassword = null;
            string recoveryPath = null;
            if (wantsEnableProtection)
            {
                if (!PoolProtectionService.TryPromptNewProtection(
                        finalPoolDir, poolName, Window.GetWindow(this),
                        out newPassword, out recoveryPath, out bool canceled))
                {
                    return false;
                }
            }

            if (_editPoolName == null)
            {
                bool dirExists = Directory.Exists(finalPoolDir);
                bool hasDataFile = File.Exists(Path.Combine(finalPoolDir, "data.lock"))
                                || File.Exists(Path.Combine(finalPoolDir, "data.zip"))
                                || File.Exists(Path.Combine(finalPoolDir, "data.txt"));
                if (dirExists && hasDataFile)
                {
                    CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Get("NewPool.NameExists"), LocalizationService.Get("NewPool.Error"), MessageBoxButton.OK, MessageBoxImage.Error);
                    return false;
                }
                try
                {
                    if (!dirExists)
                    {
                        Directory.CreateDirectory(finalPoolDir);
                    }
                    _poolAbsoluteDir = finalPoolDir;

                    // 首次创建卡池时自动生成所在目录，并加入卡池扫描目录
                    try
                    {
                        Directory.CreateDirectory(saveLocation);
                        if (!App.SearchDirectories.Contains(saveLocation))
                        {
                            App.SearchDirectories.Add(saveLocation);
                            App.SaveSettings();
                        }
                    }
                    catch { }
                }
                catch (Exception ex)
                {
                    RuntimeLog.Error(ex, $"创建卡池目录失败：{finalPoolDir}");
                    CustomMessageBox.Show(Window.GetWindow(this),
                        LocalizationService.Format("NewPool.CreateDirFailed",
                            DescribeFileSystemError(ex, "NewPool.FileError")),
                        LocalizationService.Get("NewPool.Error"), MessageBoxButton.OK, MessageBoxImage.Error);
                    return false;
                }
            }
            else
            {
                if (!PathEquals(_poolAbsoluteDir, finalPoolDir))
                {
                    if (Directory.Exists(finalPoolDir))
                    {
                        CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Get("NewPool.TargetExists"), LocalizationService.Get("NewPool.Error"), MessageBoxButton.OK, MessageBoxImage.Error);
                        return false;
                    }
                    string oldDir = _poolAbsoluteDir;
                    string moveError;
                    if (!TryMoveDirectory(_poolAbsoluteDir, finalPoolDir, out moveError))
                    {
                        CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Format("NewPool.MoveFailed", moveError), LocalizationService.Get("NewPool.Error"), MessageBoxButton.OK, MessageBoxImage.Error);
                        return false;
                    }
                    _poolAbsoluteDir = finalPoolDir;

                    // ★ 修复：重命名/移动后，更新个性化设置中的绝对路径，防止后续无法找到文件
                    UpdatePersonalizationPathsAfterMove(oldDir, finalPoolDir);
                }
            }

            try
            {
                ApplyCoverToPoolDir(_poolAbsoluteDir);

                if (ChkProbability.IsChecked != true && !HasActiveGachaStrategy())
                {
                    string gachaFile = Path.Combine(_poolAbsoluteDir, "gacha_settings.ini");
                    if (File.Exists(gachaFile)) File.Delete(gachaFile);
                }

                SavePersonalizationFileToDir(dtView.Table);

                // 最后写入名单/保护容器并签名，保证签名清单覆盖上面的全部受保护文件改动。
                if (wantsEnableProtection)
                {
                    PoolProtectionError protectError = PoolProtectionService.CreateProtectionForUnprotected(
                        _poolAbsoluteDir, poolName, rawText,
                        newPassword ?? "", recoveryPath ?? "",
                        out PoolWriteAccess access, out string protectDetail);
                    if (protectError != PoolProtectionError.None)
                    {
                        ShowProtectionSaveError(protectDetail);
                        return false;
                    }
                    _writeAccess = access;
                }
                else if (wantsUnprotect)
                {
                    PoolProtectionError unprotectError = PoolProtectionService.UnprotectPool(
                        _poolAbsoluteDir, _writeAccess, rawText, out string unprotectDetail);
                    if (unprotectError != PoolProtectionError.None)
                    {
                        ShowProtectionSaveError(unprotectDetail);
                        return false;
                    }
                    _writeAccess = null;
                }
                else if (wasProtected)
                {
                    PoolProtectionError signError = PoolProtectionService.ResignAfterProtectedEdit(
                        _poolAbsoluteDir, _writeAccess, poolName, rawText, out string signDetail);
                    if (signError != PoolProtectionError.None)
                    {
                        ShowProtectionSaveError(signDetail);
                        return false;
                    }
                }
                else
                {
                    string txtPath = Path.Combine(_poolAbsoluteDir, "data.txt");
                    File.WriteAllText(txtPath, rawText, new UTF8Encoding(false));
                }

                EnsureSearchDirectory(saveLocation);
                MarkSaved();

                App.LastSelectedPoolDir = _poolAbsoluteDir;
                App.LastSelectedPoolName = poolName;
                App.SaveSettings();
                _editPoolName = Path.GetFileName(
                    _poolAbsoluteDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

                RuntimeLog.Info($"{(isNewPool ? "创建卡池" : "修改卡池")}成功：{poolName}，目录={finalPoolDir}，条目={dtView.Table.Rows.Count}");

                // 3.82.0-Snapshot-9：成功不再弹窗打断操作，改为窗口顶部吐司；只有失败才弹窗
                ToastNotification.ShowSuccess(Window.GetWindow(this),
                    isNewPool
                        ? LocalizationService.Format("NewPool.CreatedFormat", poolName)
                        : LocalizationService.Get("NewPool.Saved"));

                MessageBus.Publish(new AppMessages.PoolListChanged());
                if (navigateBackOnSuccess) MessageBus.Publish(new AppMessages.NavigateBack());
                return true;
            }
            catch (Exception ex)
            {
                RuntimeLog.Error(ex, $"保存卡池失败：{poolName}");
                CustomMessageBox.Show(Window.GetWindow(this),
                    LocalizationService.Format("NewPool.SaveFailed",
                        DescribeFileSystemError(ex, "NewPool.FileError")),
                    LocalizationService.Get("NewPool.Error"), MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
        }

        private const int MaxPoolNameLength = 255;

        /// <summary>
        /// Windows 对文件夹名还有额外限制：长度、末尾的英文句点 / 空格、保留设备名。
        /// 返回不可用原因的语言键；合法时返回 null。非法字符由调用处单独检查。
        /// </summary>
        private static string GetPoolNameRuleErrorKey(string poolName)
        {
            if (string.IsNullOrEmpty(poolName)) return null;
            if (poolName.Length > MaxPoolNameLength) return "NewPool.NameTooLong";
            if (poolName.EndsWith(".", StringComparison.Ordinal)
                || poolName.EndsWith(" ", StringComparison.Ordinal)) return "NewPool.InvalidNameEnding";
            if (IsWindowsReservedName(poolName)) return "NewPool.NameReserved";
            return null;
        }

        /// <summary>Windows 保留设备名（CON / PRN / AUX / NUL / COM1-9 / LPT1-9，带扩展名同样保留）。</summary>
        private static bool IsWindowsReservedName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            int dot = name.IndexOf('.');
            string stem = (dot >= 0 ? name.Substring(0, dot) : name).TrimEnd(' ');
            if (stem.Length == 0) return false;
            stem = stem.ToUpperInvariant();
            if (stem == "CON" || stem == "PRN" || stem == "AUX" || stem == "NUL") return true;
            return stem.Length == 4
                   && (stem.StartsWith("COM", StringComparison.Ordinal)
                       || stem.StartsWith("LPT", StringComparison.Ordinal))
                   && stem[3] >= '1' && stem[3] <= '9';
        }

        /// <summary>把文件系统异常转换为本地化原因，避免把 .NET 的英文标点和原始路径直接展示给用户。</summary>
        private static string DescribeFileSystemError(Exception ex, string prefix)
        {
            if (ex is System.Security.SecurityException || ex is UnauthorizedAccessException)
                return LocalizationService.Get(prefix + ".NoPermission");
            if (ex is PathTooLongException)
                return LocalizationService.Get(prefix + ".PathTooLong");
            if (ex is DirectoryNotFoundException)
                return LocalizationService.Get(prefix + ".NotFound");
            if (ex is ArgumentException || ex is NotSupportedException)
                return LocalizationService.Get(prefix + ".InvalidPath");
            if (ex is IOException)
                return LocalizationService.Get(prefix + ".Io");
            return LocalizationService.Get(prefix + ".Unknown");
        }

        /// <summary>保存受保护卡池失败时统一提示，不把内部异常细节单独弹成技术说明。</summary>
        private void ShowProtectionSaveError(string detail)
        {
            CustomMessageBox.Show(Window.GetWindow(this),
                LocalizationService.Format("PoolProtection.ResignFailedFormat", detail),
                LocalizationService.Get("Main.Common.Error"),
                MessageBoxButton.OK, MessageBoxImage.Error);
        }

        private void UpdatePersonalizationPathsAfterMove(string oldDir, string newDir)
        {
            if (_personalizationSettings == null || string.IsNullOrEmpty(oldDir) || string.IsNullOrEmpty(newDir)) return;

            string oldNormalized = NormalizePath(oldDir);
            string newNormalized = NormalizePath(newDir);

            Func<string, string> fixPath = (path) =>
            {
                if (string.IsNullOrEmpty(path)) return path;
                string full = NormalizePath(path);
                if (full.StartsWith(oldNormalized, StringComparison.OrdinalIgnoreCase))
                {
                    string relative = full.Substring(oldNormalized.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    return Path.Combine(newNormalized, relative);
                }
                return path;
            };

            _personalizationSettings.GlobalSoundFile = fixPath(_personalizationSettings.GlobalSoundFile);
            _personalizationSettings.BackgroundImage = fixPath(_personalizationSettings.BackgroundImage);

            if (_personalizationSettings.Items != null)
            {
                foreach (var item in _personalizationSettings.Items)
                {
                    if (item == null) continue;
                    item.AvatarFile = fixPath(item.AvatarFile);
                    item.IllustrationFile = fixPath(item.IllustrationFile);
                    item.SoundFile = fixPath(item.SoundFile);
                }
            }
        }

        private void SavePersonalizationFileToDir(DataTable dt)
        {
            try
            {
                if (string.IsNullOrEmpty(_poolAbsoluteDir)) return;
                if (!Directory.Exists(_poolAbsoluteDir)) Directory.CreateDirectory(_poolAbsoluteDir);

                string persFile = Path.Combine(_poolAbsoluteDir, "personalization.json");
                var normalized = PoolArchive.NormalizeAssetPaths(_personalizationSettings, _poolAbsoluteDir);

                var validNames = new HashSet<string>(StringComparer.Ordinal);
                if (dt != null && dt.Columns.Count > 0)
                {
                    string objectColumn = dt.Columns[0].ColumnName;
                    foreach (DataRow row in dt.Rows)
                    {
                        string name = (row[objectColumn]?.ToString() ?? "").Trim();
                        if (!string.IsNullOrEmpty(name)) validNames.Add(name);
                    }
                }

                var orphanedItems = new List<PersonalizationItem>();
                if (normalized.Items != null)
                {
                    foreach (var item in normalized.Items)
                    {
                        if (item == null) continue;
                        if (!validNames.Contains(item.ObjectName ?? ""))
                            orphanedItems.Add(item);
                    }
                }

                if (normalized.Items != null)
                {
                    normalized.Items = normalized.Items
                        .Where(x => x != null && validNames.Contains(x.ObjectName ?? ""))
                        .ToList();
                }

                var stillReferenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (normalized.Items != null)
                {
                    foreach (var it in normalized.Items)
                    {
                        if (it == null) continue;
                        if (!string.IsNullOrEmpty(it.AvatarFile)) stillReferenced.Add(it.AvatarFile);
                        if (!string.IsNullOrEmpty(it.IllustrationFile)) stillReferenced.Add(it.IllustrationFile);
                        if (!string.IsNullOrEmpty(it.SoundFile)) stillReferenced.Add(it.SoundFile);
                    }
                }
                if (!string.IsNullOrEmpty(normalized.GlobalSoundFile)) stillReferenced.Add(normalized.GlobalSoundFile);
                if (!string.IsNullOrEmpty(normalized.BackgroundImage)) stillReferenced.Add(normalized.BackgroundImage);

                foreach (var orphan in orphanedItems)
                {
                    if (orphan == null) continue;
                    TryDeleteAssetFile(orphan.AvatarFile, stillReferenced);
                    TryDeleteAssetFile(orphan.IllustrationFile, stillReferenced);
                    TryDeleteAssetFile(orphan.SoundFile, stillReferenced);
                }

                bool hasContent =
                    normalized.SoundMode != SoundMode.None
                    || normalized.AnimationMode != AnimationMode.Full
                    || normalized.EffectiveBackgroundMode != BackgroundMode.Default
                    || !string.IsNullOrEmpty(normalized.BackgroundImage)
                    || (!string.IsNullOrEmpty(normalized.GlobalSoundFile) && normalized.SoundMode == SoundMode.Global)
                    || (normalized.Items != null && normalized.Items.Count > 0);

                if (!hasContent)
                {
                    if (File.Exists(persFile)) { try { File.Delete(persFile); } catch { } }
                    return;
                }

                PersonalizationSettings.Save(normalized, persFile);
            }
            catch { }
        }

        private void TryDeleteAssetFile(string relPath, HashSet<string> stillReferenced)
        {
            if (string.IsNullOrEmpty(relPath)) return;
            if (stillReferenced != null && stillReferenced.Contains(relPath)) return;
            try
            {
                string fullPath = Path.Combine(_poolAbsoluteDir, relPath.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(fullPath))
                {
                    File.SetAttributes(fullPath, FileAttributes.Normal);
                    File.Delete(fullPath);
                }
            }
            catch { }
        }
    }
}

