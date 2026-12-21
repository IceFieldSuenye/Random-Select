using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media.Animation;
using RandomDrawer.Messaging;

namespace RandomDrawer
{
    public partial class AdvancedGachaPage_UC : UserControl, IConfirmLeave, IPageAnimation
    {
        private Dictionary<string, List<string>> _categoryMap = new Dictionary<string, List<string>>();
        public void PlayEnterAsReverseAnimation(Action onComplete) => PlayEnterAnimation(onComplete);
        private string _poolDir = "";
        private PoolWriteAccess _writeAccess = null;
        private bool _isLoading = true;
        private bool _hasSavedSettings;
        private bool _hasCustomColors = false;
        /// <summary>3.76：当前预设是否为「蔚蓝档案（新）」——只有它会显示招募积分的小 / 大保底。</summary>
        private bool _isBANew = false;
        private const string SUPPORTED_PRESET = "崩坏：星穹铁道";
        private const string BA_PRESET = "蔚蓝档案（旧）";
        private const string BA_PRESET_NEW = "蔚蓝档案（新）";
        private const string HSR_WARP_DEFAULT = "角色活动跃迁";
        private const string HSR_WARP_CHARACTER = "角色活动跃迁";
        private const string HSR_WARP_LIGHTCONE = "光锥活动跃迁";
        private const string HSR_WARP_STANDARD = "群星跃迁";
        private const int UpListDisplayThreshold = 2;
        private const string NoStudentOption = "（无学生）";

        private string _currentWarpType = HSR_WARP_DEFAULT;

        private List<string> _fourStarUpObjects = new List<string>();
        private List<string> _baMainUp3Stars = new List<string>();
        private List<string> _baSubUp3Stars = new List<string>();

        public GachaSettings Settings { get; private set; } = new GachaSettings();

        private string _stateSnapshotAtOpen = "";
        private string _stateSnapshotAtSave = "";
        private string _snapshotBeforeSub = null;

        private Action<AppMessages.OpenAdvancedGacha> _onOpenAdvancedGacha;
        private Action<AppMessages.MultiSelectFinished> _onMultiSelectFinished;
        private Action<AppMessages.CelebrationUpFinished> _onCelebrationUpFinished;

        public AdvancedGachaPage_UC()
        {
            InitializeComponent();
            _onOpenAdvancedGacha = OnOpenAdvancedGacha;
            _onMultiSelectFinished = OnMultiSelectFinished;
            _onCelebrationUpFinished = OnCelebrationUpFinished;
            MessageBus.Subscribe(_onOpenAdvancedGacha);
            MessageBus.Subscribe(_onMultiSelectFinished);
            MessageBus.Subscribe(_onCelebrationUpFinished);

            // 页面与两个规则面板都按可用宽度居中，并限制最大宽度：
            // 面板宽度固定后，内部的 * 列自然等宽，所有控件宽度一致。
            SizeChanged += (s, e) => UpdateLayoutWidths();
        }

        /// <summary>
        /// 内容区宽度：页面最多 1040、规则面板最多 960（= 200+260+40+200+260），
        /// 窗口不够宽时按可用宽度收缩，避免被裁掉。
        /// </summary>
        private void UpdateLayoutWidths()
        {
            try
            {
                double available = ActualWidth;
                if (available <= 0) return;

                if (PageRoot != null)
                    PageRoot.Width = Math.Max(320, Math.Min(1040, available - 40));

                double panelWidth = Math.Max(300, Math.Min(960, available - 80));
                if (SettingsPanel != null) SettingsPanel.Width = panelWidth;
                if (SettingsPanelBA != null) SettingsPanelBA.Width = panelWidth;

                // 顶部一行（启用开关 + 预设下拉）与规则面板同宽：
                // 这样预设下拉框的右边缘正好对齐「下方控件最右侧」。
                if (PresetHeader != null) PresetHeader.Width = panelWidth;

                // 同一列的还有：提示文字、底部说明、底部按钮 —— 都要与规则面板同宽，
                // 否则会贴到页面最右侧/最左侧，看起来像「没对齐」。
                if (FooterHintBar != null) FooterHintBar.Width = panelWidth;
                if (BottomBar != null) BottomBar.Width = panelWidth;
            }
            catch { }
        }

        public void PlayEnterAnimation(Action onComplete) => SlideInAnimationHelper.PlaySlideIn(this, 60, 0, onComplete);
        public void PlayExitAnimation(Action onComplete)
        {
            // 3.42：返回主界面时统一「整个页面向下淡出」
            SlideInAnimationHelper.PlaySlideOut(this, 0, 60, onComplete);
        }

        public string UnsavedLabel => LocalizationService.Get("Advanced.UnsavedDoc");

        public bool HasUnsavedChanges()
        {
            if (string.IsNullOrEmpty(_stateSnapshotAtOpen)) return false;
            string current = BuildStateSnapshot();
            return current != _stateSnapshotAtOpen && current != _stateSnapshotAtSave;
        }

        public bool CanLeave()
        {
            if (!HasUnsavedChanges()) return true;
            var choice = CustomMessageBox.ShowUnsavedChanges(Window.GetWindow(this),
                LocalizationService.Get("Advanced.UnsavedConfirm"));

            switch (choice)
            {
                case UnsavedChoice.Cancel: return false;
                case UnsavedChoice.Discard: return true;
                case UnsavedChoice.Keep:
                    bool saved = TrySaveAndValidate();
                    if (!saved) return false;
                    MarkSaved();
                    MessageBus.Publish(new AppMessages.AdvancedGachaFinished(_poolDir, true, Settings));
                    return true;
            }
            return false;
        }

        private string BuildStateSnapshot()
        {
            try
            {
                string preset = (ComboPreset?.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "";
                string warp = (ComboWarpType?.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "";

                return string.Format(
                    "En={0}|Ps={1}|Wp={2}|FS={3}|FSU={4}|F4S={5}|F4U={6}|P5N={7}|P5U={8}|P4U={9}|P4N={10}|SPS={11}|SPI={12}|F4P={13}|F5P={14}|HC={15}|BAPT={16}|BA3={17}|BA2={18}|BAU3={19}|BAU2={20}|BAMU={21}|BASU={22}|BA3P={23}|BA2P={24}|BAU3P={25}|BASU3P={26}|BAU2P={27}|BA2Pity={28}|HCBA={29}",
                    ChkEnable?.IsChecked == true ? "1" : "0",
                    preset, warp,
                    ComboFiveStar?.SelectedItem?.ToString() ?? "",
                    ComboFiveStarUp?.SelectedItem?.ToString() ?? "",
                    ComboFourStar?.SelectedItem?.ToString() ?? "",
                    string.Join(",", _fourStarUpObjects),
                    TxtFiveStarNonUpProb?.Text ?? "", TxtFiveStarUpProb?.Text ?? "",
                    TxtFourStarUpProb?.Text ?? "", TxtFourStarNonUpProb?.Text ?? "",
                    TxtSoftPityStart?.Text ?? "", TxtSoftPityIncrease?.Text ?? "",
                    TxtFourStarPity?.Text ?? "", TxtFiveStarPity?.Text ?? "",
                    ChkHighlightColors?.IsChecked == true ? "1" : "0",
                    ComboBAPoolType?.SelectedIndex.ToString() ?? "",
                    ComboBAThreeStar?.SelectedItem?.ToString() ?? "",
                    ComboBATwoStar?.SelectedItem?.ToString() ?? "",
                    ComboBAUp3Star?.SelectedItem?.ToString() ?? "",
                    GetSelectedUp2Star() ?? "",
                    string.Join(",", _baMainUp3Stars), string.Join(",", _baSubUp3Stars),
                    TxtBAThreeStarProb?.Text ?? "", TxtBATwoStarProb?.Text ?? "",
                    TxtBAUp3StarProb?.Text ?? "", TxtBASubUp3StarProb?.Text ?? "",
                    TxtBAUp2StarProb?.Text ?? "", TxtBA2StarPity?.Text ?? "",
                    ChkHighlightColorsBA?.IsChecked == true ? "1" : "0");
            }
            catch { return ""; }
        }

        private void ResetSnapshots()
        {
            string s = BuildStateSnapshot();
            _stateSnapshotAtOpen = s;
            _stateSnapshotAtSave = s;
            _snapshotBeforeSub = null;
        }

        private void MarkSaved() => _stateSnapshotAtSave = BuildStateSnapshot();

        private void PrepareNavigateToSubPage()
        {
            _snapshotBeforeSub = _stateSnapshotAtOpen;
            _stateSnapshotAtOpen = BuildStateSnapshot();
        }

        private void RestoreSnapshotAfterSubPage()
        {
            if (_snapshotBeforeSub != null)
            {
                _stateSnapshotAtOpen = _snapshotBeforeSub;
                _snapshotBeforeSub = null;
            }
        }

        private bool TrySaveGachaSettings()
        {
            try
            {
                if (string.IsNullOrEmpty(_poolDir)) return false;
                if (!Directory.Exists(_poolDir)) Directory.CreateDirectory(_poolDir);

                // 页面自身兜底：受保护池必须有写凭据，不能只依赖入口页面是否验密。
                if (PoolProtection.Inspect(_poolDir).State != PoolProtectionState.None
                    && _writeAccess == null)
                {
                    PoolWriteAccessResult accessResult = PoolProtectionService.RequireWriteAccess(
                        _poolDir, LocalizationService.Get("Main.Locked.ActionEdit"),
                        Window.GetWindow(this));
                    if (!accessResult.Allowed) return false;
                    _writeAccess = accessResult.Access;
                }

                string file = Path.Combine(_poolDir, "gacha_settings.ini");
                GachaSettings.SaveSettingsToFile(Settings, file);

                if (_writeAccess != null)
                {
                    PoolProtectionError signError = PoolProtectionService.ResignAfterProtectedEdit(
                        _poolDir, _writeAccess, null, null, out string signDetail);
                    if (signError != PoolProtectionError.None)
                    {
                        RuntimeLog.Error("高级抽卡规则保存后重签失败：" + _poolDir + "，" + signError + " " + signDetail);
                        CustomMessageBox.Show(Window.GetWindow(this),
                            LocalizationService.Format("PoolProtection.ResignFailedFormat", signDetail),
                            LocalizationService.Get("Main.Common.Error"),
                            MessageBoxButton.OK, MessageBoxImage.Error);
                        return false;
                    }
                }

                return true;
            }
            catch { return false; }
        }

        private void OnOpenAdvancedGacha(AppMessages.OpenAdvancedGacha msg)
        {
            if (msg == null) return;
            Dispatcher.Invoke(new Action(() =>
            {
                // ★ 先藏起来再灌数据：页面是缓存的实例，直接切过来会先闪一帧上一个卡池的旧内容
                if (PageRoot != null) PageRoot.Opacity = 0;

                _categoryMap = msg.CategoryMap ?? new Dictionary<string, List<string>>();
                _poolDir = msg.PoolDir ?? "";
                _writeAccess = msg.Access;
                Settings = msg.InitialSettings ?? new GachaSettings();
                _hasSavedSettings = (msg.InitialSettings != null && msg.InitialSettings.Enabled);

                // ★ 接收是否有自定义颜色（用于互斥判断）
                _hasCustomColors = msg.HasCustomColors;

                _currentWarpType = string.IsNullOrEmpty(Settings.WarpType) ? HSR_WARP_DEFAULT : Settings.WarpType;

                ReinitializeUI();

                // 数据与布局都就绪后再显示，避免旧内容闪一下
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    try { if (PageRoot != null) PageRoot.Opacity = 1; } catch { }
                }), System.Windows.Threading.DispatcherPriority.Loaded);
            }));
        }

        private void OnMultiSelectFinished(AppMessages.MultiSelectFinished msg)
        {
            if (msg == null) return;
            Dispatcher.Invoke(new Action(() =>
            {
                RestoreSnapshotAfterSubPage();
                if (!msg.Ok) return;
                _fourStarUpObjects = (msg.SelectedItems ?? new List<string>()).ToList();
                UpdateFourStarUpDisplay();
            }));
        }

        private void OnCelebrationUpFinished(AppMessages.CelebrationUpFinished msg)
        {
            if (msg == null) return;
            Dispatcher.Invoke(new Action(() =>
            {
                RestoreSnapshotAfterSubPage();
                if (!msg.Ok) return;

                _baMainUp3Stars = string.IsNullOrEmpty(msg.MainUp) ? new List<string>() : new List<string> { msg.MainUp };
                _baSubUp3Stars = (msg.SubUps ?? new List<string>()).Where(x => !_baMainUp3Stars.Contains(x)).Distinct().ToList();
                UpdateBACelebrationDisplay();

                if (_baSubUp3Stars.Count == 0 && TxtBASubUp3StarProb != null)
                {
                    bool o = _isLoading;
                    _isLoading = true;
                    TxtBASubUp3StarProb.Text = "";
                    _isLoading = o;
                }
            }));
        }

        private void ReinitializeUI()
        {
            _isLoading = true;
            var categories = _categoryMap.Keys.ToList();
            // ★ 5 星 / 4 星的分类可能跨多个（光锥 / 群星跃迁），列表里额外给出一个合并项
            ComboFiveStar.ItemsSource = BuildCategoryItems("5星");
            ComboFourStar.ItemsSource = BuildCategoryItems("4星");
            ComboBAThreeStar.ItemsSource = categories.ToList();
            ComboBATwoStar.ItemsSource = categories.ToList();

            if (ComboPreset.Items.Count > 0) ComboPreset.SelectedIndex = 0;
            if (ComboWarpType.Items.Count > 0) ComboWarpType.SelectedIndex = 0;
            if (ComboBAPoolType.Items.Count > 0) ComboBAPoolType.SelectedIndex = 0;

            ApplySettingsToUI();
            _isLoading = false;
            UpdateUIState();
            ApplyBAPoolTypeUI();
            UpdatePityNText();
            UpdateHSRThreeStarProb();
            ApplyColorExclusion();
            ResetSnapshots();
        }

        private bool PoolHasPersonalizationColors()
        {
            return _hasCustomColors;
        }

        private void ApplyColorExclusion()
        {
            bool hasColors = PoolHasPersonalizationColors();

            if (ChkHighlightColors != null)
            {
                ChkHighlightColors.IsEnabled = !hasColors;
                if (hasColors) ChkHighlightColors.IsChecked = false;
                ChkHighlightColors.ToolTip = hasColors
                    ? LocalizationService.Get("Advanced.CategoryColorConflict")
                    : null;
            }

            if (ChkHighlightColorsBA != null)
            {
                ChkHighlightColorsBA.IsEnabled = !hasColors;
                if (hasColors) ChkHighlightColorsBA.IsChecked = false;
                ChkHighlightColorsBA.ToolTip = hasColors
                    ? LocalizationService.Get("Advanced.CategoryColorConflict")
                    : null;
            }
        }

        private void ShowDeveloping(bool show)
        {
            if (DevelopingPanel == null) return;
            DevelopingPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            try
            {
                // 和其它页面用同一个转圈图标（\uF16A），禁用动画时也照常转
                if (DevelopingSpinner != null)
                {
                    if (show) DevelopingSpinner.Start();
                    else DevelopingSpinner.Stop();
                }
            }
            catch { }
        }

        private void RebuildUp2StarComboBox(string category, string initialSelection)
        {
            if (ComboBAUp2Star == null) return;
            ComboBAUp2Star.Items.Clear();
            // 不再放「(无学生)」占位项：未选择时按钮显示「点击选择」，与 UP3 一致
            if (!string.IsNullOrEmpty(category) && _categoryMap != null && _categoryMap.ContainsKey(category))
            {
                foreach (var name in _categoryMap[category])
                    ComboBAUp2Star.Items.Add(new ComboBoxItem { Content = name, Tag = name });
            }
            if (!string.IsNullOrEmpty(initialSelection))
            {
                foreach (ComboBoxItem item in ComboBAUp2Star.Items)
                {
                    if ((item.Tag as string) == initialSelection) { ComboBAUp2Star.SelectedItem = item; return; }
                }
            }
            ComboBAUp2Star.SelectedIndex = -1;
        }

        private string GetSelectedUp2Star()
        {
            if (ComboBAUp2Star?.SelectedItem is ComboBoxItem item) return item.Tag as string;
            return null;
        }

        private void SyncUp2StarProbEnabled()
        {
            if (TxtBAUp2StarProb == null) return;
            bool hasUp2 = !string.IsNullOrEmpty(GetSelectedUp2Star());
            TxtBAUp2StarProb.IsEnabled = hasUp2;
        }

        private void ApplySettingsToUI()
        {
            ChkEnable.IsChecked = Settings.Enabled;

            // ★ 3.76：先按预设重建「卡池类型」下拉（新预设没有常驻招募），再往里填值
            string presetNow = (ComboPreset.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? SUPPORTED_PRESET;
            ApplyBAVersionUI(presetNow == BA_PRESET_NEW);

            if (_hasSavedSettings)
            {
                if (!string.IsNullOrEmpty(Settings.PresetName))
                {
                    foreach (ComboBoxItem item in ComboPreset.Items)
                        if (item.Tag?.ToString() == Settings.PresetName) { ComboPreset.SelectedItem = item; break; }
                }
                if (!string.IsNullOrEmpty(Settings.WarpType))
                {
                    foreach (ComboBoxItem item in ComboWarpType.Items)
                        if (item.Tag?.ToString() == Settings.WarpType) { ComboWarpType.SelectedItem = item; break; }
                }

                try
                {
                    // ★ 分类可能是「5星角色,5星光锥」这种合并值，不能再按单个 key 判断
                    var fiveItems = GetItemsForCategories(Settings.FiveStarCategory);
                    if (!string.IsNullOrEmpty(Settings.FiveStarCategory) && fiveItems.Count > 0)
                    {
                        ComboFiveStar.SelectedItem = Settings.FiveStarCategory;
                        ComboFiveStarUp.IsEnabled = true;
                        ComboFiveStarUp.ItemsSource = fiveItems;
                        if (!string.IsNullOrEmpty(Settings.FiveStarUpObject))
                            ComboFiveStarUp.SelectedItem = Settings.FiveStarUpObject;
                    }
                    var fourItems = GetItemsForCategories(Settings.FourStarCategory);
                    if (!string.IsNullOrEmpty(Settings.FourStarCategory) && fourItems.Count > 0)
                    {
                        ComboFourStar.SelectedItem = Settings.FourStarCategory;
                        _fourStarUpObjects = ParseUpObjectsString(Settings.FourStarUpObjects);
                        UpdateFourStarUpDisplay();
                    }
                    TxtFiveStarNonUpProb.Text = Settings.FiveStarNonUpProb.ToString("F3");
                    TxtFiveStarUpProb.Text = Settings.FiveStarUpProb.ToString("F3");
                    TxtFourStarUpProb.Text = Settings.FourStarUpProb.ToString("F3");
                    TxtFourStarNonUpProb.Text = Settings.FourStarNonUpProb.ToString("F3");
                    TxtSoftPityStart.Text = Settings.SoftPityStart.ToString();
                    TxtSoftPityIncrease.Text = Settings.SoftPityIncrease.ToString("F2");
                    TxtFourStarPity.Text = Settings.FourStarPity.ToString();
                    TxtFiveStarPity.Text = Settings.FiveStarPity.ToString();
                    UpdateHSRThreeStarProb();

                    if (ChkHighlightColors != null) ChkHighlightColors.IsChecked = Settings.EnableHighlightColors;

                    SelectBAPoolType(Settings.BAPoolType);

                    if (!string.IsNullOrEmpty(Settings.BA3StarCategory) && _categoryMap.ContainsKey(Settings.BA3StarCategory))
                    {
                        ComboBAThreeStar.SelectedItem = Settings.BA3StarCategory;
                        ComboBAUp3Star.ItemsSource = _categoryMap[Settings.BA3StarCategory];
                        if (!string.IsNullOrEmpty(Settings.BAUp3Star)) ComboBAUp3Star.SelectedItem = Settings.BAUp3Star;
                    }
                    if (!string.IsNullOrEmpty(Settings.BA2StarCategory) && _categoryMap.ContainsKey(Settings.BA2StarCategory))
                    {
                        ComboBATwoStar.SelectedItem = Settings.BA2StarCategory;
                        RebuildUp2StarComboBox(Settings.BA2StarCategory, Settings.BAUp2Star);
                    }
                    TxtBAThreeStarProb.Text = Settings.BA3StarProb.ToString("0.####");
                    TxtBATwoStarProb.Text = Settings.BA2StarProb.ToString("0.####");
                    TxtBA2StarPity.Text = Settings.BA2StarPity.ToString();
                    if (TxtBASmallPity != null) TxtBASmallPity.Text = (Settings.BASmallPity > 0 ? Settings.BASmallPity : 100).ToString();
                    if (TxtBABigPity != null) TxtBABigPity.Text = (Settings.BABigPity > 0 ? Settings.BABigPity : 200).ToString();
                    TxtBAUp3StarProb.Text = Settings.BAUp3StarProb.ToString("0.####");
                    TxtBASubUp3StarProb.Text = Settings.BASubUp3StarProb.ToString("0.####");
                    TxtBAUp2StarProb.Text = !string.IsNullOrEmpty(Settings.BAUp2Star) ? Settings.BAUp2StarProb.ToString("0.####") : "";

                    _baMainUp3Stars = ParseUpObjectsString(Settings.BAMainUp3Stars).Take(1).ToList();
                    _baSubUp3Stars = ParseUpObjectsString(Settings.BASubUp3Stars);
                    if (_baMainUp3Stars.Count > 0) _baSubUp3Stars = _baSubUp3Stars.Where(x => x != _baMainUp3Stars[0]).ToList();

                    UpdateBACelebrationDisplay();
                    UpdateBAOneStarProb();
                    UpdatePityNText();
                    SyncUp2StarProbEnabled();

                    if (ChkHighlightColorsBA != null) ChkHighlightColorsBA.IsChecked = Settings.EnableHighlightColorsBA;
                }
                catch { }
            }
            else
            {
                if (ComboBAPoolType.Items.Count > 0) ComboBAPoolType.SelectedIndex = 0;
                UpdateBAOneStarProb();
                UpdatePityNText();
            }
        }

        /// <summary>
        /// 分类下拉的候选项：池里的全部分类 + 一个「同一星级合并项」（例如 5星角色,5星光锥）。
        /// 光锥活动跃迁的 4 星、群星跃迁的 5/4 星都是跨分类的，必须有合并项可选。
        /// </summary>
        private List<string> BuildCategoryItems(string starKeyword)
        {
            var all = _categoryMap?.Keys?.OrderBy(k => k, StringComparer.Ordinal).ToList() ?? new List<string>();
            var result = new List<string>(all);

            var sameStar = all.Where(c => (c ?? "").Contains(starKeyword)).ToList();
            if (sameStar.Count >= 2)
            {
                string combined = string.Join(",", sameStar);
                if (!result.Contains(combined)) result.Add(combined);
            }
            return result;
        }

        /// <summary>按（可能是逗号分隔的）分类取对象列表。</summary>
        private List<string> GetItemsForCategories(string categories)
        {
            var result = new List<string>();
            if (_categoryMap == null) return result;

            foreach (string part in SplitCategoryNames(categories))
            {
                if (_categoryMap.TryGetValue(part, out var list) && list != null)
                    foreach (var item in list)
                        if (!result.Contains(item)) result.Add(item);
            }
            return result;
        }

        private static List<string> SplitCategoryNames(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return new List<string>();

            return raw.Split(new[] { ',', '，', ';', '；', '、' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim())
                .Where(x => x.Length > 0)
                .ToList();
        }

        /// <summary>两个分类配置是否指向同一批分类（合并项与单个分类也能正确比较）。</summary>
        private static bool SameCategorySet(string a, string b)
        {
            var left = SplitCategoryNames(a).OrderBy(x => x, StringComparer.Ordinal).ToList();
            var right = SplitCategoryNames(b).OrderBy(x => x, StringComparer.Ordinal).ToList();
            return left.Count == right.Count && left.SequenceEqual(right, StringComparer.Ordinal);
        }

        private static string CurrentWarpType(ComboBox combo, string fallback)
        {
            return (combo?.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? fallback;
        }
        private List<string> ParseUpObjectsString(string s)
        {
            if (string.IsNullOrEmpty(s)) return new List<string>();
            return s.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(x => x.Trim()).Where(x => !string.IsNullOrEmpty(x)).ToList();
        }

        private static double TryParseProbLoose(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return 0;
            s = s.Trim();
            bool hasPercent = s.EndsWith("%");
            if (hasPercent) s = s.TrimEnd('%').Trim();
            if (!double.TryParse(s, out double v)) return 0;
            return hasPercent ? v / 100.0 : v;
        }

        private static double TryParseHSRPercent(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return 0;
            s = s.Trim();
            if (s.EndsWith("%")) s = s.TrimEnd('%').Trim();
            if (!double.TryParse(s, out double v)) return 0;
            return v;
        }

        private void UpdateBAOneStarProb()
        {
            if (TxtBAOneStarProb == null) return;
            string threeText = TxtBAThreeStarProb?.Text ?? "";
            string twoText = TxtBATwoStarProb?.Text ?? "";
            if (string.IsNullOrWhiteSpace(threeText) && string.IsNullOrWhiteSpace(twoText)) { TxtBAOneStarProb.Text = "-"; return; }
            double three = TryParseProbLoose(threeText);
            double two = TryParseProbLoose(twoText);
            double one = 1.0 - three - two;
            if (one < 0) one = 0;
            TxtBAOneStarProb.Text = one.ToString("0.####");
        }

        private void UpdateHSRThreeStarProb()
        {
            if (TxtThreeStarProb == null) return;
            double p5n = TryParseHSRPercent(TxtFiveStarNonUpProb?.Text ?? "");
            double p5u = TryParseHSRPercent(TxtFiveStarUpProb?.Text ?? "");
            double p4u = TryParseHSRPercent(TxtFourStarUpProb?.Text ?? "");
            double p4n = TryParseHSRPercent(TxtFourStarNonUpProb?.Text ?? "");

            // 群星跃迁没有 UP 项：3 星概率 = 100% - 5星基础 - 4星基础
            if (CurrentWarpType(ComboWarpType, HSR_WARP_DEFAULT) == HSR_WARP_STANDARD)
            {
                p5u = 0; p4u = 0;
            }

            double three = 100.0 - p5n - p5u - p4u - p4n;
            if (three < 0) three = 0;
            TxtThreeStarProb.Text = three.ToString("F3");
        }

        private void UpdatePityNText()
        {
            if (RunPityN == null) return;

            // 只有填入有效的抽数才显示「每 N 次抽取必得 2星或以上学生」的提示
            string txt = (TxtBA2StarPity?.Text ?? "").Trim();
            bool valid = int.TryParse(txt, out int n) && n >= 1 && n <= 9999;

            if (TxtPityHint != null)
                TxtPityHint.Visibility = valid ? Visibility.Visible : Visibility.Collapsed;

            if (RunPityN != null) RunPityN.Text = valid ? n.ToString() : "N";
        }

        private string FormatUpList(string prefix, List<string> list)
        {
            if (list == null || list.Count == 0) return "";
            if (list.Count <= UpListDisplayThreshold) return LocalizationService.Format("Advanced.UpListFormat", prefix, string.Join(",", list));
            return LocalizationService.Format("Advanced.UpManyFormat", prefix, list[0], list.Count);
        }

        private void UpdateFourStarUpDisplay()
        {
            if (TxtFourStarUpDisplay == null) return;
            if (_fourStarUpObjects.Count == 0)
            {
                TxtFourStarUpDisplay.Text = LocalizationService.Get("Advanced.ClickToSelect");
                IconFourStarUp.Visibility = Visibility.Visible;
            }
            else
            {
                TxtFourStarUpDisplay.Text = string.Join(", ", _fourStarUpObjects);
                IconFourStarUp.Visibility = Visibility.Collapsed;
            }
        }

        private void UpdateBACelebrationDisplay()
        {
            if (TxtBACelebrationUp3Display == null || IconBACelebrationUp3 == null) return;
            if (_baMainUp3Stars.Count == 0 && _baSubUp3Stars.Count == 0)
            {
                TxtBACelebrationUp3Display.Text = LocalizationService.Get("Advanced.ClickToSelect");
                IconBACelebrationUp3.Visibility = Visibility.Visible;
            }
            else
            {
                var parts = new List<string>();
                if (_baMainUp3Stars.Count > 0) parts.Add(LocalizationService.Format("Advanced.UpMainFormat", _baMainUp3Stars[0]));
                if (_baSubUp3Stars.Count > 0) parts.Add(FormatUpList(LocalizationService.Get("Advanced.UpSubPrefix"), _baSubUp3Stars));
                TxtBACelebrationUp3Display.Text = string.Join(" | ", parts);
                IconBACelebrationUp3.Visibility = Visibility.Collapsed;
            }
        }

        private void UpdateUIState()
        {
            bool enabled = ChkEnable.IsChecked == true;
            ComboPreset.IsEnabled = enabled;
            if (BtnDefault != null) BtnDefault.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;

            string preset = (ComboPreset.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? SUPPORTED_PRESET;

            if (!enabled)
            {
                if (WarpTypePanel != null) WarpTypePanel.Visibility = Visibility.Collapsed;
                SettingsPanel.Visibility = Visibility.Collapsed;
                SettingsPanelBA.Visibility = Visibility.Collapsed;
                ShowDeveloping(false);
                TxtFooterHint.Visibility = Visibility.Collapsed;
            }
            else if (preset == SUPPORTED_PRESET)
            {
                if (WarpTypePanel != null) WarpTypePanel.Visibility = Visibility.Visible;
                SettingsPanelBA.Visibility = Visibility.Collapsed;

                // ★ 三个跃迁类型共用同一套 HSR 面板：光锥 / 群星只是标签、默认值与 UP 项不同
                string warpType = CurrentWarpType(ComboWarpType, HSR_WARP_DEFAULT);
                SettingsPanel.Visibility = Visibility.Visible;
                ShowDeveloping(false);
                TxtFooterHint.Visibility = Visibility.Visible;
                ApplyWarpTypeLabels(warpType);
            }
            else if (preset == BA_PRESET || preset == BA_PRESET_NEW)
            {
                if (WarpTypePanel != null) WarpTypePanel.Visibility = Visibility.Collapsed;
                SettingsPanel.Visibility = Visibility.Collapsed;
                SettingsPanelBA.Visibility = Visibility.Visible;
                ShowDeveloping(false);
                TxtFooterHint.Visibility = Visibility.Visible;
                // ★ 3.76：「蔚蓝档案（新）」复用旧面板，额外显示招募积分的小 / 大保底；
                //   新预设没有「常驻招募」，下拉里的那一项禁用掉。
                ApplyBAVersionUI(preset == BA_PRESET_NEW);
                ApplyBAPoolTypeUI();
            }
            else
            {
                if (WarpTypePanel != null) WarpTypePanel.Visibility = Visibility.Collapsed;
                SettingsPanel.Visibility = Visibility.Collapsed;
                SettingsPanelBA.Visibility = Visibility.Collapsed;
                ShowDeveloping(true);
                TxtFooterHint.Visibility = Visibility.Collapsed;
            }
        }

        /// <summary>按跃迁类型切换 HSR 面板的标签与可见项（角色 / 光锥 / 群星）。</summary>
        private void ApplyWarpTypeLabels(string warpType)
        {
            bool standard = warpType == HSR_WARP_STANDARD;
            bool lightCone = warpType == HSR_WARP_LIGHTCONE;

            try
            {
                if (LblFiveStarCategory != null)
                    LblFiveStarCategory.Text = standard ? LocalizationService.Get("Advanced.Label.FiveStarCategory.Standard") : lightCone ? LocalizationService.Get("Advanced.Label.FiveStarCategory.LightCone") : LocalizationService.Get("Advanced.Label.FiveStarCategory.Character");
                if (LblFourStarCategory != null)
                    LblFourStarCategory.Text = LocalizationService.Get("Advanced.Label.FourStarCategory");   // ★ 三种跃迁的 4 星池都同时包含角色与光锥
                if (LblThreeStarProb != null)
                    LblThreeStarProb.Text = LocalizationService.Get("Advanced.Label.ThreeStarProb");            // ★ 3 星都是光锥

                if (LblFiveStarUp != null)
                {
                    LblFiveStarUp.Text = lightCone ? LocalizationService.Get("Advanced.Label.FiveStarUp.LightCone") : LocalizationService.Get("Advanced.Label.FiveStarUp.Character");
                    LblFiveStarUp.Visibility = standard ? Visibility.Collapsed : Visibility.Visible;
                }
                if (LblFourStarUp != null)
                {
                    LblFourStarUp.Text = lightCone ? LocalizationService.Get("Advanced.Label.FourStarUp.LightCone") : LocalizationService.Get("Advanced.Label.FourStarUp.Character");
                    LblFourStarUp.Visibility = standard ? Visibility.Collapsed : Visibility.Visible;
                }
                if (ComboFiveStarUp != null)
                    ComboFiveStarUp.Visibility = standard ? Visibility.Collapsed : Visibility.Visible;
                if (BtnFourStarUp != null)
                    BtnFourStarUp.Visibility = standard ? Visibility.Collapsed : Visibility.Visible;

                if (LblFiveStarUpProb != null)
                {
                    LblFiveStarUpProb.Text = LocalizationService.Get("Advanced.Label.FiveStarUpProb");
                    LblFiveStarUpProb.Visibility = standard ? Visibility.Collapsed : Visibility.Visible;
                }
                if (TxtFiveStarUpProb != null)
                    TxtFiveStarUpProb.Visibility = standard ? Visibility.Collapsed : Visibility.Visible;
                if (LblFourStarUpProb != null)
                {
                    LblFourStarUpProb.Text = LocalizationService.Get("Advanced.Label.FourStarUpProb");
                    LblFourStarUpProb.Visibility = standard ? Visibility.Collapsed : Visibility.Visible;
                }
                if (TxtFourStarUpProb != null)
                    TxtFourStarUpProb.Visibility = standard ? Visibility.Collapsed : Visibility.Visible;

                if (LblFiveStarNonUpProb != null)
                    LblFiveStarNonUpProb.Text = standard ? LocalizationService.Get("Advanced.Label.FiveStarBaseProb") : LocalizationService.Get("Advanced.Label.FiveStarNonUpProb");
                if (LblFourStarNonUpProb != null)
                {
                    LblFourStarNonUpProb.Text = standard ? LocalizationService.Get("Advanced.Label.FourStarBaseProb") : LocalizationService.Get("Advanced.Label.FourStarNonUpProb");

                    // 群星跃迁没有 UP 行：4 星分类放到第 0 行右侧、4 星基础概率放到第 2 行右侧，
                    // 让右侧竖列也被填满（其余类型恢复原来的行/列）。
                    if (LblFourStarCategory != null)
                    {
                        Grid.SetRow(LblFourStarCategory, standard ? 0 : 1);
                        Grid.SetColumn(LblFourStarCategory, standard ? 3 : 0);
                        Grid.SetColumnSpan(LblFourStarCategory, 1);
                    }
                    if (ComboFourStar != null)
                    {
                        Grid.SetRow(ComboFourStar, standard ? 0 : 1);
                        Grid.SetColumn(ComboFourStar, standard ? 4 : 1);
                    }

                    Grid.SetRow(LblFourStarNonUpProb, standard ? 2 : 3);
                    Grid.SetColumn(LblFourStarNonUpProb, 3);
                    Grid.SetColumnSpan(LblFourStarNonUpProb, 1);
                    if (TxtFourStarNonUpProb != null)
                    {
                        Grid.SetRow(TxtFourStarNonUpProb, standard ? 2 : 3);
                        Grid.SetColumn(TxtFourStarNonUpProb, 4);
                    }
                }

                if (TxtThreeStarHint != null)
                {
                    TxtThreeStarHint.Inlines.Clear();
                    var icon = new Run("\uE783") { FontFamily = App.IconFontFamily, FontSize = 14 };
                    icon.SetResourceReference(Run.ForegroundProperty, "Fg_666666");
                    TxtThreeStarHint.Inlines.Add(icon);
                    TxtThreeStarHint.Inlines.Add(new Run(standard
                        ? LocalizationService.Get("Advanced.Hint.ThreeStarProbStandard")
                        : LocalizationService.Get("Advanced.Hint.ThreeStarProbOther")));
                }
            }
            catch { }
        }

        /// <summary>切换跃迁类型时自动挑一个合适的分类（合并项优先），避免用户每次都要手动翻。</summary>
        private void AutoSelectWarpCategories(string warpType)
        {
            try
            {
                if (_categoryMap == null || _categoryMap.Count == 0) return;

                bool standard = warpType == HSR_WARP_STANDARD;
                bool lightCone = warpType == HSR_WARP_LIGHTCONE;

                // 角色活动跃迁保持用户的选择；光锥 / 群星按类型选默认分类
                if (lightCone)
                {
                    SelectCategoryPreferred(ComboFiveStar, "5星", "光锥");
                    SelectCategoryPreferred(ComboFourStar, "4星", null);
                }
                else if (standard)
                {
                    SelectCategoryPreferred(ComboFiveStar, "5星", null, preferCombined: true);
                    SelectCategoryPreferred(ComboFourStar, "4星", null, preferCombined: true);
                }
            }
            catch { }
        }

        /// <summary>
        /// 在分类下拉里选一个：优先包含 keyword2 的分类；preferCombined 时优先合并项。
        /// 选不到就保持原样。
        /// </summary>
        private void SelectCategoryPreferred(ComboBox combo, string starKeyword, string keyword2, bool preferCombined = false)
        {
            if (combo == null || combo.Items.Count == 0) return;

            string best = null;
            foreach (object obj in combo.Items)
            {
                string text = obj?.ToString() ?? "";
                if (string.IsNullOrEmpty(text)) continue;
                if (starKeyword != null && !text.Contains(starKeyword)) continue;
                if (keyword2 != null && !text.Contains(keyword2)) continue;

                bool combined = text.Contains(',');
                if (preferCombined == combined) { best = text; break; }
                if (best == null) best = text;
            }

            if (best != null) combo.SelectedItem = best;
        }
        private void ApplyBAPoolTypeUI()
        {
            if (ComboBAPoolType == null) return;
            string poolType = GetSelectedBAPoolType();

            if (poolType == "常驻招募")
            {
                if (LblBAUp3Star != null) LblBAUp3Star.Visibility = Visibility.Collapsed;
                if (ComboBAUp3Star != null) ComboBAUp3Star.Visibility = Visibility.Collapsed;
                if (BtnBACelebrationUp3 != null) BtnBACelebrationUp3.Visibility = Visibility.Collapsed;
                if (LblBAUp3Prob != null) LblBAUp3Prob.Visibility = Visibility.Collapsed;
                if (TxtBAUp3StarProb != null) TxtBAUp3StarProb.Visibility = Visibility.Collapsed;
                if (LblBASubUp3Prob != null) LblBASubUp3Prob.Visibility = Visibility.Collapsed;
                if (TxtBASubUp3StarProb != null) TxtBASubUp3StarProb.Visibility = Visibility.Collapsed;
                if (LblBAUp2Star != null) LblBAUp2Star.Visibility = Visibility.Collapsed;
                if (ComboBAUp2Star != null) ComboBAUp2Star.Visibility = Visibility.Collapsed;
                if (LblBAUp2Prob != null) LblBAUp2Prob.Visibility = Visibility.Collapsed;
                if (TxtBAUp2StarProb != null) TxtBAUp2StarProb.Visibility = Visibility.Collapsed;
            }
            else if (poolType == "限时招募")
            {
                if (LblBAUp3Star != null) LblBAUp3Star.Visibility = Visibility.Visible;
                if (ComboBAUp3Star != null) ComboBAUp3Star.Visibility = Visibility.Visible;
                if (BtnBACelebrationUp3 != null) BtnBACelebrationUp3.Visibility = Visibility.Collapsed;
                if (LblBAUp3Prob != null) { LblBAUp3Prob.Visibility = Visibility.Visible; LblBAUp3Prob.Text = LocalizationService.Get("Advanced.Label.BAUp3Prob"); }
                if (TxtBAUp3StarProb != null) TxtBAUp3StarProb.Visibility = Visibility.Visible;
                if (LblBASubUp3Prob != null) LblBASubUp3Prob.Visibility = Visibility.Collapsed;
                if (TxtBASubUp3StarProb != null) TxtBASubUp3StarProb.Visibility = Visibility.Collapsed;
                if (LblBAUp2Star != null) LblBAUp2Star.Visibility = Visibility.Visible;
                if (ComboBAUp2Star != null) ComboBAUp2Star.Visibility = Visibility.Visible;
                if (LblBAUp2Prob != null) LblBAUp2Prob.Visibility = Visibility.Visible;
                if (TxtBAUp2StarProb != null) { TxtBAUp2StarProb.Visibility = Visibility.Visible; SyncUp2StarProbEnabled(); }
            }
            else
            {
                if (LblBAUp3Star != null) LblBAUp3Star.Visibility = Visibility.Visible;
                if (ComboBAUp3Star != null) ComboBAUp3Star.Visibility = Visibility.Collapsed;
                if (BtnBACelebrationUp3 != null) BtnBACelebrationUp3.Visibility = Visibility.Visible;
                if (LblBAUp3Prob != null) { LblBAUp3Prob.Visibility = Visibility.Visible; LblBAUp3Prob.Text = LocalizationService.Get("Advanced.Label.BAMainUp3Prob"); }
                if (TxtBAUp3StarProb != null) TxtBAUp3StarProb.Visibility = Visibility.Visible;
                if (LblBASubUp3Prob != null) LblBASubUp3Prob.Visibility = Visibility.Visible;
                if (TxtBASubUp3StarProb != null) TxtBASubUp3StarProb.Visibility = Visibility.Visible;
                if (LblBAUp2Star != null) LblBAUp2Star.Visibility = Visibility.Collapsed;
                if (ComboBAUp2Star != null) ComboBAUp2Star.Visibility = Visibility.Collapsed;
                if (LblBAUp2Prob != null) LblBAUp2Prob.Visibility = Visibility.Collapsed;
                if (TxtBAUp2StarProb != null) TxtBAUp2StarProb.Visibility = Visibility.Collapsed;
            }
        }

        /// <summary>
        /// 3.76：「蔚蓝档案（新）」与「蔚蓝档案（旧）」共用一套面板，
        /// 新版额外显示「小保底 / 大保底抽数」，卡池类型下拉里也没有「常驻招募」。
        /// </summary>
        private void ApplyBAVersionUI(bool isNew)
        {
            _isBANew = isNew;

            if (ComboBAPoolType != null)
            {
                string current = GetSelectedBAPoolType();
                bool oldLoading = _isLoading;
                _isLoading = true;
                try
                {
                    ComboBAPoolType.Items.Clear();
                    if (isNew)
                    {
                        // ★ 新预设没有常驻招募：直接不放进列表
                        ComboBAPoolType.Items.Add(new ComboBoxItem { Content = LocalizationService.Get("Advanced.PoolType.Limited"), Tag = "限时招募" });
                        ComboBAPoolType.Items.Add(new ComboBoxItem { Content = LocalizationService.Get("Advanced.PoolType.Celebration"), Tag = "庆典招募" });
                    }
                    else
                    {
                        ComboBAPoolType.Items.Add(new ComboBoxItem { Content = LocalizationService.Get("Advanced.PoolType.Resident"), Tag = "常驻招募" });
                        ComboBAPoolType.Items.Add(new ComboBoxItem { Content = LocalizationService.Get("Advanced.PoolType.Limited"), Tag = "限时招募" });
                        ComboBAPoolType.Items.Add(new ComboBoxItem { Content = LocalizationService.Get("Advanced.PoolType.Celebration"), Tag = "庆典招募" });
                    }

                    if (!SelectBAPoolType(current))
                        SelectBAPoolType(isNew ? "限时招募" : "常驻招募");
                }
                finally { _isLoading = oldLoading; }
            }

            if (BAPityPanel != null)
                BAPityPanel.Visibility = isNew ? Visibility.Visible : Visibility.Collapsed;

            UpdateBAPityHintText();
        }

        private string GetSelectedBAPoolType()
        {
            return (ComboBAPoolType?.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "常驻招募";
        }

        /// <summary>按内容选中卡池类型；找不到时返回 false（不动当前选择）。</summary>
        private bool SelectBAPoolType(string type)
        {
            if (ComboBAPoolType == null || string.IsNullOrEmpty(type)) return false;

            foreach (ComboBoxItem item in ComboBAPoolType.Items)
            {
                if (string.Equals(item.Tag?.ToString(), type, StringComparison.Ordinal))
                {
                    ComboBAPoolType.SelectedItem = item;
                    return true;
                }
            }
            return false;
        }

        /// <summary>提示文字里的两个数字跟着输入框走，改多少就显示多少。</summary>
        private void UpdateBAPityHintText()
        {
            if (RunBASmallPity != null)
                RunBASmallPity.Text = int.TryParse((TxtBASmallPity?.Text ?? "").Trim(), out int s) && s > 0
                    ? s.ToString() : "?";
            if (RunBABigPity != null)
                RunBABigPity.Text = int.TryParse((TxtBABigPity?.Text ?? "").Trim(), out int b) && b > 0
                    ? b.ToString() : "?";
        }

        private void TxtBAPity_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_isLoading) return;
            UpdateBAPityHintText();
        }

        private void ChkEnable_Click(object sender, RoutedEventArgs e) { if (_isLoading) return; UpdateUIState(); }
        private void ComboPreset_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (_isLoading) return; UpdateUIState(); }

        private void ComboWarpType_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoading) return;

            string newType = CurrentWarpType(ComboWarpType, HSR_WARP_DEFAULT);

            // ★ 切换跃迁类型后不保留、也不自动填任何数值：
            //   面板清空，用户需要点「填入默认值」或自己填写（类型之间互不影响）。
            if (!string.Equals(newType, _currentWarpType, StringComparison.Ordinal))
                _currentWarpType = newType;

            UpdateUIState();
            ClearHSRValues();
        }

        private void ComboBAPoolType_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (_isLoading) return; ApplyBAPoolTypeUI(); }

        private void ComboBAThreeStar_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoading) return;
            if (ComboBAUp3Star == null) return;
            string selected = ComboBAThreeStar.SelectedItem as string;
            string oldUp = ComboBAUp3Star.SelectedItem as string;
            ComboBAUp3Star.ItemsSource = null;
            if (string.IsNullOrEmpty(selected) || _categoryMap == null || !_categoryMap.ContainsKey(selected)) return;
            ComboBAUp3Star.ItemsSource = _categoryMap[selected];
            if (!string.IsNullOrEmpty(oldUp) && ComboBAUp3Star.Items.Contains(oldUp))
                ComboBAUp3Star.SelectedItem = oldUp;
            else
                ComboBAUp3Star.SelectedIndex = -1;
        }

        private void ComboBATwoStar_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoading) return;
            if (ComboBAUp2Star == null) return;
            string selected = ComboBATwoStar.SelectedItem as string;
            if (string.IsNullOrEmpty(selected) || _categoryMap == null || !_categoryMap.ContainsKey(selected))
            { ComboBAUp2Star.Items.Clear(); return; }
            RebuildUp2StarComboBox(selected, null);
        }

        private void ComboFiveStarUp_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (_isLoading) return;

            string category = ComboFiveStar?.SelectedItem as string;
            var items = GetItemsForCategories(category);
            if (string.IsNullOrEmpty(category) || items.Count == 0)
            {
                CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Get("Advanced.Pick.FiveStarHint"), LocalizationService.Get("Advanced.Validate.HintTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            bool lightCone = CurrentWarpType(ComboWarpType, HSR_WARP_DEFAULT) == HSR_WARP_LIGHTCONE;
            string title = lightCone ? LocalizationService.Get("Advanced.Pick.FiveStarTitle.LightCone") : LocalizationService.Get("Advanced.Pick.FiveStarTitle.Character");
            string hint = lightCone ? LocalizationService.Get("Advanced.Pick.FiveStarHint.LightCone") : LocalizationService.Get("Advanced.Pick.FiveStarHint.Character");

            var dlg = new ItemSelectDialog(title, items,
                ComboFiveStarUp?.SelectedItem as string, false,
                hint) { Owner = Window.GetWindow(this) };

            if (dlg.ShowDialog() == true && !string.IsNullOrEmpty(dlg.SelectedItem))
                ComboFiveStarUp.SelectedItem = dlg.SelectedItem;
        }

        private void ComboBAUp3Star_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (_isLoading) return;

            string category = ComboBAThreeStar?.SelectedItem as string;
            if (string.IsNullOrEmpty(category) || _categoryMap == null || !_categoryMap.ContainsKey(category))
            {
                CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Get("Advanced.Pick.ThreeStarHint"), LocalizationService.Get("Advanced.Validate.HintTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var items = _categoryMap[category];
            if (items == null || items.Count == 0) return;

            var dlg = new ItemSelectDialog(LocalizationService.Get("Advanced.Pick.ThreeStarTitle"), items,
                ComboBAUp3Star?.SelectedItem as string, false,
                LocalizationService.Get("Advanced.Pick.ThreeStarHint2")) { Owner = Window.GetWindow(this) };

            if (dlg.ShowDialog() == true && !string.IsNullOrEmpty(dlg.SelectedItem))
                ComboBAUp3Star.SelectedItem = dlg.SelectedItem;
        }

        private void ComboBAUp2Star_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (_isLoading) return;

            string category = ComboBATwoStar?.SelectedItem as string;
            if (string.IsNullOrEmpty(category) || _categoryMap == null || !_categoryMap.ContainsKey(category))
            {
                CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Get("Advanced.Pick.TwoStarHint"), LocalizationService.Get("Advanced.Validate.HintTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var items = _categoryMap[category];
            if (items == null || items.Count == 0) return;

            var dlg = new ItemSelectDialog(LocalizationService.Get("Advanced.Pick.TwoStarTitle"), items,
                GetSelectedUp2Star(), true,
                LocalizationService.Get("Advanced.Pick.TwoStarHint2")) { Owner = Window.GetWindow(this) };

            if (dlg.ShowDialog() != true) return;

            if (dlg.ClearRequested)
            {
                ComboBAUp2Star.SelectedIndex = -1;
                return;
            }

            foreach (ComboBoxItem item in ComboBAUp2Star.Items)
            {
                if (string.Equals(item.Tag as string, dlg.SelectedItem, StringComparison.Ordinal))
                {
                    ComboBAUp2Star.SelectedItem = item;
                    break;
                }
            }
        }

        private void ComboBAUp2Star_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            string selected = GetSelectedUp2Star();
            bool hasUp2 = !string.IsNullOrEmpty(selected);
            if (TxtBAUp2StarProb != null) TxtBAUp2StarProb.IsEnabled = hasUp2;
            if (_isLoading) return;
            bool oldLoading = _isLoading;
            _isLoading = true;
            try
            {
                if (TxtBAUp2StarProb != null)
                {
                    if (!hasUp2) TxtBAUp2StarProb.Text = "";
                    else if (string.IsNullOrWhiteSpace(TxtBAUp2StarProb.Text)) TxtBAUp2StarProb.Text = "0.03";
                }
            }
            finally { _isLoading = oldLoading; }
        }

        private void TxtBAProb_TextChanged(object sender, TextChangedEventArgs e) { if (_isLoading) return; UpdateBAOneStarProb(); }
        private void TxtBA2StarPity_TextChanged(object sender, TextChangedEventArgs e) { if (_isLoading) return; UpdatePityNText(); }
        private void TxtHSRProb_TextChanged(object sender, TextChangedEventArgs e) { if (_isLoading) return; UpdateHSRThreeStarProb(); }
        private void ChkHighlightColors_Changed(object sender, RoutedEventArgs e) { }

        private void BtnBACelebrationUp3_Click(object sender, RoutedEventArgs e)
        {
            string category = ComboBAThreeStar?.SelectedItem as string;
            if (string.IsNullOrEmpty(category) || _categoryMap == null || !_categoryMap.ContainsKey(category))
            {
                CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Get("Advanced.Pick.ThreeStarHint"), LocalizationService.Get("Advanced.Validate.HintTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            var allItems = _categoryMap[category];
            if (allItems == null || allItems.Count < 2)
            {
                CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Format("Advanced.Up.NeedTwoFormat", category), LocalizationService.Get("Advanced.Validate.HintTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            _baMainUp3Stars = _baMainUp3Stars.Where(x => allItems.Contains(x)).Take(1).ToList();
            _baSubUp3Stars = _baSubUp3Stars.Where(x => allItems.Contains(x)).ToList();
            if (_baMainUp3Stars.Count > 0) _baSubUp3Stars = _baSubUp3Stars.Where(x => x != _baMainUp3Stars[0]).ToList();

            string currentMain = _baMainUp3Stars.FirstOrDefault();
            PrepareNavigateToSubPage();

            // 弹窗选择（重做版：不再复用旧页面）
            var dlg = new CelebrationUpDialog(allItems, currentMain, _baSubUp3Stars)
            {
                Owner = Window.GetWindow(this)
            };
            dlg.ShowDialog();
        }

        private void ComboFiveStar_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoading) return;
            if (ComboFiveStarUp == null) return;
            string selected = ComboFiveStar.SelectedItem as string;
            var fiveItems = GetItemsForCategories(selected);
            if (string.IsNullOrEmpty(selected) || fiveItems.Count == 0)
            { ComboFiveStarUp.IsEnabled = false; ComboFiveStarUp.ItemsSource = null; return; }
            string oldUp = ComboFiveStarUp.SelectedItem as string;
            ComboFiveStarUp.IsEnabled = true;
            ComboFiveStarUp.ItemsSource = fiveItems;
            if (!string.IsNullOrEmpty(oldUp) && ComboFiveStarUp.Items.Contains(oldUp))
                ComboFiveStarUp.SelectedItem = oldUp;
            else
                ComboFiveStarUp.SelectedIndex = -1;
        }

        private void ComboFourStar_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoading) return;
            string selected = ComboFourStar.SelectedItem as string;
            if (string.IsNullOrEmpty(selected) || GetItemsForCategories(selected).Count == 0)
            { _fourStarUpObjects.Clear(); UpdateFourStarUpDisplay(); return; }
            _fourStarUpObjects.Clear();
            UpdateFourStarUpDisplay();
        }

        private void BtnFourStarUp_Click(object sender, RoutedEventArgs e)
        {
            string category = ComboFourStar?.SelectedItem as string;
            var items = GetItemsForCategories(category);
            if (string.IsNullOrEmpty(category) || items.Count == 0)
            {
                CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Get("Advanced.Pick.FourStarHint"), LocalizationService.Get("Advanced.Validate.HintTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            bool lightCone = CurrentWarpType(ComboWarpType, HSR_WARP_DEFAULT) == HSR_WARP_LIGHTCONE;
            string title = lightCone ? LocalizationService.Get("Advanced.Pick.FourStarTitle.LightCone") : LocalizationService.Get("Advanced.Pick.FourStarTitle.Character");
            int maxSel = Math.Max(1, items.Count - 1);
            PrepareNavigateToSubPage();

            // 弹窗选择（重做版：不再复用旧页面）
            var dlg = new MultiSelectDialog(items, _fourStarUpObjects, title, maxSel)
            {
                Owner = Window.GetWindow(this)
            };
            dlg.ShowDialog();
        }

        /// <summary>清空 HSR 面板上的数值与选择（切换跃迁类型时调用，避免继承上一个类型的数据）。</summary>
        private void ClearHSRValues()
        {
            bool oldLoading = _isLoading;
            _isLoading = true;
            try
            {
                if (TxtFiveStarNonUpProb != null) TxtFiveStarNonUpProb.Text = "";
                if (TxtFiveStarUpProb != null) TxtFiveStarUpProb.Text = "";
                if (TxtFourStarUpProb != null) TxtFourStarUpProb.Text = "";
                if (TxtFourStarNonUpProb != null) TxtFourStarNonUpProb.Text = "";
                if (TxtSoftPityStart != null) TxtSoftPityStart.Text = "";
                if (TxtSoftPityIncrease != null) TxtSoftPityIncrease.Text = "";
                if (TxtFourStarPity != null) TxtFourStarPity.Text = "";
                if (TxtFiveStarPity != null) TxtFiveStarPity.Text = "";

                if (ComboFiveStar != null) ComboFiveStar.SelectedIndex = -1;
                if (ComboFourStar != null) ComboFourStar.SelectedIndex = -1;
                if (ComboFiveStarUp != null)
                {
                    ComboFiveStarUp.ItemsSource = null;
                    ComboFiveStarUp.SelectedIndex = -1;
                }

                _fourStarUpObjects.Clear();
                UpdateFourStarUpDisplay();
            }
            finally { _isLoading = oldLoading; }

            UpdateHSRThreeStarProb();
        }
        /// <summary>按跃迁类型填入官方默认概率（数值来自 Readme\pool.md）。</summary>
        private void ApplyHSRDefaults(string warpType)
        {
            bool oldLoading = _isLoading;
            _isLoading = true;
            try
            {
                if (warpType == HSR_WARP_LIGHTCONE)
                {
                    TxtFiveStarNonUpProb.Text = "0.200"; TxtFiveStarUpProb.Text = "0.600";
                    TxtFourStarUpProb.Text = "4.950"; TxtFourStarNonUpProb.Text = "1.650";
                    TxtSoftPityStart.Text = "65"; TxtSoftPityIncrease.Text = "0.07";
                    TxtFourStarPity.Text = "10"; TxtFiveStarPity.Text = "80";
                }
                else if (warpType == HSR_WARP_STANDARD)
                {
                    TxtFiveStarNonUpProb.Text = "0.600"; TxtFiveStarUpProb.Text = "0";
                    TxtFourStarNonUpProb.Text = "5.100"; TxtFourStarUpProb.Text = "0";
                    TxtSoftPityStart.Text = "74"; TxtSoftPityIncrease.Text = "0.06";
                    TxtFourStarPity.Text = "10"; TxtFiveStarPity.Text = "90";
                }
                else
                {
                    TxtFiveStarNonUpProb.Text = "0.300"; TxtFiveStarUpProb.Text = "0.300";
                    TxtFourStarUpProb.Text = "2.550"; TxtFourStarNonUpProb.Text = "2.550";
                    TxtSoftPityStart.Text = "74"; TxtSoftPityIncrease.Text = "0.06";
                    TxtFourStarPity.Text = "10"; TxtFiveStarPity.Text = "90";
                }
            }
            finally { _isLoading = oldLoading; }

            // 分类在 _isLoading 之外选，才能触发「刷新 UP 候选」的逻辑
            if (warpType == HSR_WARP_LIGHTCONE)
            {
                SelectCategoryPreferred(ComboFiveStar, "5星", "光锥");
                SelectCategoryPreferred(ComboFourStar, "4星", null);
            }
            else if (warpType == HSR_WARP_STANDARD)
            {
                SelectCategoryPreferred(ComboFiveStar, "5星", null, preferCombined: true);
                SelectCategoryPreferred(ComboFourStar, "4星", null, preferCombined: true);
            }

            // 3 星概率随时跟着刷新（群星跃迁只看两项，角色/光锥看四项）
            UpdateHSRThreeStarProb();
        }
        private void BtnDefault_Click(object sender, RoutedEventArgs e)
        {
            string preset = (ComboPreset.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? SUPPORTED_PRESET;
            if (preset == BA_PRESET || preset == BA_PRESET_NEW)
            {
                string poolType = GetSelectedBAPoolType();
                bool oldLoading = _isLoading; _isLoading = true;
                try
                {
                    // ★ 3.76：招募积分的小 / 大保底默认 100 / 200，跟着「填入默认值」一起恢复
                    if (_isBANew)
                    {
                        TxtBASmallPity.Text = "100";
                        TxtBABigPity.Text = "200";
                    }
                    if (poolType == "庆典招募")
                    {
                        TxtBAThreeStarProb.Text = "0.06"; TxtBATwoStarProb.Text = "0.185";
                        TxtBAUp3StarProb.Text = "0.007";
                        TxtBASubUp3StarProb.Text = (_baSubUp3Stars != null && _baSubUp3Stars.Count > 0) ? "0.003" : "";
                        TxtBAUp2StarProb.Text = ""; TxtBA2StarPity.Text = "10";
                    }
                    else if (poolType == "限时招募")
                    {
                        TxtBAThreeStarProb.Text = "0.03"; TxtBATwoStarProb.Text = "0.185";
                        TxtBAUp3StarProb.Text = "0.007"; TxtBASubUp3StarProb.Text = "";
                        string up2Selected = GetSelectedUp2Star();
                        if (!string.IsNullOrEmpty(up2Selected)) { TxtBAUp2StarProb.Text = "0.03"; TxtBAUp2StarProb.IsEnabled = true; }
                        else { TxtBAUp2StarProb.Text = ""; TxtBAUp2StarProb.IsEnabled = false; }
                        TxtBA2StarPity.Text = "10";
                    }
                    else
                    {
                        TxtBAThreeStarProb.Text = "0.03"; TxtBATwoStarProb.Text = "0.185";
                        TxtBAUp3StarProb.Text = ""; TxtBASubUp3StarProb.Text = "";
                        TxtBAUp2StarProb.Text = ""; TxtBA2StarPity.Text = "10";
                    }
                }
                finally { _isLoading = oldLoading; }
                UpdateBAOneStarProb(); UpdatePityNText(); UpdateBAPityHintText(); return;
            }
            string warpType = CurrentWarpType(ComboWarpType, HSR_WARP_DEFAULT);
            ApplyHSRDefaults(warpType);
            UpdateHSRThreeStarProb();
        }

        /// <summary>数值框只允许输入数字与小数点，避免「abc」「1,5」这类非法输入。</summary>
        private void NumberBox_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            foreach (char c in e.Text ?? "")
            {
                if (!char.IsDigit(c) && c != '.') { e.Handled = true; return; }
            }
        }

        /// <summary>粘贴也走同样的规则：含非法字符就整段拒绝。</summary>
        private void NumberBox_Pasting(object sender, DataObjectPastingEventArgs e)
        {
            if (!e.SourceDataObject.GetDataPresent(DataFormats.UnicodeText)) { e.CancelCommand(); return; }

            string text = e.SourceDataObject.GetData(DataFormats.UnicodeText) as string ?? "";
            foreach (char c in text)
            {
                if (!char.IsDigit(c) && c != '.') { e.CancelCommand(); return; }
            }
        }
        private bool TryParsePercent(string text, string fieldName, out double result)
        {
            result = 0;
            if (string.IsNullOrWhiteSpace(text)) { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Format("Advanced.Validate.RequiredFormat", fieldName), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
            text = text.Trim(); bool hasPercent = text.EndsWith("%"); if (hasPercent) text = text.TrimEnd('%').Trim();
            if (!double.TryParse(text, out double val)) { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Format("Advanced.Validate.NumberFormat", fieldName), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
            result = val;
            if (result < 0 || result > 100) { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Format("Advanced.Validate.Range0To100Format", fieldName), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
            return true;
        }

        private bool TryParseDecimalPercent(string text, string fieldName, out double result)
        {
            result = 0;
            if (string.IsNullOrWhiteSpace(text)) { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Format("Advanced.Validate.RequiredFormat", fieldName), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
            text = text.Trim(); bool hasPercent = text.EndsWith("%"); if (hasPercent) text = text.TrimEnd('%').Trim();
            if (!double.TryParse(text, out double val)) { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Format("Advanced.Validate.NumberFormat", fieldName), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
            result = hasPercent ? val / 100.0 : val;
            if (result < 0 || result > 1.0) { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Format("Advanced.Validate.Range0To100PercentFormat", fieldName), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
            return true;
        }

        private bool TryParseBAProb(string text, string fieldName, out double result)
        {
            result = 0;
            if (string.IsNullOrWhiteSpace(text)) { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Format("Advanced.Validate.RequiredFormat", fieldName), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
            text = text.Trim(); bool hasPercent = text.EndsWith("%"); if (hasPercent) text = text.TrimEnd('%').Trim();
            if (!double.TryParse(text, out double val)) { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Format("Advanced.Validate.NumberFormat", fieldName), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
            result = hasPercent ? val / 100.0 : val;
            if (result < 0 || result > 1.0) { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Format("Advanced.Validate.Range0To1Format", fieldName), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
            return true;
        }

        private bool TryParseBAProbAllowEmpty(string text, string fieldName, out double result)
        {
            result = 0;
            if (string.IsNullOrWhiteSpace(text)) { result = 0; return true; }
            text = text.Trim(); bool hasPercent = text.EndsWith("%"); if (hasPercent) text = text.TrimEnd('%').Trim();
            if (!double.TryParse(text, out double val)) { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Format("Advanced.Validate.NumberFormat", fieldName), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
            result = hasPercent ? val / 100.0 : val;
            if (result < 0 || result > 1.0) { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Format("Advanced.Validate.Range0To1Format", fieldName), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
            return true;
        }

        private bool TryParsePositiveInt(string text, string fieldName, out int result)
        {
            result = 0;
            if (string.IsNullOrWhiteSpace(text)) { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Format("Advanced.Validate.RequiredFormat", fieldName), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
            if (!int.TryParse(text.Trim(), out int val)) { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Format("Advanced.Validate.IntFormat", fieldName), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
            if (val <= 0 || val > 9999) { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Format("Advanced.Validate.Range1To9999Format", fieldName), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
            result = val; return true;
        }

        private void CloseWithResult(bool saved)
        {
            if (saved) MarkSaved();
            MessageBus.Publish(new AppMessages.AdvancedGachaFinished(_poolDir, saved, Settings));
            MessageBus.Publish(new AppMessages.NavigateTo("Pool"));
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e) => CloseWithResult(false);

        private bool TrySaveAndValidate()
        {
            string preset = (ComboPreset.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? SUPPORTED_PRESET;
            if (preset == BA_PRESET || preset == BA_PRESET_NEW) return HandleBAOk(preset);
            if (preset != SUPPORTED_PRESET)
            {
                CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Get("Advanced.Validate.PresetNotOpen"), LocalizationService.Get("Advanced.Validate.HintTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            return HandleHSROk(preset);
        }

        private void BtnOk_Click(object sender, RoutedEventArgs e)
        {
            bool saved = TrySaveAndValidate();
            if (!saved) return;
            CloseWithResult(true);
        }

        private bool HandleHSROk(string preset)
        {
            bool enabled = ChkEnable.IsChecked == true;
            string warpType = CurrentWarpType(ComboWarpType, HSR_WARP_DEFAULT);

            if (!enabled)
            {
                Settings.Enabled = false;
                Settings.PresetName = preset;
                Settings.WarpType = warpType;
                Settings.EnableHighlightColors = ChkHighlightColors?.IsChecked == true;
                TrySaveGachaSettings();
                return true;
            }

            bool isStandard = warpType == HSR_WARP_STANDARD;
            bool isLightCone = warpType == HSR_WARP_LIGHTCONE;

            string fiveLabel = isStandard ? LocalizationService.Get("Advanced.Category.FiveStarItem") : isLightCone ? LocalizationService.Get("Advanced.Category.FiveStarLightCone") : LocalizationService.Get("Advanced.Category.FiveStarCharacter");
            string fourLabel = isStandard ? LocalizationService.Get("Advanced.Category.FourStarItem") : isLightCone ? LocalizationService.Get("Advanced.Category.FourStarItem") : LocalizationService.Get("Advanced.Category.FourStarCharacter");

            string fiveStarCategory = ComboFiveStar?.SelectedItem?.ToString() ?? "";
            if (string.IsNullOrEmpty(fiveStarCategory)) { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Format("Advanced.Validate.CategoryRequiredFormat", fiveLabel), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
            string fourStarCategory = ComboFourStar?.SelectedItem?.ToString() ?? "";
            if (string.IsNullOrEmpty(fourStarCategory)) { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Format("Advanced.Validate.CategoryRequiredFormat", fourLabel), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
            if (SameCategorySet(fiveStarCategory, fourStarCategory)) { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Format("Advanced.Validate.CategorySameFormat", fiveLabel, fourLabel), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }

            var fiveItems = GetItemsForCategories(fiveStarCategory);
            int fiveStarCount = fiveItems.Count;
            if (fiveStarCount < 2) { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Format("Advanced.Validate.CategoryCountFormat", fiveLabel, fiveStarCount), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }

            var fourItems = GetItemsForCategories(fourStarCategory);
            int fourStarCount = fourItems.Count;
            if (fourStarCount < 2) { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Format("Advanced.Validate.CategoryCountFormat", fourLabel, fourStarCount), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }

            var fiveParts = SplitCategoryNames(fiveStarCategory);
            var fourParts = SplitCategoryNames(fourStarCategory);
            bool has3StarCategory = _categoryMap.Any(kvp =>
                kvp.Value != null && kvp.Value.Count > 0 &&
                !fiveParts.Contains(kvp.Key) && !fourParts.Contains(kvp.Key));
            if (!has3StarCategory) { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Get("Advanced.Validate.No3StarCategory"), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }

            string fiveStarUpObject = ComboFiveStarUp?.SelectedItem?.ToString() ?? "";
            double p5u = 0, p4u = 0;

            if (!isStandard)
            {
                string upWord = isLightCone ? LocalizationService.Get("Advanced.Category.WordLightCone") : LocalizationService.Get("Advanced.Category.WordCharacter");
                if (_fourStarUpObjects.Count < 1) { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Format("Advanced.Validate.Up4MinFormat", upWord), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
                if (_fourStarUpObjects.Count > fourStarCount - 1) { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Format("Advanced.Validate.Up4MaxFormat", upWord, fourStarCount - 1), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
                if (!string.IsNullOrEmpty(fiveStarUpObject) && _fourStarUpObjects.Contains(fiveStarUpObject))
                { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Format("Advanced.Validate.Up5Up4ConflictFormat", upWord), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
            }
            else
            {
                // 群星跃迁：没有 UP，全部按基础概率出
                fiveStarUpObject = "";
            }

            if (!TryParsePercent(TxtFiveStarNonUpProb.Text, isStandard ? LocalizationService.Get("Advanced.Field.FiveStarBase") : LocalizationService.Get("Advanced.Field.FiveStarNonUpBase"), out double p5n)) return false;
            if (!isStandard)
            {
                if (!TryParsePercent(TxtFiveStarUpProb.Text, LocalizationService.Get("Advanced.Field.FiveStarUpBase"), out p5u)) return false;
                if (!TryParsePercent(TxtFourStarUpProb.Text, LocalizationService.Get("Advanced.Field.FourStarUpBase"), out p4u)) return false;
            }
            if (!TryParsePercent(TxtFourStarNonUpProb.Text, isStandard ? LocalizationService.Get("Advanced.Field.FourStarBase") : LocalizationService.Get("Advanced.Field.FourStarNonUpBase"), out double p4n)) return false;

            // ★ 数值合法性：5 星 / 4 星总概率必须大于 0，提升值必须大于 0
            if (p5n + p5u <= 0)
            { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Get("Advanced.Validate.FiveStarTotalPositive"), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
            if (p4n + p4u <= 0)
            { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Get("Advanced.Validate.FourStarTotalPositive"), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }


            double p3 = 100.0 - p5n - p5u - p4u - p4n;
            if (p3 < -0.001) { CustomMessageBox.Show(Window.GetWindow(this), isStandard ? LocalizationService.Get("Advanced.Validate.SumOver100Standard") : LocalizationService.Get("Advanced.Validate.SumOver100Four"), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
            if (p3 < 0) p3 = 0;

            if (!TryParsePositiveInt(TxtSoftPityStart.Text, LocalizationService.Get("Advanced.Field.SoftPityStart"), out int softPityStart)) return false;
            if (!TryParseDecimalPercent(TxtSoftPityIncrease.Text, LocalizationService.Get("Advanced.Field.SoftPityIncrease"), out double softPityIncrease)) return false;
            if (!TryParsePositiveInt(TxtFourStarPity.Text, LocalizationService.Get("Advanced.Field.FourStarPity"), out int fourStarPity)) return false;
            if (!TryParsePositiveInt(TxtFiveStarPity.Text, LocalizationService.Get("Advanced.Field.FiveStarPity"), out int fiveStarPity)) return false;
            if (fiveStarPity <= softPityStart) { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Get("Advanced.Validate.PityOrder"), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
            if (softPityIncrease <= 0) { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Get("Advanced.Validate.SoftPityPositive"), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
            if (fourStarPity >= fiveStarPity) { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Get("Advanced.Validate.FourStarPityLess"), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }

            Settings.Enabled = true;
            Settings.PresetName = preset;
            Settings.WarpType = warpType;
            Settings.FiveStarCategory = fiveStarCategory;
            Settings.FiveStarUpObject = fiveStarUpObject;
            Settings.FourStarCategory = fourStarCategory;
            Settings.FourStarUpObjects = isStandard ? "" : string.Join(",", _fourStarUpObjects);
            Settings.FiveStarNonUpProb = p5n;
            Settings.FiveStarUpProb = p5u;
            Settings.FourStarUpProb = p4u;
            Settings.FourStarNonUpProb = p4n;
            Settings.ThreeStarProb = p3;
            Settings.SoftPityStart = softPityStart;
            Settings.SoftPityIncrease = softPityIncrease;
            Settings.FourStarPity = fourStarPity;
            Settings.FiveStarPity = fiveStarPity;
            Settings.EnableHighlightColors = ChkHighlightColors?.IsChecked == true;

            TrySaveGachaSettings();
            return true;
        }
        private bool HandleBAOk(string preset)
        {
            bool enabled = ChkEnable.IsChecked == true;

            if (!enabled)
            {
                Settings.Enabled = false;
                Settings.PresetName = preset;
                Settings.EnableHighlightColorsBA = ChkHighlightColorsBA?.IsChecked == true;
                TrySaveGachaSettings();
                return true;
            }

            string poolType = GetSelectedBAPoolType();
            // ★ 3.76：新预设没有常驻招募，万一配置来自旧版本，一律按限时招募处理
            if (_isBANew && poolType == "常驻招募") poolType = "限时招募";

            string threeStarCat = ComboBAThreeStar?.SelectedItem?.ToString() ?? "";
            if (string.IsNullOrEmpty(threeStarCat)) { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Get("Advanced.Validate.Select3StarCategory"), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
            string twoStarCat = ComboBATwoStar?.SelectedItem?.ToString() ?? "";
            if (string.IsNullOrEmpty(twoStarCat)) { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Get("Advanced.Validate.Select2StarCategory"), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
            if (threeStarCat == twoStarCat) { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Get("Advanced.Validate.CategorySameBA"), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }

            if (_categoryMap == null ||
                !_categoryMap.TryGetValue(threeStarCat, out var threeList) || threeList == null ||
                !_categoryMap.TryGetValue(twoStarCat, out var twoList) || twoList == null)
            { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Get("Advanced.Validate.CannotReadCategory"), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }

            int threeStarCount = threeList.Count;
            int twoStarCount = twoList.Count;

            if (threeStarCount < 2) { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Format("Advanced.Validate.CategoryCountMin2Format", threeStarCat), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
            if (twoStarCount < 2) { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Format("Advanced.Validate.CategoryCountMin2Format", twoStarCat), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }

            bool has1Star = _categoryMap.Any(kvp =>
                kvp.Key != threeStarCat && kvp.Key != twoStarCat && kvp.Value != null && kvp.Value.Count > 0);
            if (!has1Star) { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Get("Advanced.Validate.No1StarCategory"), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }

            if (!TryParseBAProb(TxtBAThreeStarProb.Text, LocalizationService.Get("Advanced.Field.ThreeStarTotal"), out double threeStarProb)) return false;
            if (!TryParseBAProb(TxtBATwoStarProb.Text, LocalizationService.Get("Advanced.Field.TwoStarTotal"), out double twoStarProb)) return false;
            if (threeStarProb + twoStarProb > 1.0 + 1e-9) { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Get("Advanced.Validate.SumOver100BA"), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
            if (!TryParsePositiveInt(TxtBA2StarPity.Text, LocalizationService.Get("Advanced.Field.TwoStarPity"), out int pity)) return false;

            // ★ 3.76：招募积分的小 / 大保底（仅「蔚蓝档案（新）」可调）
            int smallPity = Settings.BASmallPity > 0 ? Settings.BASmallPity : 100;
            int bigPity = Settings.BABigPity > 0 ? Settings.BABigPity : 200;
            if (_isBANew)
            {
                if (!TryParsePositiveInt(TxtBASmallPity.Text, LocalizationService.Get("Advanced.Field.SmallPity"), out smallPity)) return false;
                if (!TryParsePositiveInt(TxtBABigPity.Text, LocalizationService.Get("Advanced.Field.BigPity"), out bigPity)) return false;
                if (smallPity >= bigPity)
                {
                    CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Get("Advanced.Validate.SmallPityLessBig"), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    return false;
                }
            }

            string up3Star = "", up2Star = "", mainUp3 = "", subUp3 = "";
            double up3Prob = 0, subUp3Prob = 0, up2Prob = 0;

            if (poolType == "限时招募")
            {
                up3Star = ComboBAUp3Star?.SelectedItem?.ToString() ?? "";
                if (string.IsNullOrEmpty(up3Star)) { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Get("Advanced.Validate.SelectUp3Star"), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
                if (!threeList.Contains(up3Star)) { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Get("Advanced.Validate.Up3StarInCategory"), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
                if (!TryParseBAProb(TxtBAUp3StarProb.Text, LocalizationService.Get("Advanced.Field.Up3StarProb"), out up3Prob)) return false;
                if (up3Prob > threeStarProb + 1e-9) { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Get("Advanced.Validate.Up3StarProbOver"), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }

                up2Star = GetSelectedUp2Star() ?? "";
                if (!string.IsNullOrEmpty(up2Star))
                {
                    if (!twoList.Contains(up2Star)) { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Get("Advanced.Validate.Up2StarInCategory"), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
                    if (!TryParseBAProb(TxtBAUp2StarProb.Text, LocalizationService.Get("Advanced.Field.Up2StarProb"), out up2Prob)) return false;
                    if (up2Prob > twoStarProb + 1e-9) { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Get("Advanced.Validate.Up2StarProbOver"), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
                }
                else
                {
                    if (!string.IsNullOrWhiteSpace(TxtBAUp2StarProb.Text)) { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Get("Advanced.Validate.Up2StarProbEmpty"), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
                    up2Prob = 0;
                }
            }
            else if (poolType == "庆典招募")
            {
                if (_baMainUp3Stars.Count < 1) { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Get("Advanced.Validate.CelebrationMainUp"), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
                if (_baMainUp3Stars.Count > 1) { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Get("Advanced.Validate.MainUpOnlyOne"), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }

                foreach (var up in _baMainUp3Stars.Concat(_baSubUp3Stars))
                {
                    if (!threeList.Contains(up)) { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Format("Advanced.Validate.Up3StarNotInCategoryFormat", up), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
                }

                var overlap = _baMainUp3Stars.Intersect(_baSubUp3Stars).ToList();
                if (overlap.Count > 0) { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Format("Advanced.Validate.UpOverlap", string.Join(", ", overlap)), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }

                if (_baSubUp3Stars.Count > threeStarCount - 2) { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Format("Advanced.Validate.SubUpMaxFormat", threeStarCount - 2), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
                if (_baMainUp3Stars.Count + _baSubUp3Stars.Count > threeStarCount - 1) { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Get("Advanced.Validate.MainSubUpMax"), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }

                if (!TryParseBAProb(TxtBAUp3StarProb.Text, LocalizationService.Get("Advanced.Field.MainUp3StarProb"), out up3Prob)) return false;
                if (_baSubUp3Stars.Count > 0)
                {
                    if (!TryParseBAProbAllowEmpty(TxtBASubUp3StarProb.Text, LocalizationService.Get("Advanced.Field.SubUp3StarProb"), out subUp3Prob)) return false;
                }
                else
                {
                    if (!string.IsNullOrWhiteSpace(TxtBASubUp3StarProb.Text)) { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Get("Advanced.Validate.SubUpProbEmpty"), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
                    subUp3Prob = 0;
                }

                if (up3Prob + subUp3Prob > threeStarProb + 1e-9) { CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Get("Advanced.Validate.MainSubSumOver"), LocalizationService.Get("Advanced.Validate.Title"), MessageBoxButton.OK, MessageBoxImage.Warning); return false; }

                mainUp3 = string.Join(",", _baMainUp3Stars);
                subUp3 = string.Join(",", _baSubUp3Stars);
            }
            else { up3Prob = 0; subUp3Prob = 0; up2Prob = 0; }

            Settings.Enabled = true;
            Settings.PresetName = preset;
            Settings.BAPoolType = poolType;
            Settings.BA3StarCategory = threeStarCat;
            Settings.BA2StarCategory = twoStarCat;
            Settings.BA3StarProb = threeStarProb;
            Settings.BA2StarProb = twoStarProb;
            Settings.BAUp3Star = up3Star;
            Settings.BAUp2Star = up2Star;
            Settings.BAMainUp3Stars = mainUp3;
            Settings.BASubUp3Stars = subUp3;
            Settings.BA2StarPity = pity;
            Settings.BAUp3StarProb = up3Prob;
            Settings.BASubUp3StarProb = subUp3Prob;
            Settings.BAUp2StarProb = up2Prob;
            Settings.BASmallPity = smallPity;
            Settings.BABigPity = bigPity;
            Settings.EnableHighlightColorsBA = ChkHighlightColorsBA?.IsChecked == true;

            TrySaveGachaSettings();
            return true;
        }
    }
}