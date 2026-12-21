using System;
using System.Collections;
using System.Collections.Generic;
using System.Data;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Resources;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using RandomDrawer.Messaging;

namespace RandomDrawer;

public partial class OptionsPage_UC : UserControl, IPageAnimation, IComponentConnector, IStyleConnector
{
	private class PoolEntry
	{
		public string DisplayName { get; set; }

		public string Dir { get; set; }
	}

	private bool _isLoading = true;

	/// <summary>3.82.0-Snapshot-9：背景音乐改为播放列表 + 正在播放，选项页不再缓存扫描错误。</summary>
	private const string IconMute = "\ue74f";

	private const string IconVolumeLow = "\ue993";

	private const string IconVolumeMid = "\ue994";

	private const string IconVolumeHigh = "\ue995";

	private const string IconHistoryOn = "\ue72c";

	private const string IconHistoryOff = "\ue711";

	private const string IconAnimationOn = "\ue72c";

	private const string IconAnimationOff = "\ue711";

	private static readonly HashSet<string> VideoExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".mp4", ".avi", ".mkv", ".mov", ".wmv", ".m4v", ".webm", ".flv", ".mpg", ".mpeg" };

	private static readonly HashSet<string> ImageExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".tiff", ".tif", ".ico", ".jfif" };

	private List<PoolEntry> _allPoolEntries = new List<PoolEntry>();

	/// <summary>从「选项 → 卡池」的封面预览进入封面编辑页时，记住发起的卡池目录与写凭据。</summary>
	private string _coverEditorPoolDir = "";
	private PoolWriteAccess? _coverEditorAccess = null;
	private Action<AppMessages.CoverEditorFinished> _onCoverEditorFinished;

	/// <summary>冒烟测试可替换「窗口尺寸超出屏幕」确认框。</summary>
	internal static Func<Window, string, string, bool>? WindowSizeTooLargeConfirmOverride = null;
	/// <summary>冒烟测试可替换「是否保留窗口尺寸更改」确认框。</summary>
	internal static Func<Window, string, string, bool>? WindowSizeKeepConfirmOverride = null;
	/// <summary>应用窗口尺寸后的保留确认超时秒数（默认 10 秒；冒烟测试可缩短）。</summary>
	internal static int WindowSizeKeepTimeoutSeconds = 10;

	private List<Key> _cheatCode = new List<Key>
	{
		(Key)24,
		(Key)24,
		(Key)26,
		(Key)26,
		(Key)23,
		(Key)25,
		(Key)23,
		(Key)25
	};

	private int _cheatIndex = 0;

	private DispatcherTimer _gifTimer;

	private GifBitmapDecoder _gifDecoder;

	private int _gifFrameIndex;

	private string _currentGifPath = "";

	private bool _initialized = false;

	private int _currentNavIndex = 0;

	private Action<AppMessages.PageActivated> _onPageActivated;

	private Action<AppMessages.PoolListChanged> _onPoolListChanged;

	private Action<AppMessages.UiOptionsChanged> _onUiOptionsChanged;

	private Action<AppMessages.LolChanged> _onLolChanged;

	/// <summary>3.82.0-Snapshot-9：主窗口自动切歌 / 用户在播放列表里换曲后刷新「正在播放」。</summary>
	private Action<AppMessages.CurrentMusicChanged> _onCurrentMusicChanged;

	private Action<AppMessages.MusicSettingsChanged> _onMusicSettingsChanged;

	private DispatcherTimer _poolWatchTimer;

	private string _lastPoolSignature = "";

	private static readonly TimeSpan NavEnterDuration = TimeSpan.FromMilliseconds(280L);

	private static readonly TimeSpan NavExitDuration = TimeSpan.FromMilliseconds(150L);

	private const double NavPanelHiddenX = -150.0;

	private const double NavPanelReverseX = 150.0;

	private const double ContentPanelHiddenY = 60.0;

	private const double ContentPanelReverseY = -60.0;

	private ScrollViewer _edgeTarget;

	// 3.79.1-Snapshot-3：切换页签时边缘滚动条还可能停在旧页面位置，直接写 Value 会把新页面滚到中间。
	// 同步 Maximum/Value 期间置位，ValueChanged 里忽略，避免跨页滚动。
	private bool _syncingEdgeScrollBar;

	public bool IsAboutVisible => PanelAbout != null && PanelAbout.Visibility == Visibility.Visible;

	public OptionsPage_UC()
	{
		InitializeComponent();
		_onPageActivated = OnPageActivated;
		_onPoolListChanged = OnPoolListChanged;
		_onUiOptionsChanged = OnUiOptionsChanged;
		_onLolChanged = OnLolChanged;
		_onCurrentMusicChanged = OnCurrentMusicChanged;
		_onMusicSettingsChanged = OnMusicSettingsChanged;
		_onCoverEditorFinished = OnCoverEditorFinished;
		MessageBus.Subscribe(_onPageActivated);
		MessageBus.Subscribe(_onPoolListChanged);
		MessageBus.Subscribe(_onUiOptionsChanged);
		MessageBus.Subscribe(_onLolChanged);
		MessageBus.Subscribe(_onCurrentMusicChanged);
		MessageBus.Subscribe(_onMusicSettingsChanged);
		MessageBus.Subscribe(_onCoverEditorFinished);
		Loaded += OptionsPage_UC_Loaded;
		Unloaded += OptionsPage_UC_Unloaded;
		// 3.77.0-snapshot-21：主题切换后帮助正文要立刻换成新主题的字色
		ThemeManager.ThemeChanged += OnThemeChangedForHelp;
		InitWindowTitleUI();

		// 目录行限宽：窗口变宽时不再把输入框拉成一整行
		if (ContentPanel != null)
		{
			ContentPanel.SizeChanged += (s, e) => UpdateDirectoryRowWidths();
		}
	}

	/// <summary>
	/// 「卡池目录 / 资源目录 / 截图目录」三行的最大宽度：760，窗口更窄时按可用宽度收缩，
	/// 保证按钮不会被挤到屏幕边缘。
	/// </summary>
	private void UpdateDirectoryRowWidths()
	{
		try
		{
			if (ContentPanel == null) return;

			double available = ContentPanel.ActualWidth - 24;
			if (available <= 0) return;

			double width = Math.Max(360, Math.Min(760, available));

			if (ResourceDirRow != null) ResourceDirRow.Width = width;
			if (ScreenshotDirRow != null) ScreenshotDirRow.Width = width;
		}
		catch { }
	}

	/// <summary>
	/// 刷新「卡池目录 / 资源目录」两块的状态显示：
	/// 没创建时只显示「未创建或添加…」占位，不显示路径文本框、「打开文件夹」按钮，
	/// 也不再拿一个并不存在的默认目录冒充已配置目录。
	/// </summary>
	private void RefreshDirectoryUI()
	{
		try
		{
			// ① 卡池目录：只列真实存在的目录；一个都没有时显示占位
			var existingDirs = new List<string>();
			try
			{
				foreach (string dir in App.SearchDirectories ?? new List<string>())
				{
					if (string.IsNullOrWhiteSpace(dir)) continue;
					try { if (Directory.Exists(dir)) existingDirs.Add(dir); }
					catch { }
				}
			}
			catch { }

			if (ListDirs != null)
			{
				ListDirs.ItemsSource = null;
				ListDirs.ItemsSource = existingDirs;
				ListDirs.Visibility = existingDirs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
			}
			if (EmptyPoolDirsPanel != null)
				EmptyPoolDirsPanel.Visibility = existingDirs.Count > 0 ? Visibility.Collapsed : Visibility.Visible;

			// ② 资源目录
			bool resExists = ResourcesDirExists();
			if (TxtResDir != null) TxtResDir.Text = resExists ? (App.ResourcesDir ?? "") : "";
			if (ResDirLabel != null) ResDirLabel.Visibility = resExists ? Visibility.Visible : Visibility.Collapsed;
			if (ResDirBox != null) ResDirBox.Visibility = resExists ? Visibility.Visible : Visibility.Collapsed;
			if (ResDirEmptyPanel != null) ResDirEmptyPanel.Visibility = resExists ? Visibility.Collapsed : Visibility.Visible;
			if (BtnOpenResDir != null) BtnOpenResDir.Visibility = resExists ? Visibility.Visible : Visibility.Collapsed;
		}
		catch { }
	}


	private void OptionsPage_UC_Loaded(object sender, RoutedEventArgs e)
	{
		if (_initialized)
		{
			return;
		}
		_initialized = true;
		UpdateHelpAiNoticeVisibility();
		StartPoolWatcher();
		StartLanguageWatcher();
		UpdateDirectoryRowWidths();
		if (EdgeScrollBar != null)
		{
			EdgeScrollBar.ValueChanged += EdgeScrollBar_ValueChanged;
			BindEdgeScrollBarFor(_currentNavIndex);
		}
		LoadUIState();
		LoadWindowTitleUI();
		LoadMusicSettingsUI();
		LoadAppVersion();
		LoadRenderPreferenceUI();
		_isLoading = false;
		LocalizationService.LanguageChanged -= OnNavLanguageChanged;
		LocalizationService.LanguageChanged += OnNavLanguageChanged;
		((DispatcherObject)this).Dispatcher.BeginInvoke((Delegate)(Action)(() => AlignNavContents()), (DispatcherPriority)6, Array.Empty<object>());
		UpdateContextMenuStyleUI();
		((DispatcherObject)this).Dispatcher.BeginInvoke((Delegate)(Action)(() =>
		{
			try
			{
				double y = GetNavOffset(_currentNavIndex);
				UpdateNavHighlightHeight(_currentNavIndex);
				NavFillTransform.BeginAnimation(TranslateTransform.YProperty, null);
				NavIndicatorTransform.BeginAnimation(TranslateTransform.YProperty, null);
				NavFillTransform.Y = y;
				NavIndicatorTransform.Y = y;
				NavFillTransform.X = 0.0;
				NavFill.Opacity = 1.0;
			}
			catch
			{
			}
		}), (DispatcherPriority)6, Array.Empty<object>());
	}

		private void AlignNavContents()
		{
			try
			{
				StackPanel[] contents = new StackPanel[5]
				{
					NavContentNormal,
					NavContentPool,
					NavContentSystem,
					NavContentHelp,
					NavContentAbout
				};
				double available = NavPanel.ActualWidth;
				if (available <= 0.0)
				{
					available = 150.0;
				}
				double textAvailable = Math.Max(24.0, available - 50.0);
				double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
				double maxText = 0.0;
				foreach (StackPanel content in contents)
				{
					if (content == null || content.Children.Count < 2)
					{
						continue;
					}
					TextBlock label = content.Children[1] as TextBlock;
					if (label == null || string.IsNullOrEmpty(label.Text))
					{
						continue;
					}
					FormattedText formatted = new FormattedText(label.Text, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(label.FontFamily, label.FontStyle, label.FontWeight, label.FontStretch), 16.0, Brushes.Black, pixelsPerDip);
					double width = Math.Ceiling(formatted.WidthIncludingTrailingWhitespace) + 2.0;
					if (width > maxText)
					{
						maxText = width;
					}
				}
				maxText = Math.Min(Math.Max(maxText, 24.0), textAvailable);
				double contentWidth = 24.0 + 8.0 + maxText;
				foreach (StackPanel content2 in contents)
				{
					if (content2 == null || content2.Children.Count < 2)
					{
						continue;
					}
					TextBlock icon2 = content2.Children[0] as TextBlock;
					TextBlock label2 = content2.Children[1] as TextBlock;
					if (icon2 == null || label2 == null)
					{
						continue;
					}
					icon2.Width = 24.0;
					icon2.TextAlignment = TextAlignment.Center;
					icon2.VerticalAlignment = VerticalAlignment.Center;
					label2.FontSize = 16.0;
					label2.Width = maxText;
					label2.TextAlignment = TextAlignment.Left;
					label2.TextWrapping = TextWrapping.Wrap;
					content2.Width = contentWidth;
					content2.HorizontalAlignment = HorizontalAlignment.Center;
					content2.Margin = new Thickness(0.0);
					content2.MinHeight = 44.0;
					content2.VerticalAlignment = VerticalAlignment.Center;
				}
			}
			catch
			{
			}
		}

		private RadioButton? GetNavButton(int index)
		{
			if (NavStack == null || index < 0 || index >= NavStack.Children.Count)
			{
				return null;
			}
			return NavStack.Children[index] as RadioButton;
		}

		private double GetNavItemHeight(int index)
		{
			RadioButton? button = GetNavButton(index);
			double height = button != null ? button.ActualHeight : 0.0;
			if (double.IsNaN(height) || height <= 0.0)
			{
				height = button != null ? button.MinHeight : 0.0;
			}
			return Math.Max(50.0, height);
		}

		private double GetNavOffset(int index)
		{
			double y = 0.0;
			for (int i = 0; i < index; i++)
			{
				y += GetNavItemHeight(i);
			}
			return y;
		}

		private void UpdateNavHighlightHeight(int index)
		{
			double height = GetNavItemHeight(index);
			if (NavFill != null)
			{
				NavFill.Height = height;
			}
			if (NavIndicator != null)
			{
				NavIndicator.Height = height;
			}
		}

		private void OnNavLanguageChanged()
		{
			if (!IsLoaded)
			{
				return;
			}
			((DispatcherObject)this).Dispatcher.BeginInvoke((Delegate)(Action)(() => AlignNavContents()), (DispatcherPriority)6, Array.Empty<object>());
		}

	private void OptionsPage_UC_Unloaded(object sender, RoutedEventArgs e)
	{
		LocalizationService.LanguageChanged -= OnNavLanguageChanged;
		try
		{
			ThemeManager.ThemeChanged -= OnThemeChangedForHelp;
		}
		catch
		{
		}
		try
		{
			StopGifPlayback();
		}
		catch
		{
		}
		StopPoolWatcher();
		StopLanguageWatcher();
		try
		{
			VidCover.Stop();
			VidCover.Source = null;
		}
		catch
		{
		}
		try
		{
			SaveMusicSettings();
		}
		catch
		{
		}
		try
		{
			App.SaveSettings();
		}
		catch
		{
		}
	}

	private void OnPageActivated(AppMessages.PageActivated msg)
	{
		if (msg == null) return;
		// 离开封面编辑页（含未保存直接返回）后清除发起记录。
		if (msg.PageKey != "CoverEditor")
		{
			_coverEditorPoolDir = "";
			_coverEditorAccess = null;
		}
		if (msg.PageKey != "Options")
		{
			return;
		}
		((DispatcherObject)this).Dispatcher.Invoke((Action)(() =>
		{
			if (_initialized)
			{
				LoadUIState();
				bool isLoading = _isLoading;
				_isLoading = true;
				RefreshNowPlayingUI();
				_isLoading = isLoading;
				ComboPools_SelectionChanged(null, null);
				TryOpenSpecialChallengeCard();
			}
		}));
	}

	private void OnPoolListChanged(AppMessages.PoolListChanged msg)
	{
		((DispatcherObject)this).Dispatcher.Invoke((Action)(() =>
		{
			if (_initialized)
			{
				LoadPoolComboBox();
			}
		}));
	}

	private void OnUiOptionsChanged(AppMessages.UiOptionsChanged msg)
	{
		((DispatcherObject)this).Dispatcher.Invoke((Action)(() =>
		{
			if (_initialized)
			{
				RefreshHideOptionsUI();
			}
		}));
	}

	private void OnLolChanged(AppMessages.LolChanged msg)
	{
		Dispatcher.Invoke((Action)(() =>
		{
			if (_initialized) RefreshSpecialChallengeUI();
		}));
	}

	/// <summary>3.82.0-Snapshot-9：主窗口换曲后刷新「正在播放」。</summary>
	private void OnCurrentMusicChanged(AppMessages.CurrentMusicChanged msg)
	{
		Dispatcher.Invoke((Action)(() =>
		{
			if (_initialized) RefreshNowPlayingUI();
		}));
	}

	/// <summary>3.82.0-Snapshot-9：背景音乐开关 / 曲目在别处变化时同步选项页显示。</summary>
	private void OnMusicSettingsChanged(AppMessages.MusicSettingsChanged msg)
	{
		Dispatcher.Invoke((Action)(() =>
		{
			if (!_initialized) return;
			RefreshNowPlayingUI();
			UpdateMusicControlsEnabled();
		}));
	}

	/// <summary>「？？？」卡片只在 4 月 1 日启动时出现，开关跟着当前运行状态走。</summary>
	private void RefreshSpecialChallengeUI()
	{
		if (CardSpecialChallenge == null) return;
		CardSpecialChallenge.Visibility = LolChallenge.IsAvailable ? Visibility.Visible : Visibility.Collapsed;
		if (ChkSpecialChallenge == null) return;

		bool isLoading = _isLoading;
		_isLoading = true;
		try
		{
			ChkSpecialChallenge.IsChecked = LolChallenge.Enabled;
		}
		finally
		{
			_isLoading = isLoading;
		}
	}

	private void ChkSpecialChallenge_Click(object sender, RoutedEventArgs e)
	{
		if (_isLoading) return;

		bool enabled = ChkSpecialChallenge.IsChecked == true;
		App.SpecialChallenge = enabled;
		LolChallenge.SetEnabled(enabled);
		App.SaveSettings();
		MessageBus.Publish(new AppMessages.LolChanged());
	}

	/// <summary>顶部气泡点击后：切到系统页，把「？？？」卡片滚进视野并短暂闪一下。</summary>
	private void TryOpenSpecialChallengeCard()
	{
		if (!LolChallenge.ConsumeOpenOptionsCardRequest()) return;
		if (CardSpecialChallenge == null || CardSpecialChallenge.Visibility != Visibility.Visible) return;

		if (NavSystem != null && NavSystem.IsChecked != true) NavSystem.IsChecked = true;

		Dispatcher.BeginInvoke(new Action(() =>
		{
			try
			{
				CardSpecialChallenge.BringIntoView();
				var anim = new DoubleAnimationUsingKeyFrames();
				anim.KeyFrames.Add(new LinearDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
				anim.KeyFrames.Add(new LinearDoubleKeyFrame(0.55, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(180))));
				anim.KeyFrames.Add(new LinearDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(460))));
				CardSpecialChallenge.BeginAnimation(UIElement.OpacityProperty, anim);
			}
			catch { }
		}), DispatcherPriority.Loaded);
	}

	private void LoadAppVersion()
	{
		if (TxtVersion == null)
		{
			return;
		}
		try
		{
			Assembly executingAssembly = Assembly.GetExecutingAssembly();
			string text = executingAssembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
			if (!string.IsNullOrEmpty(text))
			{
				int num = text.IndexOf('+');
				if (num >= 0)
				{
					text = text.Substring(0, num);
				}
				TxtVersion.Text = text;
				return;
			}
			Version version = executingAssembly.GetName().Version;
			if (!(version != null))
			{
				return;
			}
			string text2 = version.ToString();
			if (text2.EndsWith(".0") && version.Build >= 0 && version.Revision == 0)
			{
				text2 = text2.TrimEnd('0').TrimEnd('.');
				if (text2.Split('.').Length < 3)
				{
					text2 = version.ToString(3);
				}
			}
			TxtVersion.Text = text2;
		}
		catch
		{
			TxtVersion.Text = "1.0.0";
		}
	}

	public void SelectNormalPage()
	{
		NavNormal.IsChecked = true;
	}

	private void UpdateThemeUI()
	{
		if (ComboTheme == null)
		{
			return;
		}
		bool isLoading = _isLoading;
		_isLoading = true;
		try
		{
			int selectedIndex = 0;
			if (ThemeManager.Mode == ThemeMode.Dark)
			{
				selectedIndex = 2;
			}
			else if (ThemeManager.Mode == ThemeMode.Light)
			{
				selectedIndex = 1;
			}
			ComboTheme.SelectedIndex = selectedIndex;
		}
		catch
		{
		}
		_isLoading = isLoading;
	}

	private void ComboTheme_SelectionChanged(object sender, SelectionChangedEventArgs e)
	{
		if (!_isLoading && ComboTheme != null)
		{
			string text = (ComboTheme.SelectedItem as ComboBoxItem)?.Tag as string;
			ThemeManager.SetMode(ThemeManager.ParseMode(text));
		}
	}

	// 3.64：主页布局（简洁 = 新方案 / 具体 = 旧方案）
	private void UpdateMainPageLayoutUI()
	{
		if (ComboMainPageLayout == null) return;
		bool isLoading = _isLoading;
		_isLoading = true;
		try
		{
			ComboMainPageLayout.SelectedIndex =
				App.MainPageLayout == App.MainPageLayoutKind.Detailed ? 1 : 0;
		}
		catch
		{
		}
		_isLoading = isLoading;
	}

	private void ComboMainPageLayout_SelectionChanged(object sender, SelectionChangedEventArgs e)
	{
		if (_isLoading || ComboMainPageLayout == null) return;
		try
		{
			App.MainPageLayout = ComboMainPageLayout.SelectedIndex == 1
				? App.MainPageLayoutKind.Detailed
				: App.MainPageLayoutKind.Compact;
			App.SaveSettings();
			MessageBus.Publish(new AppMessages.UiOptionsChanged());
		}
		catch
		{
		}
	}

	private void UpdateContextMenuStyleUI()
	{
		if (ComboContextMenuStyle != null)
		{
			bool isLoading = _isLoading;
			_isLoading = true;
			try
			{
				ComboContextMenuStyle.SelectedIndex = ((!App.UseModernContextMenu) ? 1 : 0);
			}
			catch
			{
			}
			_isLoading = isLoading;
		}
	}

	private void ComboContextMenuStyle_SelectionChanged(object sender, SelectionChangedEventArgs e)
	{
		if (_isLoading || ComboContextMenuStyle == null)
		{
			return;
		}
		string text = (ComboContextMenuStyle.SelectedItem as ComboBoxItem)?.Tag as string;
		App.UseModernContextMenu = text != "legacy";
		try
		{
			App.SaveSettings();
		}
		catch
		{
		}
		try
		{
			MessageBus.Publish(new AppMessages.UiOptionsChanged());
		}
		catch
		{
		}
	}

	// ================================================================
	// 窗口标题（选项 → 常规 → 外观）
	// 支持 {version} / {time} / {date} / {pool} / {page}，留空回默认标题。
	// ================================================================
	private bool _loadingWindowTitle;
	private DispatcherTimer _windowTitleSaveTimer;
	private HintBubble _windowTitleHint;

	// ================================================================
	// 主界面背景模糊（选项 → 常规 → 外观，全局效果）
	// ================================================================
	private bool _loadingMainBgBlur;
	private DispatcherTimer _mainBgBlurSaveTimer;

	// ================================================================
	// 3.82.2-Snapshot-7：记忆窗口大小 + 自定义窗口尺寸（选项 → 常规 → 外观）
	// ================================================================
	private bool _loadingWindowSize;

	private void LoadWindowSizeUI()
	{
		if (ChkWindowSizeMemory == null) return;

		_loadingWindowSize = true;
		try
		{
			ChkWindowSizeMemory.IsChecked = App.WindowSizeMemory;
			if (TxtWindowWidth != null)
				TxtWindowWidth.Text = ((int)Math.Round(Math.Max(300, App.WindowSizeCustomWidth))).ToString();
			if (TxtWindowHeight != null)
				TxtWindowHeight.Text = ((int)Math.Round(Math.Max(200, App.WindowSizeCustomHeight))).ToString();
			UpdateWindowSizeInputs();
		}
		catch { }
		finally { _loadingWindowSize = false; }
	}

	/// <summary>记忆开启时自定义尺寸不可编辑；关闭记忆后使用下方尺寸。</summary>
	private void UpdateWindowSizeInputs()
	{
		try
		{
			if (PanelWindowSizeInputs != null)
				PanelWindowSizeInputs.IsEnabled = ChkWindowSizeMemory != null && ChkWindowSizeMemory.IsChecked != true;
		}
		catch { }
	}

	private void ChkWindowSizeMemory_Click(object sender, RoutedEventArgs e)
	{
		if (_isLoading || _loadingWindowSize) return;

		App.WindowSizeMemory = ChkWindowSizeMemory != null && ChkWindowSizeMemory.IsChecked == true;
		UpdateWindowSizeInputs();
		App.SaveSettings();
	}

	private void BtnApplyWindowSize_Click(object sender, RoutedEventArgs e)
	{
		ApplyWindowSizeFromInputs();
	}

	/// <summary>3.82.2-Snapshot-10：在窗口尺寸输入框按 Enter 直接应用（与「应用」按钮一致）。</summary>
	private void TxtWindowSize_KeyDown(object sender, KeyEventArgs e)
	{
		if (e.Key != Key.Enter && e.Key != Key.Return) return;
		if (ChkWindowSizeMemory != null && ChkWindowSizeMemory.IsChecked == true) return;
		e.Handled = true;
		ApplyWindowSizeFromInputs();
	}

	private void ApplyWindowSizeFromInputs()
	{
		if (ChkWindowSizeMemory != null && ChkWindowSizeMemory.IsChecked == true) return;
		if (TxtWindowWidth == null || TxtWindowHeight == null) return;

		var owner = Window.GetWindow(this);
		try
		{
			var wa = SystemParameters.WorkArea;
			int minW = 900, minH = 620;

			if (!int.TryParse((TxtWindowWidth.Text ?? "").Trim(), out int width)
				|| !int.TryParse((TxtWindowHeight.Text ?? "").Trim(), out int height)
				|| width < minW || height < minH)
			{
				ToastNotification.ShowWarning(owner,
					LocalizationService.Format("Options.Appearance.WindowSizeInvalid", minW, minH));
				return;
			}

			// 3.82.2-Snapshot-10：不再限制窗口尺寸上限；大于屏幕可用区域时先警告。
			if (width > wa.Width || height > wa.Height)
			{
				string tooLargeTitle = LocalizationService.Get("Options.Appearance.WindowSizeTooLargeTitle");
				string tooLargeMessage = LocalizationService.Format("Options.Appearance.WindowSizeTooLargeMessage",
					(int)Math.Floor(wa.Width), (int)Math.Floor(wa.Height), width, height);
				bool proceed = WindowSizeTooLargeConfirmOverride != null
					? WindowSizeTooLargeConfirmOverride(owner, tooLargeMessage, tooLargeTitle)
					: CustomMessageBox.Show(owner, tooLargeMessage, tooLargeTitle,
						MessageBoxButton.YesNo, MessageBoxImage.Warning,
						yesText: LocalizationService.Get("Options.Common.Continue"),
						noText: LocalizationService.Get("Dialogs.Common.Cancel"),
						yesIcon: "\uE73E", noIcon: "\uE711") == MessageBoxResult.Yes;
				if (!proceed) return;
			}

			Window previousWindow = owner;
			WindowState previousState = previousWindow?.WindowState ?? WindowState.Normal;
			double previousWidth = previousWindow?.Width ?? 0;
			double previousHeight = previousWindow?.Height ?? 0;

			// 先应用，让用户在确认框打开时就能看到实际效果。
			if (owner is MainWindow main) main.ApplyWindowSize(width, height);

			int timeoutSeconds = Math.Max(1, WindowSizeKeepTimeoutSeconds);
			string keepTitle = LocalizationService.Get("Options.Appearance.WindowSizeKeepTitle");
			string keepMessage = LocalizationService.Format("Options.Appearance.WindowSizeKeepMessage", timeoutSeconds);
			bool keep;
			if (WindowSizeKeepConfirmOverride != null)
			{
				keep = WindowSizeKeepConfirmOverride(owner, keepMessage, keepTitle);
			}
			else
			{
				keep = CustomMessageBox.ShowTimedConfirm(owner, keepMessage, keepTitle,
					LocalizationService.Get("Options.Appearance.WindowSizeKeep"),
					LocalizationService.Get("Options.Appearance.WindowSizeRevert"),
					timeoutSeconds, out _);
			}

			if (!keep)
			{
				RestorePreviousWindowSize(previousWindow, previousState, previousWidth, previousHeight);

				// 本次未保留，输入框回到已保存的自定义尺寸。
				if (TxtWindowWidth != null)
					TxtWindowWidth.Text = ((int)Math.Round(Math.Max(300, App.WindowSizeCustomWidth))).ToString();
				if (TxtWindowHeight != null)
					TxtWindowHeight.Text = ((int)Math.Round(Math.Max(200, App.WindowSizeCustomHeight))).ToString();

				try { ToastNotification.ShowInfo(owner, LocalizationService.Get("Options.Appearance.WindowSizeReverted")); } catch { }
				return;
			}

			// 只有用户确认保留后才写入配置。
			App.WindowSizeCustomWidth = width;
			App.WindowSizeCustomHeight = height;
			App.SaveSettings();
			if (TxtWindowWidth != null) TxtWindowWidth.Text = width.ToString();
			if (TxtWindowHeight != null) TxtWindowHeight.Text = height.ToString();
		}
		catch (Exception ex)
		{
			RuntimeLog.Error(ex, "应用窗口尺寸失败");
		}
	}

	/// <summary>恢复应用前的窗口状态与尺寸（保留确认 10 秒超时或选择恢复时调用）。</summary>
	private static void RestorePreviousWindowSize(Window window, WindowState previousState,
		double previousWidth, double previousHeight)
	{
		try
		{
			if (window == null) return;

			if (previousState == WindowState.Maximized)
			{
				window.WindowState = WindowState.Normal;
				if (previousWidth > 0) window.Width = previousWidth;
				if (previousHeight > 0) window.Height = previousHeight;
				window.WindowState = WindowState.Maximized;
				return;
			}

			window.WindowState = WindowState.Normal;
			if (previousWidth > 0) window.Width = previousWidth;
			if (previousHeight > 0) window.Height = previousHeight;
		}
		catch { }
	}

	/// <summary>气泡提示的文字：和历史记录页搜索框用的是同一个气泡样式。</summary>
	private static string WindowTitleHintText => LocalizationService.Get("Options.WindowTitle.Help");

	private void InitWindowTitleUI()
	{
		try
		{
			_windowTitleHint = new HintBubble(this, WindowTitleHintText);
		}
		catch { }
	}

	private void LoadWindowTitleUI()
	{
		if (TxtWindowTitle == null) return;

		_loadingWindowTitle = true;
		try
		{
			TxtWindowTitle.Text = App.WindowTitleFormat ?? "";
			ApplyWindowTitleValidation(WindowTitleValidator.IsValid(App.WindowTitleFormat), App.WindowTitleFormat);
		}
		catch { }
		_loadingWindowTitle = false;
		UpdateWindowTitlePlaceholder();
	}

	/// <summary>输入合法：恢复默认边框、隐藏提示；不合法：红框 + 列出不可用符号。</summary>
	private void ApplyWindowTitleValidation(bool valid, string text)
	{
		try
		{
			if (TxtWindowTitle == null) return;

			if (valid)
			{
				TxtWindowTitle.ClearValue(Control.BorderBrushProperty);
				TxtWindowTitle.ClearValue(Control.BorderThicknessProperty);
				TxtWindowTitle.ToolTip = null;

				if (TxtWindowTitleInvalid != null)
				{
					TxtWindowTitleInvalid.Text = "";
					TxtWindowTitleInvalid.Visibility = Visibility.Collapsed;
				}
				return;
			}

			var red = new SolidColorBrush(Color.FromRgb(0xD3, 0x2F, 0x2F));
			red.Freeze();
			TxtWindowTitle.BorderBrush = red;
			TxtWindowTitle.BorderThickness = new Thickness(2);

			string message = LocalizationService.Format("Options.WindowTitle.InvalidCharsFormat", WindowTitleValidator.DescribeInvalid(text));
			TxtWindowTitle.ToolTip = message;

			if (TxtWindowTitleInvalid != null)
			{
				TxtWindowTitleInvalid.Text = message;
				TxtWindowTitleInvalid.Visibility = Visibility.Visible;
			}
		}
		catch { }
	}

	private void TxtWindowTitle_TextChanged(object sender, TextChangedEventArgs e)
	{
		UpdateWindowTitlePlaceholder();
		if (_loadingWindowTitle || TxtWindowTitle == null) return;

		// ★ 只拦「会导致错误」的字符：回车 / 换行 / 制表符这类控制字符会把 settings.ini 的一行拆成两行
		string text = TxtWindowTitle.Text ?? "";
		bool valid = WindowTitleValidator.IsValid(text);
		ApplyWindowTitleValidation(valid, text);
		if (!valid) return;   // 非法输入不生效、不落盘，等用户改好

		App.WindowTitleFormat = text;

		// 立刻生效：主窗口自己按模板重算标题
		try { (Window.GetWindow(this) as MainWindow)?.UpdateWindowTitle(); }
		catch { }

		ScheduleWindowTitleSave();
	}

	/// <summary>点击进入输入状态：提示立即隐藏（不依赖 IsKeyboardFocusWithin 的更新时机）。</summary>
	private void TxtWindowTitle_GotFocus(object sender, RoutedEventArgs e)
	{
		if (TxtWindowTitlePlaceholder != null)
			TxtWindowTitlePlaceholder.Visibility = Visibility.Collapsed;
	}

	private void TxtWindowTitle_LostFocus(object sender, RoutedEventArgs e)
	{
		// 失焦时键盘焦点已经离开；直接按文本决定，不再看 IsKeyboardFocusWithin
		if (TxtWindowTitlePlaceholder == null || TxtWindowTitle == null) return;
		TxtWindowTitlePlaceholder.Visibility = string.IsNullOrEmpty(TxtWindowTitle.Text)
			? Visibility.Visible
			: Visibility.Collapsed;
	}

	/// <summary>空值且没有键盘焦点时显示灰色默认标题；有输入或正在输入时隐藏。</summary>
	private void UpdateWindowTitlePlaceholder()
	{
		if (TxtWindowTitlePlaceholder == null || TxtWindowTitle == null) return;
		bool show = string.IsNullOrEmpty(TxtWindowTitle.Text) && !TxtWindowTitle.IsKeyboardFocusWithin;
		TxtWindowTitlePlaceholder.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
	}

	// ================================================================
	// 主界面背景模糊：复选框 + 强度滑块（全局生效，不再是单个卡池的开关）
	// ================================================================

	/// <summary>把「主界面背景模糊」的开关与强度回填到界面。</summary>
	private void LoadMainBgBlurUI()
	{
		if (ChkMainBgBlur == null) return;

		_loadingMainBgBlur = true;
		try
		{
			ChkMainBgBlur.IsChecked = App.MainBackgroundBlur;

			if (SliderMainBgBlur != null)
			{
				double value = Math.Max(SliderMainBgBlur.Minimum,
					Math.Min(SliderMainBgBlur.Maximum, App.MainBackgroundBlurRadius));
				SliderMainBgBlur.Value = value;
			}

			if (TxtMainBgBlurValue != null)
				TxtMainBgBlurValue.Text = ((int)Math.Round(App.MainBackgroundBlurRadius)).ToString();

			UpdateMainBgBlurControls();
		}
		catch { }
		finally { _loadingMainBgBlur = false; }
	}

	/// <summary>没勾选时滑块置灰：避免「调了强度却没生效」的困惑。</summary>
	private void UpdateMainBgBlurControls()
	{
		try
		{
			if (SliderMainBgBlur != null)
				SliderMainBgBlur.IsEnabled = ChkMainBgBlur != null && ChkMainBgBlur.IsChecked == true;
		}
		catch { }
	}

	private void ChkMainBgBlur_Click(object sender, RoutedEventArgs e)
	{
		if (_isLoading || _loadingMainBgBlur) return;

		App.MainBackgroundBlur = ChkMainBgBlur != null && ChkMainBgBlur.IsChecked == true;
		UpdateMainBgBlurControls();
		App.SaveSettings();

		// 主界面 / 其它页面立即按新设置重算背景
		MessageBus.Publish(new AppMessages.UiOptionsChanged());
	}

	private void SliderMainBgBlur_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
	{
		if (TxtMainBgBlurValue != null)
			TxtMainBgBlurValue.Text = ((int)Math.Round(e.NewValue)).ToString();

		if (_isLoading || _loadingMainBgBlur) return;

		// 3.75.1：允许拖到 0，表示「完全不模糊」（主界面直接用原图）
		App.MainBackgroundBlurRadius = Math.Max(0, Math.Min(100, e.NewValue));
		MessageBus.Publish(new AppMessages.UiOptionsChanged());

		// 拖动时每帧都写配置太重：停下来 350ms 再落盘
		ScheduleMainBgBlurSave();
	}

	private void ScheduleMainBgBlurSave()
	{
		try
		{
			if (_mainBgBlurSaveTimer == null)
			{
				_mainBgBlurSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
				_mainBgBlurSaveTimer.Tick += (s, e) =>
				{
					try
					{
						_mainBgBlurSaveTimer.Stop();
						App.SaveSettings();
					}
					catch { }
				};
			}

			_mainBgBlurSaveTimer.Stop();
			_mainBgBlurSaveTimer.Start();
		}
		catch { }
	}

	private void SliderMainBgBlur_MouseWheel(object sender, MouseWheelEventArgs e)
	{
		if (_isLoading || SliderMainBgBlur == null) return;

		double step = 5.0;
		double value = e.Delta > 0
			? Math.Min(SliderMainBgBlur.Maximum, SliderMainBgBlur.Value + step)
			: Math.Max(SliderMainBgBlur.Minimum, SliderMainBgBlur.Value - step);
		SliderMainBgBlur.Value = value;
		e.Handled = true;
	}

	// ================================================================
	// 3.70：行内「？」说明——鼠标悬浮显示气泡（和窗口标题提示同一个 HintBubble），不再弹窗
	// ================================================================
	private readonly List<HintBubble> _infoHints = new List<HintBubble>();
	private bool _infoHintsInited;

	private static string RenderPreferenceHintText => LocalizationService.Get("Options.InfoHint.RenderPreference");

	private static string LowEndModeHintText => LocalizationService.Get("Options.InfoHint.LowEndMode");

	private static string HideSectionHintText => LocalizationService.Get("Options.InfoHint.HideSection");

	private void AttachInfoHint(FrameworkElement target, string text)
	{
		try
		{
			if (target == null || string.IsNullOrEmpty(text)) return;
			var hint = new HintBubble(target, text);
			_infoHints.Add(hint);
			target.MouseEnter += (s, e) => hint.Show(new Point(target.ActualWidth / 2, target.ActualHeight));
			target.MouseMove += (s, e) => hint.Show(e.GetPosition(target));
			target.MouseLeave += (s, e) => hint.Hide();
		}
		catch { }
	}

	private void InitInfoHints()
	{
		if (_infoHintsInited) return;
		_infoHintsInited = true;
		AttachInfoHint(InfoMainBgBlur, LocalizationService.Get("Options.InfoHint.MainBgBlur"));
		AttachInfoHint(InfoLanguage, LocalizationService.Get("Options.Language.Desc"));
            AttachInfoHint(InfoFallback, LocalizationService.Get("Options.Language.FallbackDesc"));
		AttachInfoHint(InfoRenderPreference, RenderPreferenceHintText);
		AttachInfoHint(InfoLowEndMode, LowEndModeHintText);
		AttachInfoHint(InfoHideSection, HideSectionHintText);
	}

	/// <summary>按键停止 500 ms 后才落盘，避免每敲一个字符写一次配置。</summary>
	private void ScheduleWindowTitleSave()
	{
		try
		{
			if (_windowTitleSaveTimer == null)
			{
				_windowTitleSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
				_windowTitleSaveTimer.Tick += (s, e) =>
				{
					try
					{
						_windowTitleSaveTimer.Stop();
						App.SaveSettings();
					}
					catch { }
				};
			}

			_windowTitleSaveTimer.Stop();
			_windowTitleSaveTimer.Start();
		}
		catch { }
	}

	private void TxtWindowTitle_MouseEnter(object sender, MouseEventArgs e) => ShowWindowTitleHint(e.GetPosition(this));

	private void TxtWindowTitle_MouseMove(object sender, MouseEventArgs e) => ShowWindowTitleHint(e.GetPosition(this));

	private void TxtWindowTitle_MouseLeave(object sender, MouseEventArgs e)
	{
		try { _windowTitleHint?.Hide(); } catch { }
	}

	private void ShowWindowTitleHint(Point pos)
	{
		try
		{
			if (!IsVisible) return;
			if (_windowTitleHint == null) InitWindowTitleUI();
			_windowTitleHint?.Show(pos);
		}
		catch { }
	}

	private void BtnChangelog_Click(object sender, RoutedEventArgs e)
	{
		try
		{
			ChangelogDialog.Show(Window.GetWindow((DependencyObject)(object)this));
		}
		catch (Exception ex)
		{
			CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Format("Options.About.OpenChangelogFailedFormat", ex.Message), LocalizationService.Get("Main.Common.Error"), MessageBoxButton.OK, MessageBoxImage.Hand);
		}
	}

	/// <summary>打开「开源许可」声明（MIT 与第三方组件说明）。</summary>
	private void BtnLicenses_Click(object sender, RoutedEventArgs e)
	{
		try
		{
			LicensesDialog.Show(Window.GetWindow((DependencyObject)(object)this));
		}
		catch (Exception ex)
		{
			CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Format("Options.About.OpenLicenseFailedFormat", ex.Message), LocalizationService.Get("Main.Common.Error"), MessageBoxButton.OK, MessageBoxImage.Hand);
		}
	}

	// ================================================================
	// 性能：视觉呈现模式
	// ================================================================
	private bool _loadingRenderPreference;

	private void LoadRenderPreferenceUI()
	{
		try
		{
			if (ComboRenderPreference == null) return;
			_loadingRenderPreference = true;
			ComboRenderPreference.SelectedIndex =
				App.RenderPreference == App.RenderPreferenceKind.Fast ? 1 : 0;

			// 3.58：低配模式（3.63 起不再有「启动时显示欢迎页」开关）
			// 3.66：右侧不再显示说明文字，改成文字旁边的「?」
			if (ChkLowEndMode != null) ChkLowEndMode.IsChecked = App.LowEndMode;
		}
		catch { }
		finally { _loadingRenderPreference = false; }
	}

	private void ChkLowEndMode_Click(object sender, RoutedEventArgs e)
	{
		if (_loadingRenderPreference) return;
		try
		{
			App.LowEndMode = ChkLowEndMode != null && ChkLowEndMode.IsChecked == true;
			App.LowEndModeExplicitlySet = true;
			App.SaveSettings();
		}
		catch { }
	}

	private void ComboRenderPreference_SelectionChanged(object sender, SelectionChangedEventArgs e)
	{
		if (_loadingRenderPreference) return;

		try
		{
			App.RenderPreference = ComboRenderPreference.SelectedIndex == 1
				? App.RenderPreferenceKind.Fast
				: App.RenderPreferenceKind.Smooth;
			App.SaveSettings();
		}
		catch { }
	}

	/// <summary>3.76：反馈邮箱与 GitHub Issues 合并进同一个弹窗。</summary>
	private void BtnFeedback_Click(object sender, RoutedEventArgs e) => ShowFeedbackDialog();

	private void FeedbackRow_Click(object sender, MouseButtonEventArgs e)
	{
		// 点的是行内的「查看」按钮时交给按钮自己处理，避免同一次点击弹两次
		if (e.OriginalSource is DependencyObject src && IsInsideButton(src)) return;
		e.Handled = true;
		ShowFeedbackDialog();
	}

	private void ShowFeedbackDialog()
	{
		try
		{
			FeedbackDialog.Show(Window.GetWindow((DependencyObject)(object)this));
		}
		catch (Exception ex)
		{
			CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Format("Options.About.OpenFeedbackFailedFormat", ex.Message), LocalizationService.Get("Main.Common.Error"), MessageBoxButton.OK, MessageBoxImage.Hand);
		}
	}

	private static bool IsInsideButton(DependencyObject source)
	{
		while (source != null)
		{
			if (source is System.Windows.Controls.Primitives.ButtonBase) return true;
			try { source = VisualTreeHelper.GetParent(source); }
			catch { return false; }
		}
		return false;
	}

	/// <summary>点击「?」说明图标：弹出视觉呈现模式的说明。</summary>
	private void BtnBiliHome_Click(object sender, RoutedEventArgs e)
	{
		try
		{
			Process.Start(new ProcessStartInfo
			{
				FileName = "https://space.bilibili.com/353824557",
				UseShellExecute = true
			});
		}
		catch (Exception ex)
		{
			CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Format("Options.Common.OpenLinkFailedFormat", ex.Message), LocalizationService.Get("Main.Common.Error"), MessageBoxButton.OK, MessageBoxImage.Hand);
		}
	}

	// ================================================================
	// 帮助页：快速导航（平滑滚动）与搜索结果导航
	// ================================================================
	private sealed class HelpRunInfo
	{
		public string Text = "";
		/// <summary>这一项是行内换行（LineBreak），渲染恢复时必须原样重建。</summary>
		public bool IsLineBreak;
		public FontWeight Weight = FontWeights.Normal;
		public Brush Fore;
		public FontFamily Family;
		public double Size = double.NaN;
		public Brush Back;
	}

	private readonly List<(TextBlock Block, int Start, int Length)> _helpMatches =
		new List<(TextBlock, int, int)>();
	private int _helpMatchIndex = -1;
	private readonly Dictionary<TextBlock, List<HelpRunInfo>> _helpHighlighted =
		new Dictionary<TextBlock, List<HelpRunInfo>>();
	private DispatcherTimer _helpScrollTimer;
	/// <summary>搜索命中的底色：浅色浅蓝 / 深色深蓝（跟着主题走，深色下不能再用浅蓝底）。</summary>
	private static Brush GetHelpHighlightBrush(bool current)
	{
		try
		{
			Brush b = ThemeManager.GetBrush(current ? "Ui.SearchHighlightCurrent" : "Ui.SearchHighlight");
			if (b != null) return b;
		}
		catch { }
		return new SolidColorBrush(current
			? Color.FromRgb(0x5B, 0x9B, 0xD5)
			: Color.FromRgb(0xD6, 0xE6, 0xFF));
	}

	/// <summary>命中文字的颜色：浅色用深字 / 深色用浅字。</summary>
	private static Brush GetHelpHighlightFore(bool current)
	{
		try
		{
			Brush b = ThemeManager.GetBrush(current ? "Fg_FFFFFF" : "Fg_HelpText");
			if (b != null) return b;
		}
		catch { }
		return Brushes.White;
	}

	/// <summary>
	/// 3.77.0-snapshot-21：从深色切回浅色时，帮助正文里被搜索高亮重建过的 Run 会带着旧的局部前景色，
	/// 看上去仍停在深色样式。切主题后把这些 Run 的局部 Foreground 清掉，让 TextBlock 的
	/// DynamicResource 重新生效；搜索框里还有词时再按新主题重跑一次高亮。
	/// </summary>
	private void OnThemeChangedForHelp(object sender, EventArgs e)
	{
		try
		{
			if (!IsLoaded) return;
			if (_helpHighlighted.Count > 0) ClearHelpHighlight();
			foreach (var block in EnumerateHelpTextBlocks())
			{
				foreach (var inline in block.Inlines)
				{
					if (inline is Run run) run.ClearValue(TextElement.ForegroundProperty);
				}
			}
			if (HelpSearch != null && !string.IsNullOrWhiteSpace(HelpSearch.SearchText))
			{
				HighlightAllHelpMatches();
			}
		}
		catch { }
	}

	private readonly Dictionary<TextBlock, List<(int Start, int Length, int Index)>> _helpRanges =
		new Dictionary<TextBlock, List<(int, int, int)>>();

	private TextBlock _helpCurrentBlock;

	/// <summary>目录：平滑滚动到对应章节。</summary>
	private void HelpToc_Click(object sender, RoutedEventArgs e)
	{
		try
		{
			if (!(sender is FrameworkElement fe) || !(fe.Tag is string tag)) return;
			if (FindName(tag) is FrameworkElement target) ScrollHelpTo(target);
		}
		catch { }
	}

	private void HelpSearch_SearchChanged(string text)
	{
		try
		{
			string q = (text ?? "").Trim();
			_helpMatches.Clear();
			_helpMatchIndex = -1;
			ClearHelpHighlight();

			if (q.Length > 0)
			{
				// 按文档顺序（从上到下）收集每个命中位置
				foreach (var block in EnumerateHelpTextBlocks())
				{
					string content = GetHelpText(block);
					int from = 0;
					while (from <= content.Length - q.Length)
					{
						int hit = content.IndexOf(q, from, StringComparison.CurrentCultureIgnoreCase);
						if (hit < 0) break;
						_helpMatches.Add((block, hit, q.Length));
						from = hit + Math.Max(1, q.Length);
					}
				}
			}

			bool many = _helpMatches.Count > 1;
			ShowHelpMatchBar(many);
			SetHelpSearchError(q.Length > 0 && _helpMatches.Count == 0);

			if (_helpMatches.Count > 0)
			{
				HighlightAllHelpMatches();
				_helpMatchIndex = 0;
				GoToHelpMatch();
			}
			else
			{
				UpdateHelpMatchText();
			}
		}
		catch { }
	}

	/// <summary>无结果时：搜索框描边变红，并在下方显示「未找到任何结果」。</summary>
	private void SetHelpSearchError(bool error)
	{
		try
		{
			if (HelpNoResult != null)
			{
				bool wasShown = _helpNoResultShown;
				_helpNoResultShown = error;

				HelpNoResult.Visibility = error ? Visibility.Visible : Visibility.Collapsed;
				if (error)
				{
					// 只在从「无提示」变为「有提示」时播放一次滑入 + 淡入
					if (!wasShown) AnimateHelpNoResultIn();
				}
				else ResetHelpNoResultIcon();
			}

			var border = HelpSearch?.FindName("ExpandedPanel") as Border;
			if (border == null) return;

			if (error)
			{
				border.BorderBrush = (TryFindResource("Fg_D32F2F") as Brush) ?? new SolidColorBrush(Colors.Red);
				border.BorderThickness = new Thickness(1.6);
			}
			else
			{
				border.BorderBrush = (TryFindResource("Bd_D0D0D0") as Brush) ?? border.BorderBrush;
				border.BorderThickness = new Thickness(1);
			}
		}
		catch { }
	}

	// ===== 搜索命中导航条（上一个 / 下一个 / 计数）=====

	private bool _helpNoResultShown;

	private bool _helpBarShouldShow;
	private int _helpBarOriginalIndex = -1;
	private DispatcherTimer _helpBarCollapseTimer;

	/// <summary>
	/// 结果多于 1 个时显示「上一个 / 下一个」：搜索框先平滑左移让出位置，按钮淡入并轻微放大回弹。
	/// 收起时按钮与计数从左到右依次「先放大再缩小消失」，同一时刻搜索框向右平移。
	/// </summary>
	private void ShowHelpMatchBar(bool show)
	{
		try
		{
			if (HelpMatchBar == null) return;

			if (show)
			{
				_helpBarShouldShow = true;
				StopHelpBarCollapseTimer();
				RestoreHelpBarFromAnimLayer();
				if (HelpMatchBar.Visibility == Visibility.Visible) return;

				ResetHelpMatchChildren();

				double beforeX = 0;
				if (HelpSearch != null)
					beforeX = HelpSearch.TransformToAncestor(GetHelpSearchAnchor()).Transform(new Point(0, 0)).X;

				HelpMatchBar.Visibility = Visibility.Visible;
				HelpSearchPanel?.UpdateLayout();

				double afterX = beforeX;
				if (HelpSearch != null)
					afterX = HelpSearch.TransformToAncestor(GetHelpSearchAnchor()).Transform(new Point(0, 0)).X;

				AnimateHelpSearchShift(beforeX - afterX, 0, 200);

				// 按钮：淡入 + 略放大后回弹
				HelpMatchBar.BeginAnimation(UIElement.OpacityProperty, null);
				if (App.IsAnimationDisabled)
				{
					HelpMatchBar.Opacity = 1;
					HelpMatchBar.RenderTransform = Transform.Identity;
					return;
				}

				HelpMatchBar.Opacity = 0;
				var scale = new ScaleTransform(0.84, 0.84);
				HelpMatchBar.RenderTransformOrigin = new Point(0.5, 0.5);
				HelpMatchBar.RenderTransform = scale;

				var pop = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(260) };
				pop.KeyFrames.Add(new EasingDoubleKeyFrame(0.84, KeyTime.FromTimeSpan(TimeSpan.Zero)));
				pop.KeyFrames.Add(new EasingDoubleKeyFrame(1.06, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(150)),
					new CubicEase { EasingMode = EasingMode.EaseOut }));
				pop.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(260)),
					new CubicEase { EasingMode = EasingMode.EaseOut }));
				scale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
				scale.BeginAnimation(ScaleTransform.ScaleYProperty, pop.Clone());

				HelpMatchBar.BeginAnimation(UIElement.OpacityProperty,
					new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)));
				return;
			}

			// ---------------- 收起 ----------------
			_helpBarShouldShow = false;
			StopHelpBarCollapseTimer();

			if (HelpMatchBar.Visibility != Visibility.Visible && _helpBarOriginalIndex < 0) return;

			if (App.IsAnimationDisabled)
			{
				CollapseHelpMatchBar();
				return;
			}

			var anchor = GetHelpSearchAnchor() as FrameworkElement;
			if (anchor == null)
			{
				CollapseHelpMatchBar();
				return;
			}

			// 1) 先把按钮条整体搬到顶部的动画层，位置不变，避免收窄时子元素被挤压错位
			double hideBeforeX = 0;
			if (HelpSearch != null)
				hideBeforeX = HelpSearch.TransformToAncestor(anchor).Transform(new Point(0, 0)).X;

			var pos = HelpMatchBar.TransformToAncestor(anchor).Transform(new Point(0, 0));
			if (_helpBarOriginalIndex < 0 && HelpSearchPanel != null)
				_helpBarOriginalIndex = HelpSearchPanel.Children.IndexOf(HelpMatchBar);

			if (HelpSearchPanel != null && HelpSearchPanel.Children.Contains(HelpMatchBar))
				HelpSearchPanel.Children.Remove(HelpMatchBar);

			if (HelpAnimLayer != null && !HelpAnimLayer.Children.Contains(HelpMatchBar))
			{
				// Canvas 里 Margin 仍会偏移，先减掉，保证视觉位置完全不变
				double marginLeft = HelpMatchBar.Margin.Left;
				double marginTop = HelpMatchBar.Margin.Top;
				Canvas.SetLeft(HelpMatchBar, Math.Max(0, pos.X - marginLeft));
				Canvas.SetTop(HelpMatchBar, Math.Max(0, pos.Y - marginTop));
				HelpAnimLayer.Children.Add(HelpMatchBar);
			}

			HelpMatchBar.Visibility = Visibility.Visible;
			HelpMatchBar.ClipToBounds = false;
			HelpMatchBar.Width = double.NaN;
			anchor.UpdateLayout();

			// 2) 布局已经收好：搜索框从旧位置平滑滑到新位置（匀加速 → 匀减速）
			double hideAfterX = hideBeforeX;
			if (HelpSearch != null)
				hideAfterX = HelpSearch.TransformToAncestor(anchor).Transform(new Point(0, 0)).X;
			AnimateHelpSearchShift(hideBeforeX - hideAfterX, 60, 220);

			// 3) 子元素从左到右依次「先放大、再缩小消失」
			foreach (var child in HelpMatchBar.Children)
			{
				if (child is FrameworkElement element)
					AnimateHelpChildPopOut(element, 0);
			}

			// 4) 全部播完后收起
			var timer = new DispatcherTimer(DispatcherPriority.Background)
			{
				Interval = TimeSpan.FromMilliseconds(280)
			};
			timer.Tick += (s, e) =>
			{
				timer.Stop();
				if (_helpBarShouldShow) return;
				CollapseHelpMatchBar();
			};
			_helpBarCollapseTimer = timer;
			timer.Start();
		}
		catch { }
	}

	/// <summary>提示小字（图标 + 文字）整体淡入；位置随搜索框一起平移。</summary>
	private void AnimateHelpNoResultIn()
	{
		if (HelpNoResult == null) return;

		try
		{
			HelpNoResult.BeginAnimation(UIElement.OpacityProperty, null);

			if (App.IsAnimationDisabled)
			{
				HelpNoResult.Opacity = 1;
				return;
			}

			HelpNoResult.Opacity = 0;
			HelpNoResult.BeginAnimation(UIElement.OpacityProperty,
				new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180))
				{
					EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
				});
		}
		catch { }
	}

	private void ResetHelpNoResultIcon()
	{
		try
		{
			if (HelpNoResult != null)
			{
				HelpNoResult.BeginAnimation(UIElement.OpacityProperty, null);
				HelpNoResult.Opacity = 1;
				if (HelpNoResult.RenderTransform is TranslateTransform hintShift)
				{
					hintShift.BeginAnimation(TranslateTransform.XProperty, null);
					hintShift.X = 0;
				}
			}

			if (TxtHelpNoResultIcon?.RenderTransform is TranslateTransform iconShift)
			{
				iconShift.BeginAnimation(TranslateTransform.XProperty, null);
				iconShift.X = 0;
			}
		}
		catch { }
	}

	/// <summary>搜索框平移：delta 为「抵消布局位移所需的临时偏移」，动画到 0。</summary>
	private void AnimateHelpSearchShift(double delta, int delayMs = 0, int durationMs = 220)
	{
		// 搜索框和下方提示小字使用同一个偏移与同一条动画，保证完全同步平移
		AnimateHelpElementShift(HelpSearch, delta, delayMs, durationMs);
		AnimateHelpElementShift(HelpNoResult, delta, delayMs, durationMs);
	}

	private static void AnimateHelpElementShift(UIElement element, double delta, int delayMs, int durationMs)
	{
		if (element == null) return;

		var tt = element.RenderTransform as TranslateTransform;
		if (tt == null)
		{
			tt = new TranslateTransform();
			element.RenderTransform = tt;
		}

		tt.BeginAnimation(TranslateTransform.XProperty, null);

		if (App.IsAnimationDisabled || Math.Abs(delta) < 0.5)
		{
			tt.X = 0;
			return;
		}

		tt.X = delta;
		tt.BeginAnimation(TranslateTransform.XProperty,
			new DoubleAnimation(delta, 0, TimeSpan.FromMilliseconds(durationMs))
			{
				BeginTime = TimeSpan.FromMilliseconds(delayMs),
				// 匀加速 → 匀减速
				EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut }
			});
	}

	private void StopHelpBarCollapseTimer()
	{
		_helpBarCollapseTimer?.Stop();
		_helpBarCollapseTimer = null;
	}

	/// <summary>把按钮条从动画层放回原位置（收起状态）。</summary>
	private void RestoreHelpBarFromAnimLayer()
	{
		try
		{
			if (HelpMatchBar == null || HelpAnimLayer == null) return;
			if (!HelpAnimLayer.Children.Contains(HelpMatchBar)) return;

			HelpAnimLayer.Children.Remove(HelpMatchBar);
			Canvas.SetLeft(HelpMatchBar, 0);
			Canvas.SetTop(HelpMatchBar, 0);

			if (HelpSearchPanel != null)
			{
				int index = _helpBarOriginalIndex;
				if (index < 0 || index > HelpSearchPanel.Children.Count)
					index = HelpSearchPanel.Children.Count;
				if (!HelpSearchPanel.Children.Contains(HelpMatchBar))
					HelpSearchPanel.Children.Insert(index, HelpMatchBar);
			}

			_helpBarOriginalIndex = -1;
			HelpMatchBar.Visibility = Visibility.Collapsed;
			ResetHelpMatchChildren();
		}
		catch { }
	}

	/// <summary>单个按钮 / 计数的消失动画：先略微放大，再立刻缩小并淡出。</summary>
	private static void AnimateHelpChildPopOut(FrameworkElement element, int delayMs)
	{
		if (element == null) return;

		var scale = element.RenderTransform as ScaleTransform;
		if (scale == null)
		{
			scale = new ScaleTransform(1, 1);
			element.RenderTransformOrigin = new Point(0.5, 0.5);
			element.RenderTransform = scale;
		}

		var duration = TimeSpan.FromMilliseconds(120);
		var begin = TimeSpan.FromMilliseconds(delayMs);

		var pop = new DoubleAnimationUsingKeyFrames { Duration = duration, BeginTime = begin };
		pop.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
		pop.KeyFrames.Add(new EasingDoubleKeyFrame(1.14, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(35)),
			new CubicEase { EasingMode = EasingMode.EaseOut }));
		pop.KeyFrames.Add(new EasingDoubleKeyFrame(0.1, KeyTime.FromTimeSpan(duration),
			new CubicEase { EasingMode = EasingMode.EaseIn }));
		scale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
		scale.BeginAnimation(ScaleTransform.ScaleYProperty, pop.Clone());

		var fade = new DoubleAnimationUsingKeyFrames { Duration = duration, BeginTime = begin };
		fade.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
		fade.KeyFrames.Add(new EasingDoubleKeyFrame(0.9, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(35))));
		fade.KeyFrames.Add(new EasingDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(duration)));
		element.BeginAnimation(UIElement.OpacityProperty, fade);
	}

	/// <summary>复位子元素动画状态，供下次显示使用。</summary>
	private void ResetHelpMatchChildren()
	{
		if (HelpMatchBar == null) return;
		HelpMatchBar.Children.OfType<FrameworkElement>().ToList().ForEach(element =>
		{
			element.BeginAnimation(UIElement.OpacityProperty, null);
			element.Opacity = 1;
			element.RenderTransform = Transform.Identity;
		});
	}

	/// <summary>计算搜索框位移用的稳定参照（搜索框所在面板的父级）。</summary>
	private Visual GetHelpSearchAnchor()
	{
		var parent = HelpSearchPanel?.Parent as Visual;
		return parent ?? (Visual)this;
	}

	/// <summary>收起按钮条并复位所有动画状态。</summary>
	private void CollapseHelpMatchBar()
	{
		try
		{
			StopHelpBarCollapseTimer();
			RestoreHelpBarFromAnimLayer();

			HelpMatchBar.BeginAnimation(UIElement.OpacityProperty, null);
			HelpMatchBar.BeginAnimation(FrameworkElement.WidthProperty, null);
			HelpMatchBar.ClearValue(FrameworkElement.WidthProperty);
			HelpMatchBar.ClipToBounds = false;
			HelpMatchBar.Visibility = Visibility.Collapsed;
			HelpMatchBar.Opacity = 1;
			HelpMatchBar.RenderTransform = Transform.Identity;

			if (HelpSearch?.RenderTransform is TranslateTransform t2)
			{
				t2.BeginAnimation(TranslateTransform.XProperty, null);
				t2.X = 0;
			}
		}
		catch { }
	}

		private void HelpPrev_Click(object sender, RoutedEventArgs e) => StepHelpMatch(-1);

	private void HelpNext_Click(object sender, RoutedEventArgs e) => StepHelpMatch(1);

	private void StepHelpMatch(int delta)
	{
		try
		{
			if (_helpMatches.Count == 0) return;
			_helpMatchIndex = (_helpMatchIndex + delta + _helpMatches.Count) % _helpMatches.Count;
			GoToHelpMatch();
		}
		catch { }
	}

	private void GoToHelpMatch()
	{
		if (_helpMatchIndex < 0 || _helpMatchIndex >= _helpMatches.Count) return;

		// 所有命中保持浅色高亮；当前这条换成醒目的颜色，并滚动到它
		var match = _helpMatches[_helpMatchIndex];
		ApplyCurrentHelpHighlight(match.Block);
		ScrollHelpTo(match.Block);
		UpdateHelpMatchText();
	}

	/// <summary>把「当前命中」所在段落重绘一次：其余命中浅色，当前这条深色。</summary>
	private void ApplyCurrentHelpHighlight(TextBlock currentBlock)
	{
		try
		{
			var previous = _helpCurrentBlock;
			if (previous != null && !ReferenceEquals(previous, currentBlock)
				&& _helpHighlighted.TryGetValue(previous, out var prevRuns)
				&& _helpRanges.TryGetValue(previous, out var prevRanges))
			{
				RenderHelpRuns(previous, prevRuns, prevRanges, -1);
			}

			_helpCurrentBlock = currentBlock;

			if (currentBlock != null
				&& _helpHighlighted.TryGetValue(currentBlock, out var runs)
				&& _helpRanges.TryGetValue(currentBlock, out var ranges))
			{
				RenderHelpRuns(currentBlock, runs, ranges, _helpMatchIndex);
			}
		}
		catch { }
	}

	private void UpdateHelpMatchText()
	{
		if (TxtHelpMatch == null) return;
		TxtHelpMatch.Text = _helpMatches.Count == 0
			? ""
			: $"{_helpMatchIndex + 1} / {_helpMatches.Count}";
	}

	private void ScrollHelpTo(FrameworkElement target)
	{
		try
		{
			if (HelpScroll == null || target == null) return;
			var content = HelpScroll.Content as FrameworkElement;
			if (content == null) return;

			double y = target.TransformToAncestor(content).Transform(new Point(0, 0)).Y - 12;
			SmoothScrollHelpTo(y);
		}
		catch { }
	}

	/// <summary>平滑滚动（ScrollViewer 的 Offset 不能直接动画，这里用定时器做缓动）。</summary>
	private void SmoothScrollHelpTo(double targetOffset, int durationMs = 260)
	{
		if (HelpScroll == null) return;

		_helpScrollTimer?.Stop();

		double from = HelpScroll.VerticalOffset;
		double to = Math.Max(0, Math.Min(targetOffset, HelpScroll.ScrollableHeight));
		if (Math.Abs(to - from) < 0.5)
		{
			HelpScroll.ScrollToVerticalOffset(to);
			return;
		}

		var watch = Stopwatch.StartNew();
		var timer = new DispatcherTimer(DispatcherPriority.Render)
		{
			Interval = TimeSpan.FromMilliseconds(15)
		};
		_helpScrollTimer = timer;

		timer.Tick += (s, e) =>
		{
			double t = Math.Min(1.0, watch.ElapsedMilliseconds / (double)durationMs);
			double eased = 1 - Math.Pow(1 - t, 3);   // ease-out
			HelpScroll.ScrollToVerticalOffset(from + (to - from) * eased);
			if (t >= 1) timer.Stop();
		};
		timer.Start();
	}

	/// <summary>只高亮命中的关键词本身，而不是整段文字。</summary>
	/// <summary>把当前搜索命中的所有关键词一次性全部高亮（同一段落里的多处命中也会全部标出）。</summary>
	private void HighlightAllHelpMatches()
	{
		ClearHelpHighlight();
		if (_helpMatches.Count == 0) return;

		try
		{
			// 先按段落分好区间，并记下每个命中在结果列表里的序号
			for (int i = 0; i < _helpMatches.Count; i++)
			{
				var match = _helpMatches[i];
				if (match.Block == null) continue;

				if (!_helpRanges.TryGetValue(match.Block, out var list))
				{
					list = new List<(int Start, int Length, int Index)>();
					_helpRanges[match.Block] = list;
				}
				list.Add((match.Start, match.Length, i));
			}

			foreach (var pair in _helpRanges)
			{
				var block = pair.Key;
				var runs = CaptureHelpRuns(block);
				_helpHighlighted[block] = runs;
				RenderHelpRuns(block, runs, pair.Value.OrderBy(r => r.Start).ToList(), -1);
			}
		}
		catch { }
	}

	/// <summary>
	/// 按给定区间重建段落 Inlines：普通命中用浅黄，当前命中（Index == currentIndex）用深色。
	/// </summary>
	private static void RenderHelpRuns(TextBlock block, List<HelpRunInfo> runs,
									   List<(int Start, int Length, int Index)> ranges, int currentIndex)
	{
		var inlines = new List<Inline>();
		int offset = 0;

		foreach (var run in runs)
		{
			if (run.IsLineBreak)
			{
				inlines.Add(new LineBreak());
				continue;
			}

			string text = run.Text ?? "";
			int runStart = offset;
			int runEnd = offset + text.Length;
			offset = runEnd;

			int cursor = runStart;
			foreach (var range in ranges)
			{
				int hitStart = Math.Max(range.Start, runStart);
				int hitEnd = Math.Min(range.Start + range.Length, runEnd);
				if (hitEnd <= hitStart) continue;

				if (hitStart > cursor)
					inlines.Add(CreateRun(run, text.Substring(cursor - runStart, hitStart - cursor), null));

				// 3.52：高亮颜色跟着主题走（深色下不能用浅蓝底 + 白字，会变成一块看不清的白斑）
				bool isCurrent = range.Index == currentIndex;
				Brush brush = GetHelpHighlightBrush(isCurrent);
				inlines.Add(CreateRun(run, text.Substring(hitStart - runStart, hitEnd - hitStart), brush,
									  isCurrent ? GetHelpHighlightFore(true) : GetHelpHighlightFore(false)));
				cursor = hitEnd;
			}

			if (cursor < runEnd)
				inlines.Add(CreateRun(run, text.Substring(cursor - runStart, runEnd - cursor), null));
		}

		block.Inlines.Clear();
		foreach (var inline in inlines) block.Inlines.Add(inline);
	}

	private static Run CreateRun(HelpRunInfo info, string text, Brush highlight, Brush highlightFore = null)
	{
		var run = new Run(text);
		try
		{
			run.FontWeight = info.Weight;
			if (highlight != null)
			{
				// 高亮段用专门的前景色，保证在深色 / 浅色底上都看得清
				run.Foreground = highlightFore ?? info.Fore;
			}
			else if (info.Fore != null)
			{
				run.Foreground = info.Fore;
			}
			if (info.Family != null) run.FontFamily = info.Family;
			if (!double.IsNaN(info.Size)) run.FontSize = info.Size;
			run.Background = highlight ?? info.Back;
		}
		catch { }
		return run;
	}

	private List<HelpRunInfo> CaptureHelpRuns(TextBlock block)
	{
		var list = new List<HelpRunInfo>();
		if (block.Inlines != null && block.Inlines.Count > 0)
		{
			foreach (var inline in block.Inlines) CaptureInline(list, inline, block);
		}
		else if (!string.IsNullOrEmpty(block.Text))
		{
			// 3.77.0-snapshot-21：不要固定捕获 TextBlock 当前的前景 brush，否则重建出的 Run
			// 会把当时的主题色写死；留空让 Run 继续继承 TextBlock 的 DynamicResource。
			list.Add(new HelpRunInfo { Text = block.Text, Fore = null });
		}
		return list;
	}

	private static void CaptureInline(List<HelpRunInfo> list, Inline inline, TextBlock host)
	{
		if (inline is System.Windows.Documents.LineBreak)
		{
			list.Add(new HelpRunInfo { IsLineBreak = true });
			return;
		}
		if (inline is Run run)
		{
			list.Add(new HelpRunInfo
			{
				Text = run.Text ?? "",
				Weight = run.FontWeight,
				Fore = run.Foreground,
				Family = run.FontFamily,
				Size = run.FontSize,
				Back = run.Background
			});
			return;
		}
		if (inline is Span span)
		{
			foreach (var child in span.Inlines) CaptureInline(list, child, host);
		}
	}

	private void ClearHelpHighlight()
	{
		try
		{
			foreach (var pair in _helpHighlighted.ToList())
			{
				var block = pair.Key;
				var runs = pair.Value;
				if (block == null || runs == null) continue;

				block.Inlines.Clear();
				foreach (var info in runs)
				{
					if (info.IsLineBreak)
					{
						block.Inlines.Add(new LineBreak());
						continue;
					}
					block.Inlines.Add(CreateRun(info, info.Text ?? "", null));
				}
			}
		}
		catch { }
		_helpHighlighted.Clear();
		_helpRanges.Clear();
		_helpCurrentBlock = null;
	}
	private IEnumerable<TextBlock> EnumerateHelpTextBlocks()
	{
		var content = HelpScroll?.Content as DependencyObject;
		if (content == null) yield break;
		foreach (var block in EnumerateInDocumentOrder(content))
		{
			if (!(block is TextBlock tb) || string.IsNullOrWhiteSpace(GetHelpText(tb))) continue;
			// 「快速导航」按钮里也有文字，搜索时跳过它们，只搜正文
			if (IsInsideHelpToc(tb)) continue;
			if (IsInsideHelpAiNotice(tb)) continue;
			yield return tb;
		}
	}

	/// <summary>该元素是否位于「快速导航」按钮组内。</summary>
	private bool IsInsideHelpToc(DependencyObject node)
	{
		if (HelpToc == null) return false;

		var current = node;
		for (int depth = 0; depth < 24 && current != null; depth++)
		{
			if (ReferenceEquals(current, HelpToc)) return true;
			try { current = VisualTreeHelper.GetParent(current); } catch { return false; }
		}
		return false;
	}

	/// <summary>该元素是否位于帮助页顶部 AI 辅助生成提示框内。</summary>
	private bool IsInsideHelpAiNotice(DependencyObject node)
	{
		if (HelpAiNotice == null) return false;

		var current = node;
		for (int depth = 0; depth < 24 && current != null; depth++)
		{
			if (ReferenceEquals(current, HelpAiNotice)) return true;
			try { current = VisualTreeHelper.GetParent(current); } catch { return false; }
		}
		return false;
	}

	/// <summary>按可视树顺序（从第一个子元素开始）深度优先，保证从上往下。</summary>
	private static IEnumerable<DependencyObject> EnumerateInDocumentOrder(DependencyObject root)
	{
		int count = 0;
		try { count = VisualTreeHelper.GetChildrenCount(root); } catch { }
		for (int i = 0; i < count; i++)
		{
			DependencyObject child = null;
			try { child = VisualTreeHelper.GetChild(root, i); } catch { }
			if (child == null) continue;
			yield return child;
			foreach (var d in EnumerateInDocumentOrder(child)) yield return d;
		}
	}

	private static string GetHelpText(TextBlock block)
	{
		if (block == null) return "";
		if (block.Inlines != null && block.Inlines.Count > 0)
		{
			var sb = new System.Text.StringBuilder();
			foreach (var inline in block.Inlines) AppendInlineText(sb, inline);
			return sb.ToString();
		}
		return block.Text ?? "";
	}

	private static void AppendInlineText(System.Text.StringBuilder sb, Inline inline)
	{
		if (inline is Run run) { sb.Append(run.Text); return; }
		if (inline is Span span)
		{
			foreach (var child in span.Inlines) AppendInlineText(sb, child);
		}
	}


	private void LoadUIState()
	{
		LoadLanguageCombo();
		InitInfoHints();
		RefreshDirectoryUI();
		if (TxtScreenshotDir != null)
		{
			TxtScreenshotDir.Text = App.ScreenshotDir;
		}
		LoadPoolComboBox();
		UpdateHistoryButtonUI();
		UpdateAnimationButtonUI();
		RefreshHideOptionsUI();
		RefreshSpecialChallengeUI();
		UpdateThemeUI();
		UpdateContextMenuStyleUI();
		UpdateMainPageLayoutUI();
		LoadMainBgBlurUI();
		LoadWindowSizeUI();
	}

	// ================================================================
	// 3.79.0：资源目录语言文件监听（500ms 防抖后刷新下拉列表）
	// ================================================================

	private FileSystemWatcher? _languageWatcher;
	private DispatcherTimer? _languageRefreshTimer;

	private void StartLanguageWatcher()
	{
		try
		{
			StopLanguageWatcher();
			string dir = LocalizationService.ExternalDir;
			if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
			_languageWatcher = new FileSystemWatcher(dir, "*.lang")
			{
				NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime,
				IncludeSubdirectories = false,
				EnableRaisingEvents = true
			};
			FileSystemEventHandler handler = (s, e) => ScheduleLanguageRefresh();
			_languageWatcher.Created += handler;
			_languageWatcher.Changed += handler;
			_languageWatcher.Deleted += handler;
			_languageWatcher.Renamed += (s, e) => ScheduleLanguageRefresh();
		}
		catch (Exception ex) { RuntimeLog.Error(ex, "启动语言目录监听失败"); }
	}

	private void StopLanguageWatcher()
	{
		try
		{
			if (_languageWatcher != null)
			{
				_languageWatcher.EnableRaisingEvents = false;
				_languageWatcher.Dispose();
				_languageWatcher = null;
			}
			if (_languageRefreshTimer != null)
			{
				_languageRefreshTimer.Stop();
				_languageRefreshTimer = null;
			}
		}
		catch { }
	}

	private void ScheduleLanguageRefresh()
	{
		try
		{
			Dispatcher.BeginInvoke(new Action(() =>
			{
				try
				{
					if (_languageRefreshTimer == null)
					{
						_languageRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
						_languageRefreshTimer.Tick += (s, e) =>
						{
							_languageRefreshTimer?.Stop();
							try
							{
								LocalizationService.Scan();
								LoadLanguageCombo();
							}
							catch (Exception ex) { RuntimeLog.Error(ex, "刷新语言列表失败"); }
						};
					}
					_languageRefreshTimer.Stop();
					_languageRefreshTimer.Start();
				}
				catch { }
			}));
		}
		catch { }
	}

/// <summary>3.79.0-Snapshot-7：语言下拉框——Languages 列表（唯一标识 = Language + Region）。</summary>
	private void LoadLanguageCombo()
	{
		if (ComboLanguage == null) return;
		bool isLoading = _isLoading;
		_isLoading = true;
		try
		{
			ComboLanguage.Items.Clear();
			int selected = -1;
			string current = LocalizationService.CurrentKey;
			foreach (var info in LocalizationService.Languages)
			{
				var item = new ComboBoxItem { Content = info.DisplayName, Tag = info.Key };
				ComboLanguage.Items.Add(item);
				if (string.Equals(info.Key, current, StringComparison.Ordinal)) selected = ComboLanguage.Items.Count - 1;
			}
			if (selected < 0 && ComboLanguage.Items.Count > 0) selected = 0;
			ComboLanguage.SelectedIndex = selected;
			if (TxtTranslationNote != null)
			{
				string hint = "";
				if (string.IsNullOrWhiteSpace(LocalizationService.ExternalDir))
					hint = LocalizationService.Get("Options.Language.NoResourceDirHint");
				else if (LocalizationService.MissingCount > 0)
				{
					string altName = LocalizationService.DisplayNameOf(LocalizationService.FallbackKey);
					hint = LocalizationService.Format("Options.Language.MissingFallbackFormat", LocalizationService.MissingCount, altName);
				}
				string note = LocalizationService.Get("Options.Language.TranslationNote");
				TxtTranslationNote.Text = string.IsNullOrEmpty(hint) ? note : note + " " + hint;
			}
			// 3.79.0-Snapshot-5：只有当前语言不完整时才显示「替代语言」行
			if (RowFallback != null)
			{
				var cur = LocalizationService.CurrentLanguage;
				RowFallback.Visibility = (cur != null && !cur.IsComplete) ? Visibility.Visible : Visibility.Collapsed;
			}
			LoadFallbackCombo();
			BuildDuplicateRows();
		}
		catch (Exception ex) { RuntimeLog.Error(ex, "加载语言列表失败"); }
		finally { _isLoading = isLoading; }
	}

	/// <summary>3.79.0-Snapshot-7：替代语言下拉框——列出全部语言，不完整的加「（不完整）」后缀。</summary>
	private void LoadFallbackCombo()
	{
		if (ComboFallback == null) return;
		bool isLoading = _isLoading;
		_isLoading = true;
		try
		{
			ComboFallback.Items.Clear();
			string current = LocalizationService.FallbackKey;
			int selected = -1;
			foreach (var info in LocalizationService.Languages)
			{
				string name = info.DisplayName;
				if (!info.IsComplete) name += LocalizationService.Get("Options.Language.IncompleteSuffix");
				var item = new ComboBoxItem { Content = name, Tag = info.Key };
				ComboFallback.Items.Add(item);
				if (string.Equals(info.Key, current, StringComparison.Ordinal)) selected = ComboFallback.Items.Count - 1;
			}
			if (selected < 0 && ComboFallback.Items.Count > 0) selected = 0;
			ComboFallback.SelectedIndex = selected;
		}
		catch (Exception ex) { RuntimeLog.Error(ex, "加载替代语言列表失败"); }
		finally { _isLoading = isLoading; }
	}

	/// <summary>3.79.0-Snapshot-7：同 Language+Region 多个文件时，逐组让用户选择生效文件。</summary>
	private void BuildDuplicateRows()
	{
		if (PanelDuplicateFiles == null || PanelDuplicateRows == null) return;
		PanelDuplicateRows.Children.Clear();
		if (LocalizationService.DuplicateGroups.Count == 0)
		{
			PanelDuplicateFiles.Visibility = Visibility.Collapsed;
			return;
		}
		PanelDuplicateFiles.Visibility = Visibility.Visible;
		try
		{
			foreach (var group in LocalizationService.DuplicateGroups)
			{
				var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
				row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
				row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(260) });
				var label = new TextBlock
				{
					Text = group.DisplayName,
					Style = TryFindResource("OptionsRowLabelStyle") as Style,
					VerticalAlignment = VerticalAlignment.Center
				};
				Grid.SetColumn(label, 0);
				row.Children.Add(label);

				var combo = new ComboBox
				{
					Width = 260,
					Height = 30,
					FontSize = 13,
					HorizontalAlignment = HorizontalAlignment.Right,
					Style = TryFindResource("AppComboBoxStyle") as Style,
					Tag = group.Key
				};
				foreach (var file in group.Files)
				{
					string name = string.IsNullOrWhiteSpace(file.FilePath) ? file.DisplayName : Path.GetFileName(file.FilePath);
					if (file.IsBuiltIn) name += LocalizationService.Get("Options.Language.BuiltInFileSuffix");
					var item = new ComboBoxItem { Content = name, Tag = file.FilePath };
					combo.Items.Add(item);
					if (group.Active != null && string.Equals(file.FilePath, group.Active.FilePath, StringComparison.OrdinalIgnoreCase))
						combo.SelectedItem = item;
				}
				combo.SelectionChanged += DuplicateCombo_SelectionChanged;
				Grid.SetColumn(combo, 1);
				row.Children.Add(combo);
				PanelDuplicateRows.Children.Add(row);
			}
		}
		catch (Exception ex) { RuntimeLog.Error(ex, "构建重复语言文件列表失败"); }
	}

	/// <summary>重复语言文件：用户选择生效文件后重新扫描；SetFileChoice 会触发 LanguageChanged → 页面重建。</summary>
	private void DuplicateCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
	{
		if (_isLoading || sender is not ComboBox combo || combo.Tag is not string key) return;
		if (combo.SelectedItem is not ComboBoxItem item) return;
		string path = item.Tag as string ?? "";
		if (string.IsNullOrWhiteSpace(path)) return;
		try { LocalizationService.SetFileChoice(key, path); }
		catch (Exception ex) { RuntimeLog.Error(ex, "切换重复语言文件失败"); }
	}

	/// <summary>3.79.0-Snapshot-5：切换替代语言；不完整 / 不可读的语言不能选，提示后恢复原值。</summary>
	private void ComboFallback_SelectionChanged(object sender, SelectionChangedEventArgs e)
	{
		if (_isLoading || ComboFallback == null) return;
		try
		{
			if (ComboFallback.SelectedItem is not ComboBoxItem item) return;
			string key = item.Tag as string ?? "";
			if (string.IsNullOrEmpty(key) || string.Equals(key, LocalizationService.FallbackKey, StringComparison.Ordinal)) return;

			string? err = LocalizationService.SetFallbackLanguage(key);
			if (err == null)
			{
				var alt = LocalizationService.FindByKey(key);
				App.FallbackLanguageName = alt?.Name ?? LocalizationService.DefaultName;
				App.FallbackLanguageRegion = alt?.Region ?? LocalizationService.DefaultRegion;
				App.SaveSettings();
				string display = LocalizationService.DisplayNameOf(key);
				ToastNotification.ShowSuccess(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Format("Options.Language.FallbackAppliedFormat", display));
				LoadLanguageCombo();
				return;
			}

			CustomMessageBox.Show(Window.GetWindow(this), err,
				LocalizationService.Get("Options.Language.FallbackIncompleteTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
			LoadFallbackCombo();
		}
		catch (Exception ex) { RuntimeLog.Error(ex, "切换替代语言失败"); }
	}

	private void ComboLanguage_SelectionChanged(object sender, SelectionChangedEventArgs e)
	{
		if (_isLoading || ComboLanguage == null) return;
		try
		{
			if (ComboLanguage.SelectedItem is not ComboBoxItem item) return;
			string key = item.Tag as string ?? "";
			if (string.IsNullOrEmpty(key) || string.Equals(key, LocalizationService.CurrentKey, StringComparison.Ordinal)) return;
			// 3.79.0-Snapshot-10：切换语言时先覆盖灰色遮罩，渐入后应用语言，再渐出。
			if (Window.GetWindow(this) is MainWindow main)
				main.ShowLanguageSwitchOverlay(() => ApplyLanguageSelection(key));
			else
				ApplyLanguageSelection(key);
		}
		catch (Exception ex) { RuntimeLog.Error(ex, "切换语言失败"); }
	}

	/// <summary>3.80：帮助页 AI 提示只在使用内置语言时显示；用户导入的语言（含与内置同 key 的副本）不显示。</summary>
	private void UpdateHelpAiNoticeVisibility()
	{
		if (HelpAiNotice == null) return;
		var current = LocalizationService.CurrentLanguage;
		bool builtIn = current != null && current.IsBuiltIn && current.IsEmbedded;
		HelpAiNotice.Visibility = builtIn ? Visibility.Visible : Visibility.Collapsed;
	}

	private void ApplyLanguageSelection(string key)
	{
		try
		{
			LocalizationService.SetLanguage(key);
			if (!string.Equals(LocalizationService.CurrentKey, key, StringComparison.Ordinal))
			{
				// 3.79.1-Snapshot-3：目标语言文件暂时读不到时，SetLanguage 会回退中文。
				// 这里不能把回退结果写进设置——保持原来的界面语言，下拉框恢复，只提示用户。
				CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this),
					LocalizationService.Get("Options.Language.ErrorUnreadable"),
					LocalizationService.Get("Options.Language.ImportFailedTitle"),
					MessageBoxButton.OK, MessageBoxImage.Warning);
				LoadLanguageCombo();
				return;
			}
			var cur = LocalizationService.CurrentLanguage;
			App.LanguageName = cur?.Name ?? LocalizationService.DefaultName;
			App.LanguageRegion = cur?.Region ?? LocalizationService.DefaultRegion;
			App.SaveSettings();
			UpdateHelpAiNoticeVisibility();
			string display = LocalizationService.DisplayNameOf(LocalizationService.CurrentKey);
			ToastNotification.ShowSuccess(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Format("Options.Language.Applied", display));
			LoadLanguageCombo();
		}
		catch (Exception ex) { RuntimeLog.Error(ex, "切换语言失败"); }
	}

	/// <summary>3.79.0-Snapshot-7：把用户选择的 .lang 文件导入资源目录（同语言已存在时询问替换，替换直接删除旧文件）。</summary>
	private void BtnAddLanguage_Click(object sender, RoutedEventArgs e)
	{
		try
		{
			var dlg = new OpenFileDialog
			{
				Title = LocalizationService.Get("Options.Language.ImportTitle"),
				Filter = LocalizationService.SafeFilter(LocalizationService.Get("Options.Language.ImportFilter") + "|*.lang|" + LocalizationService.Get("Options.Language.ImportFilterAll") + "|*.*"),
				Multiselect = false
			};
			if (dlg.ShowDialog() != true) return;

			string fileName = Path.GetFileName(dlg.FileName);
			string? err = LocalizationService.AddLanguageFile(dlg.FileName, overwrite: false);
			if (err == null)
			{
				LoadLanguageCombo();
				ToastNotification.ShowSuccess(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Format("Options.Language.ImportedFormat", fileName));
				return;
			}

			if (err == "exists")
			{
				string display = fileName;
				var probe = new Dictionary<string, string>(StringComparer.Ordinal);
				if (LocalizationService.ReadLanguageFile(dlg.FileName, probe, out var srcInfo)) display = srcInfo.DisplayName;
				var res = CustomMessageBox.Show(Window.GetWindow(this),
					LocalizationService.Format("Options.Language.ConflictConfirmFormat", display),
					LocalizationService.Get("Options.Language.ExistsTitle"), MessageBoxButton.YesNo, MessageBoxImage.Question);
				if (res != MessageBoxResult.Yes) return;
				err = LocalizationService.AddLanguageFile(dlg.FileName, overwrite: true);
				if (err == null)
				{
					LoadLanguageCombo();
					ToastNotification.ShowSuccess(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Format("Options.Language.ImportedFormat", fileName));
					return;
				}
			}

			CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Format("Options.Language.ImportFailedFormat", err),
				LocalizationService.Get("Options.Language.ImportFailedTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
		}
		catch (Exception ex)
		{
			RuntimeLog.Error(ex, "导入语言文件失败");
			CustomMessageBox.Show(Window.GetWindow(this), LocalizationService.Format("Options.Language.ImportFailedFormat", ex.Message),
				LocalizationService.Get("Options.Language.ImportFailedTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
		}
	}

	private void RefreshHideOptionsUI()
	{
		bool isLoading = _isLoading;
		_isLoading = true;
		try
		{
			ChkHideProbability.IsChecked = App.HideProbabilityOption;
			ChkHideAdvanced.IsChecked = App.HideAdvancedGacha;
			ChkHideEditPool.IsChecked = App.HideEditPool;
			ChkHideOptionSection.IsChecked = App.HideOptionSection;
			if (ChkHideGachaReport != null)
			{
				ChkHideGachaReport.IsChecked = App.HideGachaReport;
			}
			if (ChkHideExperimental != null)
			{
				ChkHideExperimental.IsChecked = App.HideExperimental;
			}
			ChkHideAdvanced.IsEnabled = !App.HideProbabilityOption;
			// 3.67：隐藏「功能隐藏」本身时，整张卡片一起收起，不能只收内容（会残留一条卡片白边）
			if (CardHideSection != null)
			{
				CardHideSection.Visibility = App.IsOptionSectionVisible ? Visibility.Visible : Visibility.Collapsed;
			}
			if (PanelHideSection != null)
			{
				PanelHideSection.Visibility = Visibility.Visible;
			}
			// 3.77.0-snapshot-21：隐藏「实验性功能」时整张卡片一起收起
			if (CardExperimental != null)
			{
				CardExperimental.Visibility = App.IsExperimentalVisible ? Visibility.Visible : Visibility.Collapsed;
			}
			UpdateEditPoolButtonVisibility();
			UpdateHelpVisibility();
		}
		finally
		{
			_isLoading = isLoading;
		}
	}

	private void UpdateHelpVisibility()
	{
		try
		{
			// 3.70：隐藏章节时连外层卡片一起收起，否则卡片内边距会留下一条空白条
			if (CardHelpAdvanced != null)
			{
				CardHelpAdvanced.Visibility = App.IsAdvancedVisible ? Visibility.Visible : Visibility.Collapsed;
			}
			if (CardHelpHide != null)
			{
				CardHelpHide.Visibility = App.IsOptionSectionVisible ? Visibility.Visible : Visibility.Collapsed;
			}
			if (HelpPoolEdit != null)
			{
				HelpPoolEdit.Visibility = App.IsEditPoolVisible ? Visibility.Visible : Visibility.Collapsed;
			}
			if (HelpProbabilityDraw != null)
			{
				HelpProbabilityDraw.Visibility = App.IsProbabilityVisible ? Visibility.Visible : Visibility.Collapsed;
			}
			if (CardHelpReport != null)
			{
				CardHelpReport.Visibility = App.IsGachaReportVisible ? Visibility.Visible : Visibility.Collapsed;
			}
			if (HelpReportAdvanced != null)
			{
				HelpReportAdvanced.Visibility = App.IsAdvancedVisible ? Visibility.Visible : Visibility.Collapsed;
			}
			// 3.77.0-snapshot-21：实验性功能说明跟随隐藏开关
			if (HelpExperimental != null)
			{
				HelpExperimental.Visibility = App.IsExperimentalVisible ? Visibility.Visible : Visibility.Collapsed;
			}

			// 功能隐藏时，「快速导航」里对应的按钮也一起收起
			SetHelpTocButtonVisible("SecReport", App.IsGachaReportVisible);
			SetHelpTocButtonVisible("SecAdvanced", App.IsAdvancedVisible);
			SetHelpTocButtonVisible("HelpProbabilityDraw", App.IsProbabilityVisible);
			SetHelpTocButtonVisible("HelpPoolEdit", App.IsEditPoolVisible);
			SetHelpTocButtonVisible("SecHide", App.IsOptionSectionVisible);
		}
		catch
		{
		}
	}

	/// <summary>「快速导航」里 Tag 对应的按钮跟随所属章节一起显示 / 隐藏。</summary>
	private void SetHelpTocButtonVisible(string tag, bool visible)
	{
		try
		{
			if (HelpToc == null)
			{
				return;
			}
			foreach (var child in HelpToc.Children)
			{
				if (!(child is Button button))
				{
					continue;
				}
				if ((button.Tag as string) != tag)
				{
					continue;
				}
				button.Visibility = (visible ? Visibility.Visible : Visibility.Collapsed);
			}
		}
		catch
		{
		}
	}

	private void UpdateEditPoolButtonVisibility()
	{
		try
		{
			if (BtnModifyPool != null)
			{
				BtnModifyPool.Visibility = ((!App.IsEditPoolVisible) ? Visibility.Collapsed : Visibility.Visible);
			}
		}
		catch
		{
		}
	}

	public void PlayEnterAnimation(Action onComplete)
	{
		try
		{
			NavPanelTransform.BeginAnimation(TranslateTransform.XProperty, null);
			NavPanel.BeginAnimation(UIElement.OpacityProperty, null);
			ContentPanelTransform.BeginAnimation(TranslateTransform.YProperty, null);
			ContentPanel.BeginAnimation(UIElement.OpacityProperty, null);
			// 3.42：进入时把右侧内容的缩放复位（返回主界面时它是缩小淡出的）
			ContentPanelScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
			ContentPanelScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
			ContentPanelScale.ScaleX = 1.0;
			ContentPanelScale.ScaleY = 1.0;
			if (App.IsAnimationDisabled)
			{
				NavPanelTransform.X = 0.0;
				NavPanel.Opacity = 1.0;
				ContentPanelTransform.Y = 0.0;
				ContentPanel.Opacity = 1.0;
				onComplete?.Invoke();
				return;
			}
			NavPanelTransform.X = -150.0;
			NavPanel.Opacity = 0.0;
			ContentPanelTransform.Y = 60.0;
			ContentPanel.Opacity = 0.0;
			CubicEase easingFunction = new CubicEase
			{
				EasingMode = EasingMode.EaseOut
			};
			DoubleAnimation doubleAnimation = new DoubleAnimation(-150.0, 0.0, NavEnterDuration)
			{
				EasingFunction = easingFunction
			};
			DoubleAnimation doubleAnimation2 = new DoubleAnimation(0.0, 1.0, NavEnterDuration)
			{
				EasingFunction = easingFunction
			};
			DoubleAnimation doubleAnimation3 = new DoubleAnimation(60.0, 0.0, NavEnterDuration)
			{
				EasingFunction = easingFunction
			};
			DoubleAnimation doubleAnimation4 = new DoubleAnimation(0.0, 1.0, NavEnterDuration)
			{
				EasingFunction = easingFunction
			};
			int completed = 0;
			Action checkDone = () =>
			{
				if (++completed >= 4)
				{
					onComplete?.Invoke();
				}
			};
			doubleAnimation.Completed += (object? s, EventArgs e) =>
			{
				checkDone();
			};
			doubleAnimation2.Completed += (object? s, EventArgs e) =>
			{
				checkDone();
			};
			doubleAnimation3.Completed += (object? s, EventArgs e) =>
			{
				checkDone();
			};
			doubleAnimation4.Completed += (object? s, EventArgs e) =>
			{
				checkDone();
			};
			NavPanelTransform.BeginAnimation(TranslateTransform.XProperty, doubleAnimation);
			NavPanel.BeginAnimation(UIElement.OpacityProperty, doubleAnimation2);
			ContentPanelTransform.BeginAnimation(TranslateTransform.YProperty, doubleAnimation3);
			ContentPanel.BeginAnimation(UIElement.OpacityProperty, doubleAnimation4);
		}
		catch
		{
			onComplete?.Invoke();
		}
	}

	public void PlayExitAnimation(Action onComplete)
	{
		try
		{
			if (App.IsAnimationDisabled)
			{
				NavPanelTransform.BeginAnimation(TranslateTransform.XProperty, null);
				NavPanel.BeginAnimation(UIElement.OpacityProperty, null);
				ContentPanelScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
				ContentPanelScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
				ContentPanel.BeginAnimation(UIElement.OpacityProperty, null);
				NavPanelTransform.X = -150.0;
				NavPanel.Opacity = 0.0;
				ContentPanelScale.ScaleX = 1.0;
				ContentPanelScale.ScaleY = 1.0;
				ContentPanel.Opacity = 0.0;
				onComplete?.Invoke();
				return;
			}
			CubicEase easingFunction = new CubicEase
			{
				EasingMode = EasingMode.EaseIn
			};
			double x = NavPanelTransform.X;
			double opacity = NavPanel.Opacity;
			// 3.42：右侧内容改为缩小淡出（原来是与导航栏一起往下挪）
			double scale = ContentPanelScale.ScaleX <= 0.01 ? 1.0 : ContentPanelScale.ScaleX;
			double opacity2 = ContentPanel.Opacity;
			DoubleAnimation doubleAnimation = new DoubleAnimation(x, -150.0, NavExitDuration)
			{
				EasingFunction = easingFunction
			};
			DoubleAnimation doubleAnimation2 = new DoubleAnimation(opacity, 0.0, NavExitDuration)
			{
				EasingFunction = easingFunction
			};
			DoubleAnimation doubleAnimation3 = new DoubleAnimation(scale, 0.92, NavExitDuration)
			{
				EasingFunction = easingFunction
			};
			DoubleAnimation doubleAnimation4 = new DoubleAnimation(opacity2, 0.0, NavExitDuration)
			{
				EasingFunction = easingFunction
			};
			int completed = 0;
			Action checkDone = () =>
			{
				if (++completed >= 5)
				{
					try
					{
						NavPanelTransform.BeginAnimation(TranslateTransform.XProperty, null);
						NavPanel.BeginAnimation(UIElement.OpacityProperty, null);
						ContentPanelScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
						ContentPanelScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
						ContentPanel.BeginAnimation(UIElement.OpacityProperty, null);
						NavPanelTransform.X = -150.0;
						NavPanel.Opacity = 0.0;
						ContentPanelScale.ScaleX = 1.0;
						ContentPanelScale.ScaleY = 1.0;
						ContentPanel.Opacity = 0.0;
					}
					catch
					{
					}
					onComplete?.Invoke();
				}
			};
			doubleAnimation.Completed += (object? s, EventArgs e) =>
			{
				checkDone();
			};
			doubleAnimation2.Completed += (object? s, EventArgs e) =>
			{
				checkDone();
			};
			doubleAnimation3.Completed += (object? s, EventArgs e) =>
			{
				checkDone();
			};
			doubleAnimation4.Completed += (object? s, EventArgs e) =>
			{
				checkDone();
			};
			NavPanelTransform.BeginAnimation(TranslateTransform.XProperty, doubleAnimation);
			NavPanel.BeginAnimation(UIElement.OpacityProperty, doubleAnimation2);
			ContentPanelScale.BeginAnimation(ScaleTransform.ScaleXProperty, doubleAnimation3);
			ContentPanelScale.BeginAnimation(ScaleTransform.ScaleYProperty, doubleAnimation3);
			ContentPanel.BeginAnimation(UIElement.OpacityProperty, doubleAnimation4);
		}
		catch
		{
			onComplete?.Invoke();
		}
	}

	public void PlayEnterAsReverseAnimation(Action onComplete)
	{
		PlayEnterAnimation(onComplete);
	}

	private void Nav_Checked(object sender, RoutedEventArgs e)
	{
		if (_isLoading || !(sender is RadioButton { Tag: var tag }) || !int.TryParse(tag?.ToString(), out var result) || result == _currentNavIndex)
		{
			return;
		}
		UIElement navPanel = GetNavPanel(_currentNavIndex);
		UIElement navPanel2 = GetNavPanel(result);
		for (int i = 0; i < 5; i++)
		{
			if (i != _currentNavIndex && i != result)
			{
				UIElement navPanel3 = GetNavPanel(i);
				if (navPanel3 != null)
				{
					EnsurePanelTransform(navPanel3);
					TranslateTransform translateTransform = (TranslateTransform)navPanel3.RenderTransform;
					translateTransform.BeginAnimation(TranslateTransform.YProperty, null);
					navPanel3.BeginAnimation(UIElement.OpacityProperty, null);
					translateTransform.Y = 0.0;
					navPanel3.Opacity = 1.0;
					navPanel3.Visibility = Visibility.Collapsed;
				}
			}
		}
		PlayTabSwitchAnimation(_currentNavIndex, result, navPanel, navPanel2);
		BindEdgeScrollBarFor(result);
		if (result == 1)
		{
			try
			{
				if (VidCover.Source != null && VidCover.Visibility == Visibility.Visible)
				{
					VidCover.Position = TimeSpan.Zero;
					VidCover.Play();
				}
			}
			catch
			{
			}
			try
			{
				if (!string.IsNullOrEmpty(_currentGifPath) && File.Exists(_currentGifPath) && ImgCover.Visibility == Visibility.Visible)
				{
					StartGifPlayback(_currentGifPath);
				}
			}
			catch
			{
			}
			ComboPools_SelectionChanged(null, null);
		}
		else
		{
			StopGifPlayback();
			try
			{
				VidCover.Stop();
			}
			catch
			{
			}
		}
		if (result == 0)
		{
			bool isLoading = _isLoading;
			_isLoading = true;
			RefreshNowPlayingUI();
			_isLoading = isLoading;
		}
		if (result == 2)
		{
			RefreshHideOptionsUI();
		}
		if (result == 3)
		{
			UpdateHelpVisibility();
		}
		_currentNavIndex = result;
	}

	private void BindEdgeScrollBar(ScrollViewer target)
	{
		try
		{
			if (EdgeScrollBar == null)
			{
				return;
			}
			if (_edgeTarget != target)
			{
				if (_edgeTarget != null)
				{
					_edgeTarget.ScrollChanged -= EdgeTarget_ScrollChanged;
					_edgeTarget.SizeChanged -= EdgeTarget_SizeChanged;
				}
				_edgeTarget = target;
				if (_edgeTarget != null)
				{
					_edgeTarget.ScrollChanged += EdgeTarget_ScrollChanged;
					_edgeTarget.SizeChanged += EdgeTarget_SizeChanged;
					// 切到新页面时，边缘滚动条往往仍带着上一页的值；先静默同步为新页面的位置，
					// 否则旧值在新页面 Maximum 下被钳制会触发 ValueChanged，把新页面滚到中间。
					_syncingEdgeScrollBar = true;
					try
					{
						EdgeScrollBar.Maximum = Math.Max(0.0, _edgeTarget.ExtentHeight - _edgeTarget.ViewportHeight);
						EdgeScrollBar.Value = _edgeTarget.VerticalOffset;
					}
					finally
					{
						_syncingEdgeScrollBar = false;
					}
				}
			}
			UpdateEdgeScrollBar();
		}
		catch
		{
		}
	}

	private void EdgeTarget_ScrollChanged(object sender, ScrollChangedEventArgs e)
	{
		UpdateEdgeScrollBar();
	}

	private void EdgeTarget_SizeChanged(object sender, SizeChangedEventArgs e)
	{
		UpdateEdgeScrollBar();
	}

	private void UpdateEdgeScrollBar()
	{
		try
		{
			if (EdgeScrollBar == null)
			{
				return;
			}
			if (_edgeTarget == null)
			{
				EdgeScrollBar.Visibility = Visibility.Collapsed;
				return;
			}
			double num = Math.Max(0.0, _edgeTarget.ExtentHeight - _edgeTarget.ViewportHeight);
			_syncingEdgeScrollBar = true;
			try
			{
				EdgeScrollBar.Maximum = num;
				EdgeScrollBar.ViewportSize = Math.Max(1.0, _edgeTarget.ViewportHeight);
				EdgeScrollBar.LargeChange = Math.Max(1.0, _edgeTarget.ViewportHeight);
				EdgeScrollBar.SmallChange = 48.0;
				if (Math.Abs(EdgeScrollBar.Value - _edgeTarget.VerticalOffset) > 0.5)
				{
					EdgeScrollBar.Value = _edgeTarget.VerticalOffset;
				}
				EdgeScrollBar.Visibility = ((!(num > 1.0)) ? Visibility.Collapsed : Visibility.Visible);
			}
			finally
			{
				_syncingEdgeScrollBar = false;
			}
		}
		catch
		{
		}
	}

	private void EdgeScrollBar_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
	{
		if (_syncingEdgeScrollBar)
		{
			return;
		}
		try
		{
			if (_edgeTarget != null && Math.Abs(_edgeTarget.VerticalOffset - EdgeScrollBar.Value) > 0.5)
			{
				_edgeTarget.ScrollToVerticalOffset(EdgeScrollBar.Value);
			}
		}
		catch
		{
		}
	}

	private void BindEdgeScrollBarFor(int navIndex)
	{
		ScrollViewer target = navIndex == 3 ? HelpScroll : GetNavPanel(navIndex) as ScrollViewer;
		BindEdgeScrollBar(target);
	}

	private UIElement GetNavPanel(int index)
	{
		return index switch
		{
			0 => (UIElement)PanelNormal, 
			1 => PanelPool, 
			2 => PanelSystem, 
			3 => PanelHelp, 
			4 => PanelAbout, 
			_ => null, 
		};
	}

	private static void EnsurePanelTransform(UIElement panel)
	{
		if (panel != null && !(panel.RenderTransform is TranslateTransform))
		{
			panel.RenderTransform = new TranslateTransform();
		}
	}

	private void PlayTabSwitchAnimation(int oldIndex, int newIndex, UIElement oldPanel, UIElement newPanel)
	{
		UpdateNavHighlightHeight(newIndex);
		double oldY = GetNavOffset(oldIndex);
		double newY = GetNavOffset(newIndex);
		if (App.IsAnimationDisabled)
		{
			if (oldPanel != null)
			{
				oldPanel.Visibility = Visibility.Collapsed;
			}
			if (newPanel != null)
			{
				newPanel.Visibility = Visibility.Visible;
			}
			NavFillTransform.BeginAnimation(TranslateTransform.XProperty, null);
			NavFillTransform.BeginAnimation(TranslateTransform.YProperty, null);
			NavFill.BeginAnimation(UIElement.OpacityProperty, null);
			NavIndicatorTransform.BeginAnimation(TranslateTransform.YProperty, null);
			NavFillTransform.X = 0.0;
			NavFillTransform.Y = newY;
			NavFill.Opacity = 1.0;
			NavIndicatorTransform.Y = newY;
			int[] array = new int[5] { 0, 1, 2, 3, 4 };
			foreach (int index in array)
			{
				UIElement navPanel = GetNavPanel(index);
				if (navPanel != null)
				{
					EnsurePanelTransform(navPanel);
					TranslateTransform translateTransform = (TranslateTransform)navPanel.RenderTransform;
					translateTransform.BeginAnimation(TranslateTransform.YProperty, null);
					navPanel.BeginAnimation(UIElement.OpacityProperty, null);
					translateTransform.Y = 0.0;
					navPanel.Opacity = 1.0;
				}
			}
			return;
		}
		CubicEase easeOut = new CubicEase
		{
			EasingMode = EasingMode.EaseOut
		};
		CubicEase easingFunction = new CubicEase
		{
			EasingMode = EasingMode.EaseIn
		};
		NavFillTransform.BeginAnimation(TranslateTransform.XProperty, null);
		NavFillTransform.BeginAnimation(TranslateTransform.YProperty, null);
		NavFill.BeginAnimation(UIElement.OpacityProperty, null);
		NavIndicatorTransform.BeginAnimation(TranslateTransform.YProperty, null);
		NavFillTransform.X = 0.0;
		NavFillTransform.Y = oldY;
		NavFill.Opacity = 1.0;
		NavIndicatorTransform.Y = oldY;
		if (oldPanel != null)
		{
			EnsurePanelTransform(oldPanel);
			TranslateTransform t = (TranslateTransform)oldPanel.RenderTransform;
			t.BeginAnimation(TranslateTransform.YProperty, null);
			oldPanel.BeginAnimation(UIElement.OpacityProperty, null);
			t.Y = 0.0;
			oldPanel.Opacity = 1.0;
			DoubleAnimation animation = new DoubleAnimation
			{
				From = 0.0,
				To = 40.0,
				Duration = TimeSpan.FromMilliseconds(140L),
				EasingFunction = easingFunction
			};
			DoubleAnimation doubleAnimation = new DoubleAnimation
			{
				From = 1.0,
				To = 0.0,
				Duration = TimeSpan.FromMilliseconds(140L),
				EasingFunction = easingFunction
			};
			doubleAnimation.Completed += (object? s, EventArgs e) =>
			{
				try
				{
					oldPanel.Visibility = Visibility.Collapsed;
					t.Y = 0.0;
					oldPanel.Opacity = 1.0;
				}
				catch
				{
				}
			};
			t.BeginAnimation(TranslateTransform.YProperty, animation);
			oldPanel.BeginAnimation(UIElement.OpacityProperty, doubleAnimation);
		}
		DoubleAnimation animation2 = new DoubleAnimation
		{
			From = 0.0,
			To = -100.0,
			Duration = TimeSpan.FromMilliseconds(100L),
			EasingFunction = easingFunction
		};
		DoubleAnimation doubleAnimation2 = new DoubleAnimation
		{
			From = 1.0,
			To = 0.0,
			Duration = TimeSpan.FromMilliseconds(100L),
			EasingFunction = easingFunction
		};
		doubleAnimation2.Completed += (object? s, EventArgs e) =>
		{
			try
			{
				NavFillTransform.BeginAnimation(TranslateTransform.XProperty, null);
				NavFill.BeginAnimation(UIElement.OpacityProperty, null);
				NavFillTransform.X = -100.0;
				NavFillTransform.Y = oldY;
				NavFill.Opacity = 0.0;
			}
			catch
			{
			}
			DoubleAnimation doubleAnimation3 = new DoubleAnimation
			{
				From = oldY,
				To = newY,
				Duration = TimeSpan.FromMilliseconds(180L),
				EasingFunction = easeOut
			};
			doubleAnimation3.Completed += (object? obj3, EventArgs e2) =>
			{
				try
				{
					NavIndicatorTransform.BeginAnimation(TranslateTransform.YProperty, null);
					NavIndicatorTransform.Y = newY;
					NavFillTransform.BeginAnimation(TranslateTransform.XProperty, null);
					NavFill.BeginAnimation(UIElement.OpacityProperty, null);
					NavFillTransform.Y = newY;
					NavFillTransform.X = -100.0;
					NavFill.Opacity = 0.0;
				}
				catch
				{
				}
				DoubleAnimation animation3 = new DoubleAnimation
				{
					From = -100.0,
					To = 0.0,
					Duration = TimeSpan.FromMilliseconds(140L),
					EasingFunction = easeOut
				};
				DoubleAnimation animation4 = new DoubleAnimation
				{
					From = 0.0,
					To = 1.0,
					Duration = TimeSpan.FromMilliseconds(140L),
					EasingFunction = easeOut
				};
				NavFillTransform.BeginAnimation(TranslateTransform.XProperty, animation3);
				NavFill.BeginAnimation(UIElement.OpacityProperty, animation4);
				if (newPanel != null)
				{
					EnsurePanelTransform(newPanel);
					TranslateTransform translateTransform2 = (TranslateTransform)newPanel.RenderTransform;
					translateTransform2.BeginAnimation(TranslateTransform.YProperty, null);
					newPanel.BeginAnimation(UIElement.OpacityProperty, null);
					newPanel.Visibility = Visibility.Visible;
					newPanel.Opacity = 0.0;
					translateTransform2.Y = 40.0;
					DoubleAnimation animation5 = new DoubleAnimation
					{
						From = 40.0,
						To = 0.0,
						Duration = TimeSpan.FromMilliseconds(220L),
						EasingFunction = easeOut
					};
					DoubleAnimation animation6 = new DoubleAnimation
					{
						From = 0.0,
						To = 1.0,
						Duration = TimeSpan.FromMilliseconds(220L),
						EasingFunction = easeOut
					};
					translateTransform2.BeginAnimation(TranslateTransform.YProperty, animation5);
					newPanel.BeginAnimation(UIElement.OpacityProperty, animation6);
				}
			};
			NavIndicatorTransform.BeginAnimation(TranslateTransform.YProperty, doubleAnimation3);
		};
		NavFillTransform.BeginAnimation(TranslateTransform.XProperty, animation2);
		NavFill.BeginAnimation(UIElement.OpacityProperty, doubleAnimation2);
	}

	private void UC_PreviewKeyDown(object sender, KeyEventArgs e)
	{
		//IL_0011: Unknown result type (might be due to invalid IL or missing references)
		//IL_0022: Unknown result type (might be due to invalid IL or missing references)
		//IL_006f: Unknown result type (might be due to invalid IL or missing references)
		//IL_007b: Unknown result type (might be due to invalid IL or missing references)
		if (!IsAboutVisible)
		{
			return;
		}
		if (e.Key == _cheatCode[_cheatIndex])
		{
			_cheatIndex++;
			if (_cheatIndex == _cheatCode.Count)
			{
				_cheatIndex = 0;
				TriggerEasterEggExternal();
			}
		}
		else
		{
			_cheatIndex = 0;
			if (e.Key == _cheatCode[0])
			{
				_cheatIndex = 1;
			}
		}
	}

	public void TriggerEasterEggExternal()
	{
		TriggerEasterEgg();
	}

	private void TriggerEasterEgg()
	{
		try
		{
			Process.Start(new ProcessStartInfo
			{
				FileName = "https://www.bilibili.com/video/BV1mj3t6sERy",
				UseShellExecute = true
			});
			Window window = Window.GetWindow((DependencyObject)(object)this);
			if (window != null)
			{
				window.WindowState = WindowState.Minimized;
			}
			MessageBus.Publish(new AppMessages.NavigateTo("Main"));
		}
		catch (Exception ex)
		{
			CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Format("Options.System.FoolFailedFormat", ex.Message), LocalizationService.Get("Options.System.FoolTitle"));
		}
	}

	private void AboutIcon_Click(object sender, MouseButtonEventArgs e)
	{
		try
		{
			Process.Start(new ProcessStartInfo
			{
				FileName = "https://www.bilibili.com/video/BV1RVG766Ecx",
				UseShellExecute = true
			});
			Window window = Window.GetWindow((DependencyObject)(object)this);
			if (window != null)
			{
				window.WindowState = WindowState.Minimized;
			}
			MessageBus.Publish(new AppMessages.NavigateTo("Main"));
		}
		catch (Exception ex)
		{
			CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Format("Options.Common.OpenLinkFailedFormat", ex.Message), LocalizationService.Get("Main.Common.Error"), MessageBoxButton.OK, MessageBoxImage.Hand);
		}
	}

	private void CopyMail_Click(object sender, RoutedEventArgs e)
	{
		CopyMailAddress();
	}

	private void CopyMailAddress()
	{
		if (TrySetClipboardText("ssssssss888777@163.com"))
		{
			ToastNotification.ShowSuccess(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Get("Options.PoolPage.Copied"));
		}
		else
		{
			CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Get("Options.PoolPage.CopyFailedClipboard"), LocalizationService.Get("Main.Common.Error"), MessageBoxButton.OK, MessageBoxImage.Hand);
		}
	}

	private static bool TrySetClipboardText(string text)
	{
		for (int i = 0; i < 5; i++)
		{
			try
			{
				Clipboard.SetDataObject(text, copy: true);
				return true;
			}
			catch
			{
				Thread.Sleep(50);
			}
		}
		return false;
	}

	private void ChkHideProbability_Click(object sender, RoutedEventArgs e)
	{
		if (!_isLoading)
		{
			App.HideProbabilityOption = ChkHideProbability.IsChecked == true;
			if (App.HideProbabilityOption)
			{
				_isLoading = true;
				// 3.75.1：联动开关也要有动画，不能瞬间跳过去
				ChkHideAdvanced.SetCheckedAnimated(true);
				_isLoading = false;
				App.HideAdvancedGacha = true;
			}
			App.SaveSettings();
			RefreshHideOptionsUI();
			MessageBus.Publish(new AppMessages.UiOptionsChanged());
		}
	}

	private void ChkHideAdvanced_Click(object sender, RoutedEventArgs e)
	{
		if (!_isLoading)
		{
			if (App.HideProbabilityOption)
			{
				_isLoading = true;
				ChkHideAdvanced.SetCheckedAnimated(true);
				_isLoading = false;
				App.HideAdvancedGacha = true;
			}
			else
			{
				App.HideAdvancedGacha = ChkHideAdvanced.IsChecked == true;
				App.SaveSettings();
				RefreshHideOptionsUI();
				MessageBus.Publish(new AppMessages.UiOptionsChanged());
			}
		}
	}

	private void ChkHideEditPool_Click(object sender, RoutedEventArgs e)
	{
		if (!_isLoading)
		{
			App.HideEditPool = ChkHideEditPool.IsChecked == true;
			App.SaveSettings();
			RefreshHideOptionsUI();
			MessageBus.Publish(new AppMessages.UiOptionsChanged());
		}
	}

	private void ChkHideGachaReport_Click(object sender, RoutedEventArgs e)
	{
		if (_isLoading)
		{
			return;
		}
		App.HideGachaReport = ChkHideGachaReport.IsChecked == true;
		try
		{
			App.SaveSettings();
		}
		catch
		{
		}
		try
		{
			MessageBus.Publish(new AppMessages.UiOptionsChanged());
		}
		catch
		{
		}
	}

	private void ChkHideOptionSection_Click(object sender, RoutedEventArgs e)
	{
		if (_isLoading)
		{
			return;
		}
		bool valueOrDefault = ChkHideOptionSection.IsChecked == true;
		if (valueOrDefault)
		{
			MessageBoxResult messageBoxResult = CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Get("Options.System.HideHideConfirm"), LocalizationService.Get("Options.System.HideHideConfirmTitle"), MessageBoxButton.YesNo, MessageBoxImage.Question, LocalizationService.Get("Options.Common.Hide"), LocalizationService.Get("Main.Common.Cancel"), "\ue73e");
			if (messageBoxResult != MessageBoxResult.Yes)
			{
				_isLoading = true;
				ChkHideOptionSection.IsChecked = false;
				_isLoading = false;
				return;
			}
		}
		App.HideOptionSection = valueOrDefault;
		App.SaveSettings();
		RefreshHideOptionsUI();
		MessageBus.Publish(new AppMessages.UiOptionsChanged());
	}

	/// <summary>3.77.0-snapshot-21：隐藏「实验性功能」卡片，帮助页里的实验性功能说明一起收起。</summary>
	private void ChkHideExperimental_Click(object sender, RoutedEventArgs e)
	{
		if (_isLoading) return;
		try
		{
			App.HideExperimental = ChkHideExperimental.IsChecked == true;
			App.SaveSettings();
			RefreshHideOptionsUI();
			MessageBus.Publish(new AppMessages.UiOptionsChanged());
		}
		catch { }
	}

	private void ChkMuteWhenUnfocused_Click(object sender, RoutedEventArgs e)
	{
		if (!_isLoading)
		{
			App.MuteWhenUnfocused = ChkMuteWhenUnfocused.IsChecked == true;
			App.SaveSettings();
			MessageBus.Publish(new AppMessages.MusicSettingsChanged());
		}
	}

	/// <summary>卡池封面视频带声音时，是否自动静音背景音乐。</summary>
	private void ChkMuteOnPoolVideoAudio_Click(object sender, RoutedEventArgs e)
	{
		if (_isLoading) return;
		try
		{
			App.MuteMusicOnCoverAudio = ChkMuteOnPoolVideoAudio.IsChecked == true;
			App.SaveSettings();
			MessageBus.Publish(new AppMessages.PoolAudioSettingsChanged());
		}
		catch { }
	}

	/// <summary>3.76：是否播放封面视频自带的音频（默认关闭，只有实验性功能开启后才可用）。</summary>
	private void ChkCoverVideoAudio_Click(object sender, RoutedEventArgs e)
	{
		if (_isLoading) return;
		try
		{
			if (!App.ExperimentalCoverAudio)
			{
				// 未开启实验性功能：这一项不可用
				if (ChkCoverVideoAudio != null) ChkCoverVideoAudio.IsChecked = false;
				App.CoverVideoAudio = false;
				return;
			}

			App.CoverVideoAudio = ChkCoverVideoAudio.IsChecked == true;
			App.SaveSettings();
			UpdateMusicControlsEnabled();
			MessageBus.Publish(new AppMessages.PoolAudioSettingsChanged());
		}
		catch { }
	}

	/// <summary>3.76.10：实验性功能「启用封面为视频的自带音频」——开启前先警告。</summary>
	private void ChkExperimentalCoverAudio_Click(object sender, RoutedEventArgs e)
	{
		if (_isLoading) return;
		try
		{
			bool want = ChkExperimentalCoverAudio.IsChecked == true;
			if (want && !App.ExperimentalCoverAudio)
			{
				var result = CustomMessageBox.Show(Window.GetWindow(this),
					LocalizationService.Get("Options.System.ExpVideoConfirm"),
					LocalizationService.Get("Options.System.ExpTitle"), MessageBoxButton.OKCancel, MessageBoxImage.Warning);
				if (result != MessageBoxResult.OK)
				{
					ChkExperimentalCoverAudio.IsChecked = false;
					return;
				}
			}

			App.ExperimentalCoverAudio = want;
			if (!want) App.CoverVideoAudio = false;
			if (ChkCoverVideoAudio != null) ChkCoverVideoAudio.IsChecked = App.CoverVideoAudio;
			UpdateCoverAudioRowsVisibility();
			App.SaveSettings();
			UpdateMusicControlsEnabled();
			MessageBus.Publish(new AppMessages.PoolAudioSettingsChanged());
		}
		catch { }
	}

	/// <summary>3.77.0-snapshot-19：实验性功能「无上限抽取次数」——开启前先警告（数字用英文逗号千分位）。</summary>
	private void ChkExperimentalUnlimitedDraw_Click(object sender, RoutedEventArgs e)
	{
		if (_isLoading) return;
		try
		{
			bool want = ChkExperimentalUnlimitedDraw.IsChecked == true;
			if (want && !App.UnlimitedDrawCount)
			{
				// 3.81.2-Snapshot-4：弹窗期间开关先保持关闭，用户确认后再打开
				ChkExperimentalUnlimitedDraw.IsChecked = false;
				var result = CustomMessageBox.Show(Window.GetWindow(this),
					LocalizationService.Get("Options.System.ExpUnlimitedConfirm"),
					LocalizationService.Get("Options.System.ExpTitle"), MessageBoxButton.OKCancel, MessageBoxImage.Warning);
				if (result != MessageBoxResult.OK)
					return;
				ChkExperimentalUnlimitedDraw.IsChecked = true;
			}

			App.UnlimitedDrawCount = want;
			App.SaveSettings();
		}
		catch { }
	}

	/// <summary>3.76.10：两个封面音频开关只在实验性功能开启时显示。</summary>
	private void UpdateCoverAudioRowsVisibility()
	{
		try
		{
			var vis = App.ExperimentalCoverAudio ? Visibility.Visible : Visibility.Collapsed;
			if (RowCoverVideoAudio != null) RowCoverVideoAudio.Visibility = vis;
			if (RowMuteOnPoolVideoAudio != null) RowMuteOnPoolVideoAudio.Visibility = vis;
		}
		catch { }
	}

	private void SaveMusicSettings()
	{
		if (!_isLoading)
		{
			// 3.82.0-Snapshot-9：曲目改由播放列表 / 更换音乐维护，这里只保存开关与音量
			App.IsMusicEnabled = ChkMusic.IsChecked == true;
			App.MusicVolume = SliderVolume.Value / 100.0;
			App.SoundEffectVolume = SliderSoundVolume.Value / 100.0;
			App.SaveSettings();
			MessageBus.Publish(new AppMessages.MusicSettingsChanged());
		}
	}

	private void LoadMusicSettingsUI()
	{
		RefreshNowPlayingUI();
		SliderVolume.Value = App.MusicVolume * 100.0;
		TxtVolumeValue.Text = (App.MusicVolume * 100.0).ToString("0");
		UpdateVolumeIcon();
		ChkMusic.IsChecked = App.IsMusicEnabled;
		if (ChkMuteWhenUnfocused != null)
		{
			ChkMuteWhenUnfocused.IsChecked = App.MuteWhenUnfocused;
		}
		if (ChkMuteOnPoolVideoAudio != null)
		{
			ChkMuteOnPoolVideoAudio.IsChecked = App.MuteMusicOnCoverAudio;
		}
		if (ChkCoverVideoAudio != null)
		{
			ChkCoverVideoAudio.IsChecked = App.CoverVideoAudio;
		}
		if (ChkExperimentalCoverAudio != null)
		{
			ChkExperimentalCoverAudio.IsChecked = App.ExperimentalCoverAudio;
		}
		if (ChkExperimentalUnlimitedDraw != null)
		{
			ChkExperimentalUnlimitedDraw.IsChecked = App.UnlimitedDrawCount;
		}
		UpdateCoverAudioRowsVisibility();
		SliderSoundVolume.Value = App.SoundEffectVolume * 100.0;
		if (ChkSoundEffect != null)
		{
			ChkSoundEffect.IsChecked = !App.IsSoundEffectMuted;
		}
		if (TxtSoundVolumeValue != null)
		{
			TxtSoundVolumeValue.Text = (App.SoundEffectVolume * 100.0).ToString("0");
		}
		UpdateSoundVolumeIcon();
		UpdateMusicControlsEnabled();
	}

	private void UpdateVolumeIcon()
	{
		if (TxtMuteIcon != null)
		{
			double value = SliderVolume.Value;
			if (App.IsMuted || value <= 0.0)
			{
				TxtMuteIcon.Text = "\ue74f";
			}
			else if (value <= 33.0)
			{
				TxtMuteIcon.Text = "\ue993";
			}
			else if (value <= 66.0)
			{
				TxtMuteIcon.Text = "\ue994";
			}
			else
			{
				TxtMuteIcon.Text = "\ue995";
			}
		}
	}

	private void UpdateSoundVolumeIcon()
	{
		if (TxtSoundIcon == null || SliderSoundVolume == null)
		{
			return;
		}
		if (App.IsSoundEffectMuted)
		{
			TxtSoundIcon.Text = "\ue74f";
			return;
		}
		double value = SliderSoundVolume.Value;
		if (value <= 0.0)
		{
			TxtSoundIcon.Text = "\ue74f";
		}
		else if (value <= 33.0)
		{
			TxtSoundIcon.Text = "\ue993";
		}
		else if (value <= 66.0)
		{
			TxtSoundIcon.Text = "\ue994";
		}
		else
		{
			TxtSoundIcon.Text = "\ue995";
		}
	}

	private bool ResourcesDirExists()
	{
		string resourcesDir = App.ResourcesDir;
		return !string.IsNullOrEmpty(resourcesDir) && Directory.Exists(resourcesDir);
	}

	/// <summary>3.82.0-Snapshot-9：刷新「正在播放」显示（内嵌标题优先，否则文件名）。</summary>
	private void RefreshNowPlayingUI()
	{
		try
		{
			string track = (App.LastMusicPath ?? "").Trim();
			string title = track.Length == 0
				? LocalizationService.Get("Options.Sound.NoTrack")
				: MusicLibrary.GetDisplayName(App.ResourcesDir, track);
			if (TxtNowPlaying != null)
			{
				TxtNowPlaying.Text = title;
				TxtNowPlaying.ToolTip = track.Length == 0
					? null
					: (string.Equals(title, track, StringComparison.OrdinalIgnoreCase) ? null : track);
			}
			if (ChkMusic != null)
			{
				bool isLoading = _isLoading;
				_isLoading = true;
				try
				{
					ChkMusic.IsChecked = App.IsMusicEnabled;
				}
				finally
				{
					_isLoading = isLoading;
				}
			}
			UpdateNowPlayingRowVisibility();
		}
		catch { }
	}

	/// <summary>
	/// 3.82.0-Snapshot-12：「正在播放」只在背景音乐开启且没有播放失败时显示。
	/// 背景音乐关闭（无论播放列表里有没有音乐）或本次运行播放失败过，整行收起。
	/// </summary>
	private void UpdateNowPlayingRowVisibility()
	{
		try
		{
			if (RowNowPlaying == null) return;
			bool show = App.IsMusicEnabled && !App.MusicPlaybackFailed;
			RowNowPlaying.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
		}
		catch { }
	}

	/// <summary>3.82.0-Snapshot-9：打开播放列表；未指定资源文件夹时提示先创建或指定。</summary>
	private void BtnOpenPlaylist_Click(object sender, RoutedEventArgs e)
	{
		if (!EnsureResourcesDirForMusic("Options.Sound.PlaylistNoResDirTitle")) return;

		try
		{
			var dialog = new PlaylistDialog { Owner = Window.GetWindow(this) };
			dialog.ShowDialog();
		}
		catch (Exception ex)
		{
			RuntimeLog.Error(ex, "打开播放列表失败");
			return;
		}

		RefreshNowPlayingUI();
		UpdateMusicControlsEnabled();
	}

	/// <summary>3.82.0-Snapshot-9：「正在播放」旁的「更换」：列出全部音乐供用户切换。</summary>
	private void BtnChangeMusic_Click(object sender, RoutedEventArgs e)
	{
		if (!EnsureResourcesDirForMusic("Options.Sound.SelectNoResDirTitle")) return;

		string selected = "";
		try
		{
			var dialog = new MusicSelectDialog { Owner = Window.GetWindow(this) };
			if (dialog.ShowDialog() == true) selected = dialog.SelectedPath;
		}
		catch (Exception ex)
		{
			RuntimeLog.Error(ex, "打开更换音乐窗口失败");
			return;
		}

		if (string.IsNullOrWhiteSpace(selected)) return;

		App.MusicPlaybackFailed = false;
		App.LastMusicPath = selected;
		App.IsMusicEnabled = true;
		App.SaveSettings();
		MessageBus.Publish(new AppMessages.MusicSettingsChanged());
		RefreshNowPlayingUI();
		UpdateMusicControlsEnabled();
	}

	/// <summary>未指定资源文件夹时统一提示用户先创建或指定。</summary>
	private bool EnsureResourcesDirForMusic(string titleKey)
	{
		if (MusicLibrary.HasResourcesDir()) return true;

		CustomMessageBox.Show(Window.GetWindow(this),
			LocalizationService.Get("Options.Sound.NoResDirPlaylistHint"),
			LocalizationService.Get(titleKey), MessageBoxButton.OK, MessageBoxImage.Information);
		return false;
	}

	private void ChkMusic_Click(object sender, RoutedEventArgs e)
	{
		// 3.77.0-snapshot-4：用户手动动过背景音乐开关，--mute 就不再接管配置
		App.MusicSettingsTouched = true;

		if (ChkMusic.IsChecked == true)
		{
			if (!MusicLibrary.HasResourcesDir())
			{
				CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this),
					LocalizationService.Get("Options.Sound.NoResDirPlaylistHint"), LocalizationService.Get("Main.Common.Hint"),
					MessageBoxButton.OK, MessageBoxImage.Information);
				ChkMusic.IsChecked = false;
				UpdateMusicControlsEnabled();
				return;
			}

			List<string> tracks = MusicLibrary.Enumerate(App.ResourcesDir);
			if (tracks.Count == 0)
			{
				CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Get("Options.Sound.NoAudio"), LocalizationService.Get("Main.Common.Hint"), MessageBoxButton.OK, MessageBoxImage.Exclamation);
				ChkMusic.IsChecked = false;
				UpdateMusicControlsEnabled();
				return;
			}

			bool exists = tracks.Any(x => string.Equals(x, App.LastMusicPath, StringComparison.OrdinalIgnoreCase));
			if (!exists) App.LastMusicPath = tracks[0];
			App.MusicPlaybackFailed = false;
		}
		SaveMusicSettings();
		UpdateMusicControlsEnabled();
		RefreshNowPlayingUI();
	}

	private void UpdateMusicControlsEnabled()
	{
		if (ChkMusic != null)
		{
			bool valueOrDefault = ChkMusic.IsChecked == true;
			if (SliderVolume != null)
			{
				SliderVolume.IsEnabled = valueOrDefault;
			}
			// 3.76：没有开启背景音乐时，「存在音频时静音背景音乐」无可调对象
			if (ChkMuteOnPoolVideoAudio != null)
			{
				ChkMuteOnPoolVideoAudio.IsEnabled = valueOrDefault;
				ChkMuteOnPoolVideoAudio.Opacity = valueOrDefault ? 1.0 : 0.45;
			}
			if (TxtMuteIcon != null)
			{
				TxtMuteIcon.Opacity = (valueOrDefault ? 1.0 : 0.45);
			}
			bool flag = !App.IsSoundEffectMuted;
			if (ChkSoundEffect != null)
			{
				bool isLoading = _isLoading;
				_isLoading = true;
				ChkSoundEffect.IsChecked = flag;
				_isLoading = isLoading;
			}
			if (SliderSoundVolume != null)
			{
				SliderSoundVolume.IsEnabled = flag;
			}
			if (TxtSoundIcon != null)
			{
				TxtSoundIcon.Opacity = (flag ? 1.0 : 0.45);
			}
		}
	}

	private void ChkSoundEffect_Click(object sender, RoutedEventArgs e)
	{
		if (_isLoading)
		{
			return;
		}
		App.IsSoundEffectMuted = ChkSoundEffect.IsChecked != true;
		UpdateSoundVolumeIcon();
		UpdateMusicControlsEnabled();
		try
		{
			App.SaveSettings();
		}
		catch
		{
		}
	}

	private void SliderVolume_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
	{
		if (TxtVolumeValue != null)
		{
			int num = (int)e.NewValue;
			TxtVolumeValue.Text = num.ToString();
			UpdateVolumeIcon();
			if (num > 0 && App.IsMuted)
			{
				App.IsMuted = false;
				UpdateVolumeIcon();
			}
			if (num == 0 && !App.IsMuted)
			{
				App.IsMuted = true;
				UpdateVolumeIcon();
			}
			SaveMusicSettings();
		}
	}

	private void SliderVolume_MouseWheel(object sender, MouseWheelEventArgs e)
	{
		if (!_isLoading)
		{
			double num = 5.0;
			double value = ((e.Delta > 0) ? Math.Min(SliderVolume.Maximum, SliderVolume.Value + num) : Math.Max(SliderVolume.Minimum, SliderVolume.Value - num));
			SliderVolume.Value = value;
			e.Handled = true;
		}
	}

	private void TxtMuteIcon_Click(object sender, MouseButtonEventArgs e)
	{
		if (ChkMusic == null || ChkMusic.IsChecked == true)
		{
			if (SliderVolume.Value <= 0.0 && !App.IsMuted)
			{
				SliderVolume.Value = 50.0;
			}
			App.IsMuted = !App.IsMuted;
			UpdateVolumeIcon();
			SaveMusicSettings();
		}
	}

	private void TxtSoundIcon_Click(object sender, MouseButtonEventArgs e)
	{
		if (ChkSoundEffect == null || ChkSoundEffect.IsChecked == true)
		{
			App.IsSoundEffectMuted = !App.IsSoundEffectMuted;
			UpdateSoundVolumeIcon();
			if (!_isLoading)
			{
				App.SaveSettings();
			}
		}
	}

	private void SliderSoundVolume_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
	{
		if (TxtSoundVolumeValue != null)
		{
			int num = (int)e.NewValue;
			TxtSoundVolumeValue.Text = num.ToString();
			App.SoundEffectVolume = (double)num / 100.0;
			if (num > 0 && App.IsSoundEffectMuted)
			{
				App.IsSoundEffectMuted = false;
			}
			UpdateSoundVolumeIcon();
			if (!_isLoading)
			{
				App.SaveSettings();
			}
		}
	}

	private void SliderSoundVolume_MouseWheel(object sender, MouseWheelEventArgs e)
	{
		if (!_isLoading)
		{
			double num = 5.0;
			double value = ((e.Delta > 0) ? Math.Min(SliderSoundVolume.Maximum, SliderSoundVolume.Value + num) : Math.Max(SliderSoundVolume.Minimum, SliderSoundVolume.Value - num));
			SliderSoundVolume.Value = value;
			e.Handled = true;
		}
	}

	private void UpdateHistoryButtonUI()
	{
		if (BtnToggleHistoryIcon != null && BtnToggleHistoryText != null)
		{
			if (App.IsHistoryDisabled)
			{
				BtnToggleHistoryIcon.Text = "\ue72c";
				BtnToggleHistoryText.Text = LocalizationService.Get("Options.History.Enable");
			}
			else
			{
				BtnToggleHistoryIcon.Text = "\ue711";
				BtnToggleHistoryText.Text = LocalizationService.Get("Options.History.Disable");
			}
		}
	}

	private void BtnToggleHistory_Click(object sender, RoutedEventArgs e)
	{
		if (!App.IsHistoryDisabled)
		{
			MessageBoxResult messageBoxResult = CustomMessageBox.ShowCustom(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Get("Options.History.DisableConfirm"), LocalizationService.Get("Options.History.DisableConfirmTitle"), LocalizationService.Get("Options.Common.Continue"), "\ue72a", LocalizationService.Get("Main.Common.Cancel"), "\ue711", MessageBoxImage.Exclamation);
			if (messageBoxResult == MessageBoxResult.Yes)
			{
				App.IsHistoryDisabled = true;
				App.SaveSettings();
				UpdateHistoryButtonUI();
				MessageBus.Publish(new AppMessages.HistorySettingsChanged());
				CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Get("Options.History.Disabled"));
			}
		}
		else
		{
			App.IsHistoryDisabled = false;
			App.SaveSettings();
			UpdateHistoryButtonUI();
			MessageBus.Publish(new AppMessages.HistorySettingsChanged());
			CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Get("Options.History.Enabled"));
		}
	}

	private void OpenHistory_Click(object sender, RoutedEventArgs e)
	{
		MessageBus.Publish(new AppMessages.NavigateTo("History"));
	}

	private void UpdateAnimationButtonUI()
	{
		if (BtnToggleAnimationIcon != null && BtnToggleAnimationText != null)
		{
			if (App.IsAnimationDisabled)
			{
				BtnToggleAnimationIcon.Text = "\ue72c";
				BtnToggleAnimationText.Text = LocalizationService.Get("Options.Animation.Enable");
			}
			else
			{
				BtnToggleAnimationIcon.Text = "\ue711";
				BtnToggleAnimationText.Text = LocalizationService.Get("Options.Animation.Disable");
			}
		}
	}

	private void BtnToggleAnimation_Click(object sender, RoutedEventArgs e)
	{
		if (!App.IsAnimationDisabled)
		{
			MessageBoxResult messageBoxResult = CustomMessageBox.ShowCustom(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Get("Options.Animation.DisableConfirm"), LocalizationService.Get("Options.Animation.DisableConfirmTitle"), LocalizationService.Get("Options.Common.Continue"), "\ue72a", LocalizationService.Get("Main.Common.Cancel"), "\ue711", MessageBoxImage.Exclamation);
			if (messageBoxResult == MessageBoxResult.Yes)
			{
				App.IsAnimationDisabled = true;
				App.SaveSettings();
				UpdateAnimationButtonUI();
				CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Get("Options.Animation.Disabled"));
			}
		}
		else
		{
			App.IsAnimationDisabled = false;
			App.SaveSettings();
			UpdateAnimationButtonUI();
			CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Get("Options.Animation.Enabled"));
		}
	}

	private void AddDir_Click(object sender, RoutedEventArgs e)
	{
		OpenFolderDialog openFolderDialog = new OpenFolderDialog
		{
			Title = LocalizationService.Get("Options.PoolPage.SelectFolderTitle"),
			Multiselect = false
		};
		if (openFolderDialog.ShowDialog() == true)
		{
			string folderName = openFolderDialog.FolderName;
			if (!App.IsValidDirectoryPath(folderName))
			{
				CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Get("Options.Common.InvalidDir"), LocalizationService.Get("Main.Common.Hint"), MessageBoxButton.OK, MessageBoxImage.Exclamation);
			}
			else if (!App.SearchDirectories.Contains(folderName))
			{
				App.SearchDirectories.Add(folderName);
				RefreshDirectoryUI();
				App.SaveSettings();
				MessageBus.Publish(new AppMessages.PoolListChanged());
			}
		}
	}

	private void DeleteSpecificDir_Click(object sender, RoutedEventArgs e)
	{
		if (App.SearchDirectories.Count <= 1)
		{
			CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Get("Options.PoolPage.KeepOneDir"), LocalizationService.Get("Main.Common.Hint"), MessageBoxButton.OK, MessageBoxImage.Exclamation);
			return;
		}
		string text = (sender as Button).Tag.ToString();
		// 3.67：按钮文字与图标都和「删除」动作一致（原来写「移除」、图标还是减号）
		if (CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Format("Options.PoolPage.DeleteDirConfirmFormat", text), LocalizationService.Get("Main.Common.Confirm"), MessageBoxButton.YesNo, MessageBoxImage.Question, LocalizationService.Get("Options.Common.Delete"), LocalizationService.Get("Main.Common.Cancel"), "\ue74d") == MessageBoxResult.Yes)
		{
			App.SearchDirectories.Remove(text);
			RefreshDirectoryUI();
			App.SaveSettings();
			MessageBus.Publish(new AppMessages.PoolListChanged());
		}
	}

	private void OpenSpecificDir_Click(object sender, RoutedEventArgs e)
	{
		string text = (sender as Button).Tag.ToString();
		if (App.IsValidDirectoryPath(text) && Directory.Exists(text))
		{
			Process.Start("explorer.exe", text);
		}
	}

	private void SelectResDir_Click(object sender, RoutedEventArgs e)
	{
		OpenFolderDialog openFolderDialog = new OpenFolderDialog
		{
			Title = LocalizationService.Get("Options.System.ChooseResTitle"),
			Multiselect = false
		};
		if (!string.IsNullOrEmpty(App.ResourcesDir) && Directory.Exists(App.ResourcesDir))
		{
			try
			{
				openFolderDialog.InitialDirectory = App.ResourcesDir;
			}
			catch
			{
			}
		}
		if (openFolderDialog.ShowDialog() != true)
		{
			return;
		}
		string folderName = openFolderDialog.FolderName;
		if (string.IsNullOrEmpty(folderName))
		{
			return;
		}
		if (!App.IsValidDirectoryPath(folderName))
		{
			CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Get("Options.Common.InvalidDir"), LocalizationService.Get("Main.Common.Hint"), MessageBoxButton.OK, MessageBoxImage.Exclamation);
			return;
		}
		try
		{
			if (!Directory.Exists(folderName))
			{
				Directory.CreateDirectory(folderName);
			}
			App.ResourcesDir = folderName;
			App.SaveSettings();
			RefreshDirectoryUI();
			bool isLoading = _isLoading;
			_isLoading = true;
			RefreshNowPlayingUI();
			_isLoading = isLoading;
			CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Format("Options.System.ResUpdatedFormat", folderName));
		}
		catch (Exception ex)
		{
			CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Format("Options.System.ResSetFailedFormat", ex.Message), LocalizationService.Get("Main.Common.Error"), MessageBoxButton.OK, MessageBoxImage.Hand);
		}
	}

	private void OpenResDir_Click(object sender, RoutedEventArgs e)
	{
		// 目录没建时不再报「无法访问」：能建就顺手建好并打开，建不了就打开它的上一级
		string dir = (App.ResourcesDir ?? "").Trim();
		if (string.IsNullOrEmpty(dir))
		{
			CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this),
				LocalizationService.Get("Options.System.NoResDirHint"), LocalizationService.Get("Main.Common.Hint"),
				MessageBoxButton.OK, MessageBoxImage.Information);
			return;
		}
		try
		{
			if (!Directory.Exists(dir))
			{
				Directory.CreateDirectory(dir);
			}
			Process.Start("explorer.exe", dir);
		}
		catch
		{
			// 建不了（权限 / 盘符不存在）就退到上一级，至少让用户能手动处理
			try
			{
				string parent = Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
				if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent))
				{
					Process.Start("explorer.exe", parent);
					return;
				}
			}
			catch { }

			CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this),
				LocalizationService.Format("Options.System.OpenResFailedFormat", dir), LocalizationService.Get("Options.System.OpenResFailedTitle"),
				MessageBoxButton.OK, MessageBoxImage.Warning);
		}
	}

	private void OpenScreenshotDir_Click(object sender, RoutedEventArgs e)
	{
		try
		{
			string text = (App.ScreenshotDir ?? "").Trim();
			if (string.IsNullOrEmpty(text))
			{
				text = App.GetDefaultScreenshotDir();
			}
			if (!Directory.Exists(text))
			{
				Directory.CreateDirectory(text);
			}
			Process.Start("explorer.exe", text);
		}
		catch (Exception ex)
		{
			CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Format("Options.System.OpenShotFailedFormat", ex.Message), LocalizationService.Get("Main.Common.Error"), MessageBoxButton.OK, MessageBoxImage.Hand);
		}
	}

	private void SelectScreenshotDir_Click(object sender, RoutedEventArgs e)
	{
		try
		{
			OpenFolderDialog openFolderDialog = new OpenFolderDialog
			{
				Title = LocalizationService.Get("Options.System.ChooseShotTitle"),
				Multiselect = false
			};
			string screenshotDir = App.ScreenshotDir;
			if (!string.IsNullOrEmpty(screenshotDir) && Directory.Exists(screenshotDir))
			{
				openFolderDialog.InitialDirectory = screenshotDir;
			}
			if (openFolderDialog.ShowDialog() != true)
			{
				return;
			}
			string folderName = openFolderDialog.FolderName;
			if (string.IsNullOrEmpty(folderName))
			{
				return;
			}
			if (!App.IsValidDirectoryPath(folderName))
			{
				CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Get("Options.Common.InvalidDir"), LocalizationService.Get("Main.Common.Hint"), MessageBoxButton.OK, MessageBoxImage.Exclamation);
				return;
			}
			if (!Directory.Exists(folderName))
			{
				Directory.CreateDirectory(folderName);
			}
			App.ScreenshotDir = folderName;
			App.SaveSettings();
			try
			{
				ReportShareCache.ClearAll(out string _);
			}
			catch
			{
			}
			if (TxtScreenshotDir != null)
			{
				TxtScreenshotDir.Text = folderName;
			}
			CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Format("Options.System.ShotUpdatedFormat", folderName));
		}
		catch (Exception ex)
		{
			CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Format("Options.System.ShotSetFailedFormat", ex.Message), LocalizationService.Get("Main.Common.Error"), MessageBoxButton.OK, MessageBoxImage.Hand);
		}
	}

	private void TxtScreenshotDir_LostFocus(object sender, RoutedEventArgs e)
	{
		CommitScreenshotDir();
	}

	private void TxtScreenshotDir_KeyDown(object sender, KeyEventArgs e)
	{
		//IL_0002: Unknown result type (might be due to invalid IL or missing references)
		//IL_0008: Invalid comparison between Unknown and I4
		if ((int)e.Key == 6)
		{
			e.Handled = true;
			CommitScreenshotDir();
		}
	}

	private void CommitScreenshotDir()
	{
		if (TxtScreenshotDir == null)
		{
			return;
		}
		string text = (TxtScreenshotDir.Text ?? "").Trim();
		if (string.IsNullOrEmpty(text))
		{
			text = App.GetDefaultScreenshotDir();
			TxtScreenshotDir.Text = text;
		}
		if (!App.IsValidDirectoryPath(text))
		{
			CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Get("Options.System.ShotPathInvalid"), LocalizationService.Get("Main.Common.Hint"), MessageBoxButton.OK, MessageBoxImage.Exclamation);
			TxtScreenshotDir.Text = App.ScreenshotDir;
			return;
		}
		try
		{
			if (!Directory.Exists(text))
			{
				Directory.CreateDirectory(text);
			}
			if (string.Equals(App.ScreenshotDir, text, StringComparison.OrdinalIgnoreCase))
			{
				return;
			}
			App.ScreenshotDir = text;
			App.SaveSettings();
			try
			{
				ReportShareCache.ClearAll(out string _);
			}
			catch
			{
			}
		}
		catch (Exception ex)
		{
			CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Format("Options.System.ShotUnavailableFormat", ex.Message), LocalizationService.Get("Main.Common.Error"), MessageBoxButton.OK, MessageBoxImage.Hand);
			TxtScreenshotDir.Text = App.ScreenshotDir;
		}
	}

	private void ClearCache_Click(object sender, RoutedEventArgs e)
	{
		try
		{
			ClearCacheDialog clearCacheDialog = new ClearCacheDialog
			{
				Owner = Window.GetWindow((DependencyObject)(object)this)
			};
			if (clearCacheDialog.ShowDialog() != true)
			{
				return;
			}
			List<string> list = new List<string>();
			List<string> list2 = new List<string>();
			if (clearCacheDialog.ClearLogs)
			{
				if (RuntimeLog.ClearLogs(out string error))
				{
					list.Add(LocalizationService.Get("Options.System.CacheLog"));
				}
				else
				{
					list2.Add(LocalizationService.Format("Options.System.CacheLogFormat", error));
				}
			}
			if (clearCacheDialog.ClearReportCache)
			{
				ReportCache.ClearAll();
				if (ReportShareCache.ClearAll(out string error2))
				{
					list.Add(LocalizationService.Get("Options.System.CacheReport"));
				}
				else
				{
					list2.Add(LocalizationService.Format("Options.System.CacheReportFormat", error2));
				}
			}
			if (clearCacheDialog.ClearTempImages)
			{
				try
				{
					int removed = PoolCover.CleanupTempOverlays();
					list.Add(removed > 0 ? LocalizationService.Format("Options.System.CacheTempImagesFormat", removed) : LocalizationService.Get("Options.System.CacheTempImages"));
				}
				catch (Exception ex3)
				{
					list2.Add(LocalizationService.Format("Options.System.CacheTempImagesFormat2", ex3.Message));
				}
			}
			RuntimeLog.Info("清理缓存：" + ((list.Count > 0) ? string.Join("、", list) : "无"));
			if (list2.Count > 0)
			{
				CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Format("Options.System.CachePartialFailed", string.Join("\n", list2)), LocalizationService.Get("Options.System.CacheTitle"), MessageBoxButton.OK, MessageBoxImage.Exclamation);
			}
			else
			{
				CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Format("Options.System.CacheClearedFormat", string.Join("、", list)), LocalizationService.Get("Options.System.CacheTitle"));
			}
		}
		catch (Exception ex)
		{
			RuntimeLog.Error(ex, "清理缓存失败");
			CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Format("Options.System.CacheFailedFormat", ex.Message), LocalizationService.Get("Main.Common.Error"), MessageBoxButton.OK, MessageBoxImage.Hand);
		}
	}

	private void ResetApp_Click(object sender, RoutedEventArgs e)
	{
		ResetConfirmDialog resetConfirmDialog = new ResetConfirmDialog
		{
			Owner = Window.GetWindow((DependencyObject)(object)this)
		};
		if (resetConfirmDialog.ShowDialog() != true)
		{
			return;
		}
		try
		{
			if (File.Exists(App.SettingsFile))
			{
				File.Delete(App.SettingsFile);
			}
		}
		catch (Exception ex)
		{
			CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Format("Options.System.ResetFailedFormat", ex.Message, App.SettingsFile), LocalizationService.Get("Main.Common.Error"), MessageBoxButton.OK, MessageBoxImage.Hand);
			return;
		}
		if (File.Exists(App.SettingsFile))
		{
			CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Get("Options.System.CannotDeleteSettings"), LocalizationService.Get("Options.System.ResetFailedTitle"), MessageBoxButton.OK, MessageBoxImage.Hand);
			return;
		}
		string text = null;
		try
		{
			text = Environment.ProcessPath;
		}
		catch
		{
		}
		if (string.IsNullOrEmpty(text))
		{
			try
			{
				text = Process.GetCurrentProcess().MainModule?.FileName;
			}
			catch
			{
			}
		}
		if (string.IsNullOrEmpty(text))
		{
			// ★ 单文件发布时 Assembly.Location 返回空字符串，这里退回 ProcessPath 兜底
			text = Environment.ProcessPath;
		}
		if (string.IsNullOrEmpty(text))
		{
			text = Application.ResourceAssembly?.Location;
		}
		try
		{
			Process.Start(new ProcessStartInfo
			{
				FileName = "cmd.exe",
				Arguments = "/c ping 127.0.0.1 -n 2 >nul & start \"\" \"" + text + "\"",
				WindowStyle = ProcessWindowStyle.Hidden,
				CreateNoWindow = true,
				UseShellExecute = false,
				WorkingDirectory = (Path.GetDirectoryName(text) ?? App.BaseDir)
			});
		}
		catch (Exception ex2)
		{
			CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Format("Options.System.ResetRestartManualFormat", ex2.Message), LocalizationService.Get("Main.Common.Hint"), MessageBoxButton.OK, MessageBoxImage.Exclamation);
			return;
		}
		Environment.Exit(0);
	}

	private static bool PathEquals(string a, string b)
	{
		if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b))
		{
			return false;
		}
		try
		{
			return string.Equals(Path.GetFullPath(a).TrimEnd(new char[2]
			{
				Path.DirectorySeparatorChar,
				Path.AltDirectorySeparatorChar
			}), Path.GetFullPath(b).TrimEnd(new char[2]
			{
				Path.DirectorySeparatorChar,
				Path.AltDirectorySeparatorChar
			}), StringComparison.OrdinalIgnoreCase);
		}
		catch
		{
			return string.Equals(a.TrimEnd(new char[2]
			{
				Path.DirectorySeparatorChar,
				Path.AltDirectorySeparatorChar
			}), b.TrimEnd(new char[2]
			{
				Path.DirectorySeparatorChar,
				Path.AltDirectorySeparatorChar
			}), StringComparison.OrdinalIgnoreCase);
		}
	}

	private void StartPoolWatcher()
	{
		//IL_0015: Unknown result type (might be due to invalid IL or missing references)
		//IL_001a: Unknown result type (might be due to invalid IL or missing references)
		//IL_0031: Expected Obj, but got Unknown
		try
		{
			StopPoolWatcher();
			_lastPoolSignature = PoolWatcher.BuildSignature();
			_poolWatchTimer = new DispatcherTimer
			{
				Interval = TimeSpan.FromMilliseconds(1200L)
			};
			_poolWatchTimer.Tick += (object? s, EventArgs e) =>
			{
				try
				{
					string text = PoolWatcher.BuildSignature();
					if (!(text == _lastPoolSignature))
					{
						_lastPoolSignature = text;
						LoadPoolComboBox();
						UpdatePoolEmptyState();
					}
				}
				catch
				{
				}
			};
			_poolWatchTimer.Start();
		}
		catch
		{
		}
	}

	private void StopPoolWatcher()
	{
		try
		{
			if (_poolWatchTimer != null)
			{
				_poolWatchTimer.Stop();
				_poolWatchTimer = null;
			}
		}
		catch
		{
		}
	}

	private DispatcherTimer? _poolListScrollTimer;

	/// <summary>3.56：卡池列表的滚轮平滑滚动（像素级缓动，而不是一次跳一项）。</summary>
	private void ListPools_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
	{
		try
		{
			if (ListPools == null) return;
			var sv = FindDescendantScrollViewer(ListPools);
			if (sv == null || sv.ScrollableHeight <= 0.5) return;

			e.Handled = true;
			double from = sv.VerticalOffset;
			double to = Math.Max(0, Math.Min(from - e.Delta * 1.2, sv.ScrollableHeight));
			SmoothScrollPoolList(sv, from, to);
		}
		catch { }
	}

	private void SmoothScrollPoolList(ScrollViewer sv, double from, double to)
	{
		if (sv == null) return;
		_poolListScrollTimer?.Stop();
		if (Math.Abs(to - from) < 0.5)
		{
			sv.ScrollToVerticalOffset(to);
			return;
		}

		var watch = Stopwatch.StartNew();
		var timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(15) };
		_poolListScrollTimer = timer;
		timer.Tick += (s, e) =>
		{
			double t = Math.Min(1.0, watch.ElapsedMilliseconds / 180.0);
			double eased = 1 - Math.Pow(1 - t, 3);
			sv.ScrollToVerticalOffset(from + (to - from) * eased);
			if (t >= 1) timer.Stop();
		};
		timer.Start();
	}

	private static ScrollViewer? FindDescendantScrollViewer(DependencyObject? root)
	{
		if (root == null) return null;
		if (root is ScrollViewer sv) return sv;
		int n = 0;
		try { n = VisualTreeHelper.GetChildrenCount(root); } catch { return null; }
		for (int i = 0; i < n; i++)
		{
			var found = FindDescendantScrollViewer(VisualTreeHelper.GetChild(root, i));
			if (found != null) return found;
		}
		return null;
	}

	private void LoadPoolComboBox()
	{
		ListPools.SelectionChanged -= ComboPools_SelectionChanged;
		try
		{
			ListPools.Items.Clear();
			_allPoolEntries.Clear();
			HashSet<string> hashSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (string searchDirectory in App.SearchDirectories)
			{
				if (!App.IsValidDirectoryPath(searchDirectory) || !Directory.Exists(searchDirectory))
				{
					continue;
				}
				foreach (string item in from d in Directory.GetDirectories(searchDirectory)
					orderby d
					select d)
				{
					string fileName = PoolProtection.GetDisplayName(item);
					if (string.IsNullOrEmpty(fileName)) fileName = Path.GetFileName(item);
					string text = fileName;
					int num = 2;
					while (hashSet.Contains(text))
					{
						text = $"{fileName} [{num}]";
						num++;
					}
					hashSet.Add(text);
					_allPoolEntries.Add(new PoolEntry
					{
						DisplayName = text,
						Dir = item
					});
					ListPools.Items.Add(text);
				}
			}
			int num2 = -1;
			if (!string.IsNullOrEmpty(App.LastSelectedPoolDir))
			{
				num2 = _allPoolEntries.FindIndex((PoolEntry p) => PathEquals(p.Dir, App.LastSelectedPoolDir));
			}
			if (num2 < 0 && !string.IsNullOrEmpty(App.LastSelectedPoolName))
			{
				num2 = _allPoolEntries.FindIndex((PoolEntry p) =>
					string.Equals(p.DisplayName, App.LastSelectedPoolName, StringComparison.OrdinalIgnoreCase)
					|| string.Equals(Path.GetFileName(p.Dir), App.LastSelectedPoolName, StringComparison.OrdinalIgnoreCase)
					|| string.Equals(PoolProtection.GetDisplayName(p.Dir), App.LastSelectedPoolName, StringComparison.OrdinalIgnoreCase));
			}
			if (num2 < 0 && _allPoolEntries.Count > 0)
			{
				num2 = 0;
			}
			ListPools.SelectedIndex = num2;
		}
		finally
		{
			ListPools.SelectionChanged += ComboPools_SelectionChanged;
		}
		ComboPools_SelectionChanged(null, null);
	}

	private void UpdatePoolEmptyState()
	{
		bool flag = _allPoolEntries != null && _allPoolEntries.Count > 0;
		// 3.52：卡池页改成可以上下滚动（表格高度跟着行数走），可见性挂在滚动容器上
		if (PoolScroll != null)
		{
			PoolScroll.Visibility = (flag ? Visibility.Visible : Visibility.Collapsed);
		}
		if (PoolContentPanel != null)
		{
			PoolContentPanel.Visibility = ((!flag) ? Visibility.Collapsed : Visibility.Visible);
		}
		if (EmptyPoolPanel != null)
		{
			EmptyPoolPanel.Visibility = (flag ? Visibility.Collapsed : Visibility.Visible);
		}
	}

	/// <summary>把卡池的透明批注层叠到封面预览上（图片 / GIF / 视频都能带批注）。</summary>
	private void ApplyCoverOverlay(string poolDir)
	{
		try
		{
			if (ImgCoverOverlay == null) return;
			string overlay = string.IsNullOrEmpty(poolDir) ? "" : PoolCover.GetOverlayPathForDisplay(poolDir);
			if (string.IsNullOrEmpty(overlay))
			{
				ImgCoverOverlay.Source = null;
				ImgCoverOverlay.Visibility = Visibility.Collapsed;
				return;
			}
			var bmp = ImageHelper.LoadBitmapFromFile(overlay);
			ImgCoverOverlay.Source = bmp;
			ImgCoverOverlay.Visibility = (bmp != null) ? Visibility.Visible : Visibility.Collapsed;
		}
		catch
		{
			try { ImgCoverOverlay.Visibility = Visibility.Collapsed; } catch { }
		}
	}

	/// <summary>
	/// 选项页封面预览的圆角 / 方角：跟着「当前选中卡池」的封面样式走，
	/// 并按封面真实显示区域裁剪（有黑边时圆角不会落在黑边上）。
	/// </summary>
	private void UpdateCoverRounding(string poolDir)
	{
		try
		{
			bool round = !string.IsNullOrEmpty(poolDir) && PoolCover.IsRoundCover(poolDir);

			Size content = Size.Empty;
			try
			{
				if (VidCover != null && VidCover.Visibility == Visibility.Visible && VidCover.NaturalVideoWidth > 0)
					content = new Size(VidCover.NaturalVideoWidth, VidCover.NaturalVideoHeight);
				else if (ImgCover != null && ImgCover.Visibility == Visibility.Visible && ImgCover.Source is BitmapSource bmp)
					content = new Size(bmp.PixelWidth, bmp.PixelHeight);
			}
			catch { }

			RoundCorner.SetEnabledForContent(CoverClipHost, round, content);
		}
		catch { }
	}

	private string GetSelectedPoolDir()
	{
		int selectedIndex = ListPools.SelectedIndex;
		if (selectedIndex < 0 || selectedIndex >= _allPoolEntries.Count)
		{
			return null;
		}
		return _allPoolEntries[selectedIndex].Dir;
	}

	private string GetSelectedPoolName()
	{
		int selectedIndex = ListPools.SelectedIndex;
		if (selectedIndex < 0 || selectedIndex >= _allPoolEntries.Count)
		{
			return null;
		}
		string name = PoolProtection.GetDisplayName(_allPoolEntries[selectedIndex].Dir);
		return string.IsNullOrEmpty(name) ? Path.GetFileName(_allPoolEntries[selectedIndex].Dir) : name;
	}

	private void ComboPools_SelectionChanged(object sender, SelectionChangedEventArgs e)
	{
		UpdatePoolEmptyState();
		try
		{
			StopGifPlayback();
		}
		catch
		{
		}
		_currentGifPath = "";
		GridPoolContent.ItemsSource = null;
		try
		{
			ImgCover.Visibility = Visibility.Collapsed;
			ImgCover.Source = null;
			// 批注层跟着封面一起清掉，避免「新封面还没出来、旧批注先显示」
			try
			{
				if (ImgCoverOverlay != null)
				{
					ImgCoverOverlay.Source = null;
					ImgCoverOverlay.Visibility = Visibility.Collapsed;
				}
			}
			catch
			{
			}
			VidCover.Visibility = Visibility.Collapsed;
			VidCover.Stop();
			VidCover.Source = null;
		}
		catch
		{
		}
		TxtCoverPlaceholder.Visibility = Visibility.Visible;
        HideDefaultCoverName();
		TxtCoverPlaceholder.Text = LocalizationService.Get("Options.PoolPage.CoverPlaceholder");
		string selectedPoolDir = GetSelectedPoolDir();
		// 「圆角封面」是卡池自己的设置：选项页的封面预览也跟着变（图片 / GIF / 视频一起裁剪）
		try { UpdateCoverRounding(selectedPoolDir); } catch { }
		if (string.IsNullOrEmpty(selectedPoolDir))
		{
			return;
		}
		string selectedPoolName = GetSelectedPoolName();
		try
		{
			string[] coverFiles = PoolCover.GetCoverFilesForDisplay(selectedPoolDir);
			if (coverFiles.Length != 0)
			{
				string text = coverFiles[0];
				string text2 = Path.GetExtension(text).ToLowerInvariant();
				bool flag = false;
				if (VideoExts.Contains(text2))
				{
					try
					{
						VidCover.Source = new Uri(text);
						VidCover.Visibility = Visibility.Visible;
						TxtCoverPlaceholder.Visibility = Visibility.Collapsed;
						VidCover.Play();
						flag = true;
					}
					catch
					{
						flag = false;
					}
				}
				else if (ImageExts.Contains(text2))
				{
					if (text2 == ".gif")
					{
						try
						{
							ImgCover.Visibility = Visibility.Visible;
							TxtCoverPlaceholder.Visibility = Visibility.Collapsed;
							StartGifPlayback(text);
							_currentGifPath = text;
							flag = ImgCover.Source != null;
						}
						catch
						{
							flag = false;
						}
					}
					else
					{
						try
						{
							BitmapSource bitmapSource = ImageHelper.LoadBitmapFromFile(text);
							if (bitmapSource != null)
							{
								ImgCover.Source = bitmapSource;
								ImgCover.Visibility = Visibility.Visible;
								TxtCoverPlaceholder.Visibility = Visibility.Collapsed;
								flag = true;
							}
							else
							{
								flag = false;
							}
						}
						catch
						{
							flag = false;
						}
					}
				}
				if (!flag)
				{
					TryLoadDefaultCover(selectedPoolName);
				}
			}
			else
			{
				TryLoadDefaultCover(selectedPoolName);
			}
		}
		catch
		{
			TryLoadDefaultCover(selectedPoolName);
		}
		// 3.52：选项页的封面预览也要带批注层（和主界面一致）
		ApplyCoverOverlay(selectedPoolDir);
		// 封面解码 / 视频尺寸就绪后再按内容矩形裁一次圆角（方角时清空裁剪）
		UpdateCoverRounding(selectedPoolDir);
		try
		{
			string text3 = "";
			try
			{
				text3 = PoolArchive.ReadDataTxtFromArchive(selectedPoolDir);
			}
			catch
			{
			}
			if (!string.IsNullOrEmpty(text3))
			{
				SetPoolContentTable(text3);
			}
		}
		catch
		{
			SetPoolContentFailure();
		}
	}

	private void PoolContentClip_SizeChanged(object sender, SizeChangedEventArgs e)
	{
		if (sender is Grid grid)
			grid.Clip = new RectangleGeometry(new Rect(0, 0, grid.ActualWidth, grid.ActualHeight), 6, 6);
	}

	private void SetPoolContentTable(string content)
	{
		try
		{
			string[] lines = content.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.RemoveEmptyEntries);
			if (lines.Length == 0)
			{
				GridPoolContent.ItemsSource = null;
				return;
			}

			string[] headers = SplitPoolColumns(lines[0]);
			if (headers.Length == 0) headers = new[] { LocalizationService.Get("Options.PoolPage.TableContent") };
			for (int i = 0; i < headers.Length; i++)
			{
				if (headers[i] == "抽选对象") headers[i] = PoolTextRules.ObjectHeader;
			}

			var table = new DataTable();
			var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			for (int i = 0; i < headers.Length; i++)
			{
				string name = string.IsNullOrWhiteSpace(headers[i]) ? LocalizationService.Format("Options.PoolPage.ColumnFormat", i + 1) : headers[i];
				string unique = name;
				int suffix = 2;
				while (!names.Add(unique)) unique = name + "_" + suffix++;
				table.Columns.Add(unique, typeof(string));
			}

			for (int i = 1; i < lines.Length; i++)
			{
				string[] cells = SplitPoolColumns(lines[i]);
				var row = table.NewRow();
				for (int c = 0; c < table.Columns.Count; c++)
					row[c] = c < cells.Length ? cells[c] : "";
				table.Rows.Add(row);
			}

			GridPoolContent.ItemsSource = table.DefaultView;
		}
		catch
		{
			SetPoolContentFailure();
		}
	}

	private void SetPoolContentFailure()
	{
		var table = new DataTable();
		table.Columns.Add(LocalizationService.Get("Options.PoolPage.TableContent"), typeof(string));
		table.Rows.Add(LocalizationService.Get("Options.PoolPage.TableLoadFailed"));
		GridPoolContent.ItemsSource = table.DefaultView;
	}

	private static string[] SplitPoolColumns(string line)
	{
		return (line ?? "").Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
	}

	private static BitmapImage LoadEmbeddedImage(string resourcePath)
	{
		return EmbeddedImageLoader.Load(resourcePath);
	}

    /// <summary>按默认封面在当前预览中的实际显示宽度，套用统一的名称样式。</summary>
    private void UpdateDefaultCoverNameStyle()
    {
        try
        {
            if (TxtDefaultCoverName == null || TxtDefaultCoverName.Visibility != Visibility.Visible) return;
            if (!(ImgCover?.Source is BitmapSource bitmap)) return;
            DefaultCoverNameStyle.Apply(TxtDefaultCoverName,
                CoverClipHost.ActualWidth, CoverClipHost.ActualHeight,
                bitmap.PixelWidth, bitmap.PixelHeight);
        }
        catch { }
    }

    /// <summary>隐藏默认封面名称（空状态、其他封面或占位文字显示时使用）。</summary>
    private void HideDefaultCoverName()
    {
        if (TxtDefaultCoverName == null) return;
        TxtDefaultCoverName.Text = "";
        TxtDefaultCoverName.Visibility = Visibility.Collapsed;
    }

    private void CoverClipHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateDefaultCoverNameStyle();
    }

	private void TryLoadDefaultCover(string poolName)
	{
		BitmapImage bitmapImage = LoadEmbeddedImage("Assets/default_cover.jpg");
		if (bitmapImage != null)
		{
			ImgCover.Source = bitmapImage;
			ImgCover.Visibility = Visibility.Visible;
		}
		else
		{
			ImgCover.Source = null;
			ImgCover.Visibility = Visibility.Collapsed;
		}
		// 3.77.0-snapshot-13：卡池名只在「默认封面且没有编辑过」时叠加显示；
		// 编辑过默认封面后，名字已经画进批注层（cover_overlay.png），再叠加会重影。
		string dir = GetSelectedPoolDir();
		bool defaultEdited = !string.IsNullOrEmpty(dir) && PoolCover.HasDefaultCoverEdit(dir);
		TxtCoverPlaceholder.Text = poolName ?? "";
		TxtCoverPlaceholder.Visibility = defaultEdited ? Visibility.Collapsed : Visibility.Visible;
        if (bitmapImage == null)
        {
            HideDefaultCoverName();
            return;
        }
        TxtCoverPlaceholder.Visibility = Visibility.Collapsed;
        bool showName = !defaultEdited && !string.IsNullOrWhiteSpace(poolName);
        TxtDefaultCoverName.Text = showName ? poolName : "";
        TxtDefaultCoverName.Visibility = showName ? Visibility.Visible : Visibility.Collapsed;
        if (showName) UpdateDefaultCoverNameStyle();
	}

	private void Cover_Click(object sender, MouseButtonEventArgs e)
	{
		// 封面预览不再直接选择文件替换底图：统一进入「编辑卡池封面」页
		// （加密卡池在进入前验证密码）。
		OpenCoverEditorForSelectedPool();
	}

	/// <summary>打开当前选中卡池的封面编辑页；加密卡池先验证密码。</summary>
	internal void OpenCoverEditorForSelectedPool()
	{
		string selectedPoolDir = GetSelectedPoolDir();
		if (string.IsNullOrEmpty(selectedPoolDir))
		{
			CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Get("Options.PoolPage.SelectPoolFirst"), LocalizationService.Get("Main.Common.Hint"), MessageBoxButton.OK, MessageBoxImage.Exclamation);
			return;
		}
		string selectedPoolName = GetSelectedPoolName();

		// 受保护卡池：修改封面需要密码（旧版保护会先迁移）。
		PoolWriteAccessResult accessResult = PoolProtectionService.RequireWriteAccess(
			selectedPoolDir, LocalizationService.Get("Options.PoolPage.ActionEditCover"),
			Window.GetWindow((DependencyObject)(object)this));
		if (!accessResult.Allowed) return;

		_coverEditorPoolDir = selectedPoolDir;
		_coverEditorAccess = accessResult.Access;
		string coverPath = "";
		try { coverPath = PoolCover.GetOriginalCoverPathForDisplay(selectedPoolDir) ?? ""; } catch { }
		MessageBus.Publish(new AppMessages.OpenCoverEditor(selectedPoolDir, coverPath, accessResult.Access));
		MessageBus.Publish(new AppMessages.NavigateTo("CoverEditor"));
	}

	/// <summary>封面编辑页保存后：把底图 / 批注层 / 圆角写回发起的卡池，并刷新选项页预览。</summary>
	private void OnCoverEditorFinished(AppMessages.CoverEditorFinished msg)
	{
		if (msg == null) return;

		string dir = _coverEditorPoolDir;
		if (string.IsNullOrEmpty(dir)) return;
		if (!string.IsNullOrEmpty(msg.PoolDir) && !PathEquals(msg.PoolDir, dir)) return;

		// 在切换到回调前先抓住写凭据，避免 PageActivated 抢先清除。
		PoolWriteAccess? access = _coverEditorAccess;
		_coverEditorAccess = null;

		Dispatcher.Invoke(new Action(() =>
		{
			try
			{
				_coverEditorPoolDir = "";

				if (!msg.Saved) return;

				bool useDefaultCover = msg.UseDefaultCover;
				if (!useDefaultCover
					&& (string.IsNullOrEmpty(msg.CoverPath) || !File.Exists(msg.CoverPath)))
				{
					return;
				}

				if (!useDefaultCover) PoolCover.SaveCover(dir, msg.CoverPath);
				if (!string.IsNullOrEmpty(msg.OverlayPath) && File.Exists(msg.OverlayPath))
					PoolCover.SaveOverlay(dir, msg.OverlayPath);
				else
					PoolCover.SaveOverlay(dir, "");

				PoolCover.SetBlurBackground(dir, msg.BlurBackground);
				PoolCover.SetRoundCover(dir, msg.RoundCover);
				PoolCover.InvalidateAutoThumb(dir);
				if (PoolCover.GetThumbMode(dir) == PoolCover.ThumbMode.Cover)
				{
					try { PoolCover.EnsureAutoThumb(dir); } catch { }
				}

				if (access != null)
				{
					PoolProtectionError signError = PoolProtectionService.ResignAfterProtectedEdit(
						dir, access, null, null, out string signDetail);
					if (signError != PoolProtectionError.None)
					{
						RuntimeLog.Error("选项页：封面修改后重签失败：" + dir + "，" + signError + " " + signDetail);
						CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this),
							LocalizationService.Format("PoolProtection.ResignFailedFormat", signDetail),
							LocalizationService.Get("Main.Common.Error"),
							MessageBoxButton.OK, MessageBoxImage.Error);
						return;
					}
				}

				ComboPools_SelectionChanged(null, null);
				MessageBus.Publish(new AppMessages.PoolListChanged());
			}
			catch (Exception ex)
			{
				RuntimeLog.Error(ex, "应用封面编辑结果失败（选项页）");
			}
		}));
	}

	private void VidCover_MediaOpened(object sender, RoutedEventArgs e)
	{
		// 视频打开后才能拿到真实尺寸：此时按内容矩形重算圆角（方角卡池裁成空 Clip）
		UpdateCoverRounding(GetSelectedPoolDir());
	}

	private void VidCover_MediaEnded(object sender, RoutedEventArgs e)
	{
		Uri source = VidCover.Source;
		if (source == null)
		{
			return;
		}
		try
		{
			VidCover.Stop();
			VidCover.Source = null;
			VidCover.Source = source;
			if (VidCover.Visibility == Visibility.Visible)
			{
				VidCover.Play();
			}
		}
		catch
		{
		}
	}

	private void VidCover_MediaFailed(object sender, ExceptionRoutedEventArgs e)
	{
		try
		{
			VidCover.Visibility = Visibility.Collapsed;
			VidCover.Stop();
			VidCover.Source = null;
		}
		catch
		{
		}
		try
		{
			string selectedPoolName = GetSelectedPoolName();
			TxtCoverPlaceholder.Text = (string.IsNullOrEmpty(selectedPoolName) ? LocalizationService.Get("Options.PoolPage.VideoCannotPlay") : selectedPoolName);
			TxtCoverPlaceholder.Visibility = Visibility.Visible;
        HideDefaultCoverName();
		}
		catch
		{
		}
	}

	private void BtnNewPool_Click(object sender, RoutedEventArgs e)
	{
		MessageBus.Publish(new AppMessages.OpenPoolEditor("", fromMainPage: false));
	}

	private void BtnModifyPool_Click(object sender, RoutedEventArgs e)
	{
		string selectedPoolDir = GetSelectedPoolDir();
		if (string.IsNullOrEmpty(selectedPoolDir))
		{
			CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Get("Options.PoolPage.SelectPoolFirst"), LocalizationService.Get("Main.Common.Hint"), MessageBoxButton.OK, MessageBoxImage.Exclamation);
			return;
		}

		PoolWriteAccessResult accessResult = PoolProtectionService.RequireWriteAccess(
			selectedPoolDir, LocalizationService.Get("Options.PoolPage.ActionEdit"),
			Window.GetWindow((DependencyObject)(object)this));
		if (!accessResult.Allowed) return;

		MessageBus.Publish(new AppMessages.OpenPoolEditor(
			selectedPoolDir, fromMainPage: false, passwordVerified: true, access: accessResult.Access));
	}

	private void DeletePool_Click(object sender, RoutedEventArgs e)
	{
		string poolDir = GetSelectedPoolDir();
		if (string.IsNullOrEmpty(poolDir))
		{
			CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Get("Options.PoolPage.SelectPoolFirst"), LocalizationService.Get("Main.Common.Hint"), MessageBoxButton.OK, MessageBoxImage.Exclamation);
			return;
		}
		// 删除不需要密码（即使卡池设置了密码）
		string selectedPoolName = GetSelectedPoolName();
		if (CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Format("Options.PoolPage.DeleteConfirmFormat", selectedPoolName), LocalizationService.Get("Main.Common.Confirm"), MessageBoxButton.YesNo, MessageBoxImage.Question, LocalizationService.Get("Options.Common.Delete"), LocalizationService.Get("Main.Common.Cancel"), "\ue74d") != MessageBoxResult.Yes)
		{
			return;
		}
		bool deleteOk = true;
		string deleteError = "";
		ProgressDialog.Run(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Get("Options.PoolPage.DeletingTitle"), LocalizationService.Format("Options.PoolPage.DeletingBodyFormat", selectedPoolName), (Action<int, int, string> report) =>
		{
			try
			{
				DeleteDirectoryWithProgress(poolDir, report);
			}
			catch (Exception ex)
			{
				deleteOk = false;
				deleteError = ex.Message;
			}
		});
		if (!deleteOk)
		{
			CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Format("Options.PoolPage.DeleteFailedFormat", deleteError), LocalizationService.Get("Main.Common.Error"), MessageBoxButton.OK, MessageBoxImage.Hand);
			return;
		}
		if (App.LastSelectedPoolDir == poolDir)
		{
			App.LastSelectedPoolDir = "";
		}
		if (App.LastSelectedPoolName == selectedPoolName)
		{
			App.LastSelectedPoolName = "";
		}
		LoadPoolComboBox();
		try
		{
			StopGifPlayback();
		}
		catch
		{
		}
		try
		{
			VidCover.Stop();
		}
		catch
		{
		}
		_currentGifPath = "";
		GridPoolContent.ItemsSource = null;
		try
		{
			ImgCover.Source = null;
			ImgCover.Visibility = Visibility.Collapsed;
			VidCover.Source = null;
			VidCover.Visibility = Visibility.Collapsed;
		}
		catch
		{
		}
		TxtCoverPlaceholder.Text = LocalizationService.Get("Options.PoolPage.CoverPlaceholder");
		TxtCoverPlaceholder.Visibility = Visibility.Visible;
        HideDefaultCoverName();
		if (ListPools.Items.Count > 0)
		{
			ListPools.SelectedIndex = 0;
			ComboPools_SelectionChanged(null, null);
		}
		MessageBus.Publish(new AppMessages.PoolListChanged());
	}

	private void BtnExportPools_Click(object sender, RoutedEventArgs e)
	{
		if (_allPoolEntries == null || _allPoolEntries.Count == 0)
		{
			CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Get("Options.PoolPage.NoExportable"));
			return;
		}
		List<(string, string)> pools = _allPoolEntries.Select((PoolEntry p) => (Name: p.DisplayName, Dir: p.Dir)).ToList();
		ExportPoolsDialog exportPoolsDialog = new ExportPoolsDialog(pools, GetSelectedPoolDir())
		{
			Owner = Window.GetWindow((DependencyObject)(object)this)
		};
		exportPoolsDialog.ShowDialog();
	}

	private void BtnImportPools_Click(object sender, RoutedEventArgs e)
	{
		string selectedPoolDir = GetSelectedPoolDir();
		string text = ((!string.IsNullOrEmpty(selectedPoolDir)) ? Path.GetDirectoryName(selectedPoolDir) : null);
		if (string.IsNullOrEmpty(text) || !App.IsValidDirectoryPath(text))
		{
			text = App.SearchDirectories.FirstOrDefault((string d) => App.IsValidDirectoryPath(d));
		}
		if (string.IsNullOrEmpty(text) || !App.IsDirectoryWritable(text))
		{
			CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Get("Options.Common.NoWritableDir"), LocalizationService.Get("Options.PoolPage.CannotImportTitle"), MessageBoxButton.OK, MessageBoxImage.Exclamation);
			return;
		}
		ImportPoolsDialog dialog = new ImportPoolsDialog(text)
		{
			Owner = Window.GetWindow((DependencyObject)(object)this)
		};
		if (dialog.ShowDialog() != true)
		{
			return;
		}
		LoadPoolComboBox();
		if (!string.IsNullOrEmpty(dialog.FirstImportedDir))
		{
			int num = _allPoolEntries.FindIndex((PoolEntry p) => string.Equals(p.Dir, dialog.FirstImportedDir, StringComparison.OrdinalIgnoreCase));
			if (num >= 0)
			{
				ListPools.SelectedIndex = num;
			}
		}
		UpdatePoolEmptyState();
		MessageBus.Publish(new AppMessages.PoolListChanged());
	}

	private void CopyPool_Click(object sender, RoutedEventArgs e)
	{
		string srcDir = GetSelectedPoolDir();
		if (string.IsNullOrEmpty(srcDir))
		{
			CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Get("Options.PoolPage.SelectPoolFirst"), LocalizationService.Get("Main.Common.Hint"), MessageBoxButton.OK, MessageBoxImage.Exclamation);
			return;
		}

		// 复制受保护池前先验证密码；旧版保护在这里迁移。副本保持保护状态。
		PoolWriteAccessResult accessResult = PoolProtectionService.RequireWriteAccess(
			srcDir, LocalizationService.Get("Options.PoolPage.ActionCopy"),
			Window.GetWindow((DependencyObject)(object)this));
		if (!accessResult.Allowed) return;

		string selectedPoolName = GetSelectedPoolName();
		string defaultDir = Path.GetDirectoryName(srcDir) ?? "";
		CopyPoolDialog copyPoolDialog = new CopyPoolDialog(LocalizationService.Format("Options.PoolPage.CopyNameFormat", selectedPoolName), defaultDir)
		{
			Owner = Window.GetWindow((DependencyObject)(object)this)
		};
		if (copyPoolDialog.ShowDialog() != true)
		{
			return;
		}
		string poolName = copyPoolDialog.PoolName;
		string targetDir = copyPoolDialog.TargetDir;
		if (string.IsNullOrEmpty(poolName) || poolName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
		{
			CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this),
				LocalizationService.Format("Options.PoolPage.NameInvalidFormat", PoolTextRules.InvalidFileNameCharsText),
				LocalizationService.Get("Options.PoolPage.NameInvalidTitle"), MessageBoxButton.OK, MessageBoxImage.Hand);
			return;
		}
		string path = Path.GetDirectoryName(srcDir) ?? "";
		bool sameParent;
		try
		{
			sameParent = string.Equals(Path.GetFullPath(targetDir), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase);
		}
		catch
		{
			sameParent = false;
		}
		if (sameParent && string.Equals(poolName, selectedPoolName, StringComparison.OrdinalIgnoreCase))
		{
			CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Get("Options.PoolPage.NameSame"), LocalizationService.Get("Main.Common.Hint"), MessageBoxButton.OK, MessageBoxImage.Exclamation);
			return;
		}
		string destDir = Path.Combine(targetDir, poolName);
		if (Directory.Exists(destDir))
		{
			CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Get("Options.PoolPage.NameExists"), LocalizationService.Get("Main.Common.Error"), MessageBoxButton.OK, MessageBoxImage.Hand);
			return;
		}
		try
		{
			ProgressDialog.Run(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Get("Options.PoolPage.CopyingTitle"), LocalizationService.Format("Options.PoolPage.CopyingBodyFormat", selectedPoolName), (Action<int, int, string> report) =>
			{
				CopyDirectoryWithProgress(srcDir, destDir, report);
			});

			// 副本保持保护：若副本改名，则用原写凭据给副本的新名称重签。
			if (accessResult.Access != null
				&& !string.Equals(poolName, selectedPoolName, StringComparison.OrdinalIgnoreCase))
			{
				PoolProtectionError signError = PoolProtection.UpdateProtected(
					destDir, accessResult.Access, poolName, null, null, null, out string signDetail);
				if (signError != PoolProtectionError.None)
					throw new InvalidOperationException(LocalizationService.Format("PoolProtection.ResignFailedFormat", signDetail));
			}

			CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Get("Options.PoolPage.Copied_"), LocalizationService.Get("Main.Common.Success"));
			App.LastSelectedPoolDir = destDir;
			LoadPoolComboBox();
			MessageBus.Publish(new AppMessages.PoolListChanged());
		}
		catch (Exception ex)
		{
			try
			{
				if (Directory.Exists(destDir))
				{
					Directory.Delete(destDir, recursive: true);
				}
			}
			catch
			{
			}
			CustomMessageBox.Show(Window.GetWindow((DependencyObject)(object)this), LocalizationService.Format("Options.PoolPage.CopyFailedFormat", ex.Message), LocalizationService.Get("Main.Common.Error"), MessageBoxButton.OK, MessageBoxImage.Hand);
		}
	}

	private static void DeleteDirectoryWithProgress(string dir, Action<int, int, string> report)
	{
		List<string> files = new List<string>();
		List<string> subDirs = new List<string>();
		Collect(dir);
		int num = files.Count + subDirs.Count + 1;
		int num2 = 0;
		report?.Invoke(0, num, LocalizationService.Get("Options.PoolPage.ProgressDeleting"));
		foreach (string item2 in files)
		{
			try
			{
				File.SetAttributes(item2, FileAttributes.Normal);
				File.Delete(item2);
			}
			catch
			{
			}
			num2++;
			if (num2 % 8 == 0)
			{
				report?.Invoke(num2, num, LocalizationService.Get("Options.PoolPage.ProgressDeletingFiles"));
			}
		}
		foreach (string item3 in subDirs.OrderByDescending((string x) => x.Length))
		{
			try
			{
				Directory.Delete(item3, recursive: true);
			}
			catch
			{
			}
			num2++;
			if (num2 % 4 == 0)
			{
				report?.Invoke(num2, num, LocalizationService.Get("Options.PoolPage.ProgressDeletingFolder"));
			}
		}
		try
		{
			Directory.Delete(dir, recursive: true);
		}
		catch
		{
		}
		report?.Invoke(num, num, LocalizationService.Get("Options.PoolPage.ProgressDeleteDone"));
		void Collect(string d)
		{
			try
			{
				string[] files2 = Directory.GetFiles(d);
				foreach (string item in files2)
				{
					files.Add(item);
				}
				string[] directories = Directory.GetDirectories(d);
				foreach (string text in directories)
				{
					subDirs.Add(text);
					Collect(text);
				}
			}
			catch
			{
			}
		}
	}

	private static void CopyDirectoryWithProgress(string srcDir, string destDir, Action<int, int, string> report)
	{
		List<string> files = new List<string>();
		Collect(srcDir);
		int num = Math.Max(1, files.Count);
		int num2 = 0;
		report?.Invoke(0, num, LocalizationService.Get("Options.PoolPage.ProgressCopying"));
		foreach (string item2 in files)
		{
			string relativePath = Path.GetRelativePath(srcDir, item2);
			string text = Path.Combine(destDir, relativePath);
			string directoryName = Path.GetDirectoryName(text);
			if (!string.IsNullOrEmpty(directoryName))
			{
				Directory.CreateDirectory(directoryName);
			}
			File.Copy(item2, text, overwrite: true);
			num2++;
			if (num2 % 8 == 0)
			{
				report?.Invoke(num2, num, LocalizationService.Get("Options.PoolPage.ProgressCopyingFiles"));
			}
		}
		report?.Invoke(num, num, LocalizationService.Get("Options.PoolPage.ProgressCopyDone"));
		void Collect(string d)
		{
			string[] files2 = Directory.GetFiles(d);
			foreach (string item in files2)
			{
				string fileName = Path.GetFileName(item);
				// 恢复文件是写权限凭据，旧密保文件已停用；复制卡池时都不随副本带走。
				if (fileName.EndsWith(".rsrec", StringComparison.OrdinalIgnoreCase)
					|| string.Equals(fileName, "secret_qa.lock", StringComparison.OrdinalIgnoreCase))
				{
					continue;
				}
				files.Add(item);
			}
			string[] directories = Directory.GetDirectories(d);
			foreach (string d2 in directories)
			{
				Collect(d2);
			}
		}
	}

	private static void CopyDirectoryRecursive(string sourceDir, string destDir)
	{
		Directory.CreateDirectory(destDir);
		string[] files = Directory.GetFiles(sourceDir);
		foreach (string text in files)
		{
			File.Copy(text, Path.Combine(destDir, Path.GetFileName(text)), overwrite: true);
		}
		string[] directories = Directory.GetDirectories(sourceDir);
		foreach (string text2 in directories)
		{
			CopyDirectoryRecursive(text2, Path.Combine(destDir, Path.GetFileName(text2)));
		}
	}

	private void StartGifPlayback(string path)
	{
		//IL_0079: Unknown result type (might be due to invalid IL or missing references)
		//IL_007e: Unknown result type (might be due to invalid IL or missing references)
		//IL_00a1: Expected Obj, but got Unknown
		StopGifPlayback();
		try
		{
			_gifDecoder = ImageHelper.LoadGifFromFile(path);
			if (_gifDecoder != null && _gifDecoder.Frames.Count != 0)
			{
				_gifFrameIndex = 0;
				ImgCover.Source = _gifDecoder.Frames[0];
				if (_gifDecoder.Frames.Count > 1)
				{
					_gifTimer = new DispatcherTimer
					{
						Interval = GetFrameDelay(_gifDecoder.Frames[0])
					};
					_gifTimer.Tick += GifTimer_Tick;
					_gifTimer.Start();
				}
			}
		}
		catch
		{
			BitmapSource source = ImageHelper.LoadBitmapFromFile(path);
			ImgCover.Source = source;
		}
	}

	private void StopGifPlayback()
	{
		if (_gifTimer != null)
		{
			_gifTimer.Stop();
			_gifTimer.Tick -= GifTimer_Tick;
			_gifTimer = null;
		}
		_gifDecoder = null;
		_gifFrameIndex = 0;
	}

	private void GifTimer_Tick(object sender, EventArgs e)
	{
		if (_gifDecoder != null && _gifDecoder.Frames.Count != 0)
		{
			_gifFrameIndex = (_gifFrameIndex + 1) % _gifDecoder.Frames.Count;
			ImgCover.Source = _gifDecoder.Frames[_gifFrameIndex];
			if (_gifTimer != null)
			{
				_gifTimer.Interval = GetFrameDelay(_gifDecoder.Frames[_gifFrameIndex]);
			}
		}
	}

	private TimeSpan GetFrameDelay(BitmapFrame frame)
	{
		try
		{
			if (frame.Metadata is BitmapMetadata bitmapMetadata)
			{
				object query = bitmapMetadata.GetQuery("/grctlext/Delay");
				if (query != null)
				{
					int num = Convert.ToInt32(query);
					int num2 = num * 10;
					if (num2 < 20)
					{
						num2 = 100;
					}
					return TimeSpan.FromMilliseconds(num2);
				}
			}
		}
		catch
		{
		}
		return TimeSpan.FromMilliseconds(100L);
	}

}
