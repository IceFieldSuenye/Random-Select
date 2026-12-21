using System.Collections.Generic;

namespace RandomDrawer.Messaging
{
    public enum DrawResultDisplayMode
    {
        Text,
        List,
        CardGrid
    }

    public static class AppMessages
    {
        /// <summary>打开卡池封面编辑页。</summary>
        public sealed class OpenCoverEditor
        {
            public string PoolDir { get; }
            public string CoverPath { get; }
            /// <summary>已验密的受保护池写凭据；未保护池为 null。</summary>
            public PoolWriteAccess? Access { get; }

            public OpenCoverEditor(string poolDir, string coverPath, PoolWriteAccess? access = null)
            {
                PoolDir = poolDir ?? "";
                CoverPath = coverPath ?? "";
                Access = access;
            }
        }

        /// <summary>
        /// 封面编辑页结束：
        /// CoverPath = 底图（原封面，或本次新导入的图片 / 视频）；
        /// OverlayPath = 本次合成出来的透明批注层（视频没有，为空表示清除旧批注）。
        /// </summary>
        public sealed class CoverEditorFinished
        {
            public string CoverPath { get; }
            public string OverlayPath { get; }
            /// <summary>发起这次编辑的卡池目录（空 = 新建卡池）。用来避免多个页面互相处理结果。</summary>
            public string PoolDir { get; }
            public bool Saved { get; }

            /// <summary>是否「模糊并应用到主界面背景」。</summary>
            public bool BlurBackground { get; }

            /// <summary>是否「圆角封面」。</summary>
            public bool RoundCover { get; }

            /// <summary>3.38：本次保存的是「默认封面 + 批注」—— 卡池没有自己的封面文件，只写批注层。</summary>
            public bool UseDefaultCover { get; }

            public CoverEditorFinished(string coverPath, bool saved, bool blurBackground = false,
                bool roundCover = false, string overlayPath = "", string poolDir = "",
                bool useDefaultCover = false)
            {
                CoverPath = coverPath ?? "";
                OverlayPath = overlayPath ?? "";
                PoolDir = poolDir ?? "";
                Saved = saved;
                BlurBackground = blurBackground;
                RoundCover = roundCover;
                UseDefaultCover = useDefaultCover;
            }
        }
        public sealed class NavigateTo
        {
            public string PageKey { get; }
            public NavigateTo(string pageKey) { PageKey = pageKey ?? ""; }
        }

        public sealed class NavigateBack { }

        public sealed class PageActivated
        {
            public string PageKey { get; }
            public PageActivated(string pageKey) { PageKey = pageKey ?? ""; }
        }

        public sealed class PoolListChanged { }

        public sealed class CurrentPoolChanged
        {
            public string PoolDir { get; }
            public CurrentPoolChanged(string poolDir) { PoolDir = poolDir ?? ""; }
        }

        public sealed class MusicSettingsChanged { }

        /// <summary>
        /// 3.82.0-Snapshot-9：当前播放的背景音乐已切换（自动切歌或用户在播放列表 / 更换音乐中选取）。
        /// Path 为相对资源目录的路径，空串表示没有曲目。
        /// </summary>
        public sealed class CurrentMusicChanged
        {
            public string Path { get; }
            public CurrentMusicChanged(string path) { Path = path ?? ""; }
        }

        public sealed class HistorySettingsChanged { }
        public sealed class UiOptionsChanged { }

        /// <summary>特殊挑战的开关或完成状态变了：主界面启停、标题刷新、选项页同步。</summary>
        public sealed class LolChanged { }

        /// <summary>
        /// 当前卡池封面视频是否有声音（true = 正在播放带声音的封面视频）。
        /// 主界面在视频出画面（MediaOpened）后发布，用于临时静音 / 恢复背景音乐。
        /// </summary>
        public sealed class PoolCoverAudioChanged
        {
            public bool HasAudio { get; }
            public PoolCoverAudioChanged(bool hasAudio) { HasAudio = hasAudio; }
        }

        /// <summary>卡池音频相关设置变了（视频有声时静音 / 是否启用卡池独立音频）。</summary>
        public sealed class PoolAudioSettingsChanged { }

        public sealed class OpenPoolEditor
        {
            public string PoolDir { get; }
            /// <summary>是否从主界面右键菜单进入（只有主界面使用「从下往上淡入」动画）。</summary>
            public bool FromMainPage { get; }
            /// <summary>旧字段：兼容旧调用方；实际写权限以 Access 为准。</summary>
            public bool PasswordVerified { get; }
            /// <summary>已验密的受保护池写凭据；未保护池为 null。</summary>
            public PoolWriteAccess? Access { get; }
            public OpenPoolEditor(string poolDir, bool fromMainPage = true, bool passwordVerified = false,
                PoolWriteAccess? access = null)
            {
                PoolDir = poolDir ?? "";
                FromMainPage = fromMainPage;
                PasswordVerified = passwordVerified;
                Access = access;
            }
        }

        public sealed class OpenAdvancedGacha
        {
            public string PoolDir { get; }
            public Dictionary<string, List<string>> CategoryMap { get; }
            public GachaSettings InitialSettings { get; }
            public bool HasCustomColors { get; }
            /// <summary>已验密的受保护池写凭据；未保护池为 null。</summary>
            public PoolWriteAccess? Access { get; }

            public OpenAdvancedGacha(string poolDir, Dictionary<string, List<string>> map, GachaSettings initial,
                bool hasCustomColors = false, PoolWriteAccess? access = null)
            {
                PoolDir = poolDir ?? "";
                CategoryMap = map ?? new Dictionary<string, List<string>>();
                InitialSettings = initial;
                HasCustomColors = hasCustomColors;
                Access = access;
            }
        }

        public sealed class AdvancedGachaFinished
        {
            public string PoolDir { get; }
            public bool Saved { get; }
            public GachaSettings Result { get; }

            public AdvancedGachaFinished(string poolDir, bool saved, GachaSettings result)
            {
                PoolDir = poolDir ?? "";
                Saved = saved;
                Result = result;
            }
        }

        public sealed class OpenMultiSelect
        {
            public List<string> AllItems { get; }
            public List<string> PreSelected { get; }
            public string Title { get; }
            public int MaxSelection { get; }

            public OpenMultiSelect(List<string> allItems, List<string> preSelected, string title, int maxSelection)
            {
                AllItems = allItems ?? new List<string>();
                PreSelected = preSelected ?? new List<string>();
                Title = title ?? "";
                MaxSelection = maxSelection;
            }
        }

        public sealed class MultiSelectFinished
        {
            public List<string> SelectedItems { get; }
            public bool Ok { get; }

            public MultiSelectFinished(List<string> selected, bool ok)
            {
                SelectedItems = selected ?? new List<string>();
                Ok = ok;
            }
        }

        public sealed class OpenCelebrationUpSelector
        {
            public List<string> AllItems { get; }
            public string CurrentMainUp { get; }
            public List<string> CurrentSubUps { get; }

            public OpenCelebrationUpSelector(List<string> allItems, string currentMainUp, List<string> currentSubUps)
            {
                AllItems = allItems ?? new List<string>();
                CurrentMainUp = currentMainUp ?? "";
                CurrentSubUps = currentSubUps ?? new List<string>();
            }
        }

        public sealed class CelebrationUpFinished
        {
            public bool Ok { get; }
            public string MainUp { get; }
            public List<string> SubUps { get; }

            public CelebrationUpFinished(bool ok, string mainUp, List<string> subUps)
            {
                Ok = ok;
                MainUp = mainUp ?? "";
                SubUps = subUps ?? new List<string>();
            }
        }

        public sealed class OpenPersonalization
        {
            public List<string> ObjectNames { get; }
            public List<string> OtherColumnHeaders { get; }
            public Dictionary<string, Dictionary<string, string>> OtherValues { get; }
            public PersonalizationSettings InitialSettings { get; }
            public string PoolDir { get; }
            /// <summary>已验密的受保护池写凭据；未保护池为 null。</summary>
            public PoolWriteAccess? Access { get; }

            public OpenPersonalization(
                List<string> objectNames,
                List<string> otherColumnHeaders,
                Dictionary<string, Dictionary<string, string>> otherValues,
                PersonalizationSettings initialSettings,
                string poolDir,
                PoolWriteAccess? access = null)
            {
                ObjectNames = objectNames ?? new List<string>();
                OtherColumnHeaders = otherColumnHeaders ?? new List<string>();
                OtherValues = otherValues ?? new Dictionary<string, Dictionary<string, string>>();
                InitialSettings = initialSettings;
                PoolDir = poolDir ?? "";
                Access = access;
            }
        }

        public sealed class PersonalizationFinished
        {
            public bool Ok { get; }
            public PersonalizationSettings Settings { get; }

            public PersonalizationFinished(bool ok, PersonalizationSettings settings)
            {
                Ok = ok;
                Settings = settings;
            }
        }

        public sealed class OpenDrawAnimation
        {
            public List<DrawResultData> Items { get; }
            public string PoolDir { get; }
            public int Count { get; }
            public PersonalizationSettings Settings { get; }
            public HighlightConfig Highlight { get; }
            public DrawResultDisplayMode DisplayMode { get; }
            public bool IsSingleDraw { get; }

            public OpenDrawAnimation(
                List<DrawResultData> items, string poolDir, int count,
                PersonalizationSettings settings, HighlightConfig highlight,
                DrawResultDisplayMode displayMode, bool isSingleDraw)
            {
                Items = items ?? new List<DrawResultData>();
                PoolDir = poolDir ?? "";
                Count = count;
                Settings = settings;
                Highlight = highlight;
                DisplayMode = displayMode;
                IsSingleDraw = isSingleDraw;
            }
        }

        public sealed class OpenDrawResultPage
        {
            public List<DrawResultData> Items { get; }
            public string PoolDir { get; }
            public int LastDrawCount { get; }
            public PersonalizationSettings Settings { get; }
            public HighlightConfig Highlight { get; }
            public DrawResultDisplayMode DisplayMode { get; }

            /// <summary>
            /// 3.77.0-snapshot-17：实际抽取总次数（无限次抽取被截断时大于 Items.Count）。
            /// 普通抽取传 0，结果页回退为 Items.Count。
            /// </summary>
            public long TotalDrawn { get; }

            /// <summary>3.81.2-Snapshot-1：发布时的历史记录开关快照，用于结果页提示“离开后无法恢复”。</summary>
            public bool HistoryDisabled { get; }

            public OpenDrawResultPage(
                List<DrawResultData> items,
                string poolDir,
                int lastDrawCount,
                PersonalizationSettings settings,
                HighlightConfig highlight,
                DrawResultDisplayMode displayMode = DrawResultDisplayMode.CardGrid,
                long totalDrawn = 0,
                bool historyDisabled = false)
            {
                Items = items ?? new List<DrawResultData>();
                PoolDir = poolDir ?? "";
                LastDrawCount = lastDrawCount;
                Settings = settings;
                Highlight = highlight;
                DisplayMode = displayMode;
                TotalDrawn = totalDrawn;
                HistoryDisabled = historyDisabled;
            }
        }

        public sealed class DrawResultPageContinueDraw
        {
            public int DrawCount { get; }
            public DrawResultPageContinueDraw(int count) { DrawCount = count; }
        }

        public sealed class DrawResultPageClosed { }
    }

    public class DrawResultData
    {
        public int Index { get; set; }
        public string ObjectName { get; set; } = "";
        public string ObjectHeader { get; set; } = LocalizationService.Get("Common.ObjectHeader");
        public string ColorHex { get; set; } = "";
        public List<string> OtherFields { get; set; } = new List<string>();
        public List<string> OtherHeaders { get; set; } = new List<string>();
        public string Category { get; set; } = "";
        public string AvatarPath { get; set; } = "";
        public string IllustrationPath { get; set; } = "";
    }
}
