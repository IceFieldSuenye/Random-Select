using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace RandomDrawer
{
    /// <summary>
    /// "未保存修改" 场景下用户的选择。
    /// </summary>
    public enum UnsavedChoice
    {
        /// <summary>取消本次操作（不离开、不放弃）。</summary>
        Cancel,
        /// <summary>放弃修改并离开。</summary>
        Discard,
        /// <summary>保留修改，不离开。</summary>
        Keep
    }

    /// <summary>
    /// 「保存 / 不保存 / 取消」三选：有未保存修改时离开页面用。
    /// </summary>
    public enum SaveChoice
    {
        /// <summary>取消本次操作，留在当前页面。</summary>
        Cancel,
        /// <summary>不保存，直接离开。</summary>
        Discard,
        /// <summary>先保存，保存成功后再离开。</summary>
        Save
    }

    public partial class CustomMessageBox : FloatingDialogBase
    {
        public CustomMessageBox()
        {
            InitializeComponent();
        }

        private MessageBoxResult _result = MessageBoxResult.OK;

        /// <summary>去掉消息首尾空白、去掉空行，避免弹窗里出现多余的空行。</summary>
        private static string NormalizeMessage(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            text = text.Replace("\r\n", "\n").Replace("\r", "\n").Trim();
            // 所有弹窗统一去掉空行，正文更紧凑
            while (text.Contains("\n\n")) text = text.Replace("\n\n", "\n");
            return text;
        }

        public static MessageBoxResult Show(Window owner, string message, string title = null,
            MessageBoxButton button = MessageBoxButton.OK, MessageBoxImage image = MessageBoxImage.Information,
            string yesText = null, string noText = null, string yesIcon = null, string noIcon = null)
        {
            var msgBox = new CustomMessageBox();
            msgBox.Title = title ?? LocalizationService.Get("Dialogs.Common.Title.Info");
            msgBox.Owner = owner;

            msgBox.TxtMessage.Text = NormalizeMessage(message);

            if (image == MessageBoxImage.None)
            {
                msgBox.TxtIcon.Visibility = Visibility.Collapsed;
            }

            switch (image)
            {
                case MessageBoxImage.Error:
                    msgBox.TxtIcon.Text = "\uEA39";
                    msgBox.TxtIcon.Foreground = ThemeManager.GetThemedBrushFromHex("#D32F2F");
                    break;
                case MessageBoxImage.Warning:
                    msgBox.TxtIcon.Text = "\uE7BA";
                    msgBox.TxtIcon.Foreground = ThemeManager.GetThemedBrushFromHex("#F57C00");
                    break;
                case MessageBoxImage.Question:
                    msgBox.TxtIcon.Text = "\uE9CE";
                    msgBox.TxtIcon.Foreground = ThemeManager.GetThemedBrushFromHex("#0078D7");
                    break;
                default:
                    msgBox.TxtIcon.Text = "\uE946";
                    msgBox.TxtIcon.Foreground = ThemeManager.GetThemedBrushFromHex("#0078D7");
                    break;
            }

            // 核心修复：调换按钮位置，"否/取消"在左，"是/确定"在右
            switch (button)
            {
                case MessageBoxButton.OK:
                    msgBox.AddButton(LocalizationService.Get("Dialogs.Common.Ok"), MessageBoxResult.OK, true, yesIcon);
                    break;
                case MessageBoxButton.OKCancel:
                    msgBox.AddButton(LocalizationService.Get("Dialogs.Common.Cancel"), MessageBoxResult.Cancel, false, noIcon);
                    msgBox.AddButton(LocalizationService.Get("Dialogs.Common.Ok"), MessageBoxResult.OK, true, yesIcon);
                    break;
                case MessageBoxButton.YesNo:
                    msgBox.AddButton(string.IsNullOrWhiteSpace(noText) ? LocalizationService.Get("Dialogs.Common.Cancel") : noText, MessageBoxResult.No, false, noIcon);
                    msgBox.AddButton(string.IsNullOrWhiteSpace(yesText) ? LocalizationService.Get("Dialogs.Common.Ok") : yesText, MessageBoxResult.Yes, true, yesIcon);
                    break;
                case MessageBoxButton.YesNoCancel:
                    msgBox.AddButton(string.IsNullOrWhiteSpace(noText) ? LocalizationService.Get("Dialogs.Common.Cancel") : noText, MessageBoxResult.No, false, noIcon);
                    msgBox.AddButton(LocalizationService.Get("Dialogs.Common.Cancel"), MessageBoxResult.Cancel, false, noIcon);
                    msgBox.AddButton(string.IsNullOrWhiteSpace(yesText) ? LocalizationService.Get("Dialogs.Common.Ok") : yesText, MessageBoxResult.Yes, true, yesIcon);
                    break;
            }

            // ★ 右上角 ✕ 关闭时的返回值：只有「确定」这一种按钮等价于确认，
            //   其余（取消 / 是否 / 是-否-取消）一律按「未确认」处理，
            //   否则调用方会把「关掉弹窗」误当成「点了确定」。
            msgBox._result = button == MessageBoxButton.OK
                ? MessageBoxResult.OK
                : (button == MessageBoxButton.YesNo ? MessageBoxResult.No : MessageBoxResult.Cancel);

            msgBox.ShowDialog();
            return msgBox._result;
        }

        /// <summary>带「不再提示」复选框的提示框。</summary>
        public static MessageBoxResult ShowWithCheckbox(Window owner, string message, string title,
            string checkboxText, out bool isChecked, MessageBoxImage image = MessageBoxImage.Information)
        {
            var msgBox = new CustomMessageBox();
            msgBox.Title = title ?? LocalizationService.Get("Dialogs.Common.Title.Info");
            msgBox.Owner = owner;

            msgBox.TxtMessage.Text = NormalizeMessage(message);

            switch (image)
            {
                case MessageBoxImage.Error:
                    msgBox.TxtIcon.Text = "\uEA39";
                    msgBox.TxtIcon.Foreground = ThemeManager.GetThemedBrushFromHex("#D32F2F");
                    break;
                case MessageBoxImage.Warning:
                    msgBox.TxtIcon.Text = "\uE7BA";
                    msgBox.TxtIcon.Foreground = ThemeManager.GetThemedBrushFromHex("#F57C00");
                    break;
                case MessageBoxImage.Question:
                    msgBox.TxtIcon.Text = "\uE9CE";
                    msgBox.TxtIcon.Foreground = ThemeManager.GetThemedBrushFromHex("#0078D7");
                    break;
                case MessageBoxImage.None:
                    msgBox.TxtIcon.Visibility = Visibility.Collapsed;
                    break;
                default:
                    msgBox.TxtIcon.Text = "\uE946";
                    msgBox.TxtIcon.Foreground = ThemeManager.GetThemedBrushFromHex("#0078D7");
                    break;
            }

            msgBox.ChkDontAsk.Content = checkboxText;
            msgBox.ChkDontAsk.Visibility = Visibility.Visible;
            msgBox.ChkDontAsk.IsChecked = false;

            msgBox.AddButton(LocalizationService.Get("Dialogs.Common.Ok"), MessageBoxResult.OK, true);
            msgBox.ShowDialog();
            isChecked = msgBox.ChkDontAsk.IsChecked == true;
            return msgBox._result;
        }

        /// <summary>
        /// 3.81：带「不再提示」复选框的确认框（左侧取消、右侧继续）。
        /// 与 <see cref="ShowWithCheckbox"/> 的区别：那个只有「确定」，这里能取消。
        /// </summary>
        public static MessageBoxResult ShowConfirmWithCheckbox(Window owner, string message, string title,
            string checkboxText, string yesText, string noText, out bool isChecked,
            MessageBoxImage image = MessageBoxImage.Question)
        {
            var msgBox = new CustomMessageBox();
            msgBox.Title = title ?? LocalizationService.Get("Dialogs.Common.Title.Info");
            msgBox.Owner = owner;

            msgBox.TxtMessage.Text = NormalizeMessage(message);

            switch (image)
            {
                case MessageBoxImage.Warning:
                    msgBox.TxtIcon.Text = "\uE7BA";
                    msgBox.TxtIcon.Foreground = ThemeManager.GetThemedBrushFromHex("#F57C00");
                    break;
                case MessageBoxImage.None:
                    msgBox.TxtIcon.Visibility = Visibility.Collapsed;
                    break;
                default:
                    msgBox.TxtIcon.Text = "\uE9CE";
                    msgBox.TxtIcon.Foreground = ThemeManager.GetThemedBrushFromHex("#0078D7");
                    break;
            }

            msgBox.ChkDontAsk.Content = checkboxText;
            msgBox.ChkDontAsk.Visibility = Visibility.Visible;
            msgBox.ChkDontAsk.IsChecked = false;

            MessageBoxResult result = MessageBoxResult.Cancel;
            msgBox.AddButton(noText, MessageBoxResult.No, false, "\uE711");
            msgBox.AddButton(yesText, MessageBoxResult.Yes, true, "\uE73E");

            msgBox.ShowDialog();
            isChecked = msgBox.ChkDontAsk.IsChecked == true;
            return msgBox._result;
        }

        /// <summary>
        /// 专用的"未保存修改"提示框。
        /// 按钮顺序：取消 → 放弃 → 保留（默认）。
        /// </summary>
        public static UnsavedChoice ShowUnsavedChanges(Window owner, string message)
        {
            var msgBox = new CustomMessageBox();
            msgBox.Title = LocalizationService.Get("Dialogs.Common.Title.Unsaved");
            msgBox.Owner = owner;

            msgBox.TxtMessage.Text = NormalizeMessage(message);

            // 警告图标（橙色）
            msgBox.TxtIcon.Text = "\uE7BA";
            msgBox.TxtIcon.Foreground = ThemeManager.GetThemedBrushFromHex("#F57C00");

            UnsavedChoice result = UnsavedChoice.Cancel;

            // ★ 按钮顺序：取消、放弃、保留（默认 = 保留）
            msgBox.AddCustomButton(LocalizationService.Get("Dialogs.Common.Cancel"), "\uE711", () => result = UnsavedChoice.Cancel, false);
            msgBox.AddCustomButton(LocalizationService.Get("Dialogs.Common.Discard"), "\uE926", () => result = UnsavedChoice.Discard, false);
            msgBox.AddCustomButton(LocalizationService.Get("Dialogs.Common.Keep"), "\uE74E", () => result = UnsavedChoice.Keep, true);

            msgBox.ShowDialog();
            return result;
        }

        /// <summary>
        /// 「保存 / 不保存 / 取消」三选提示框。
        /// 按钮顺序：取消 → 不保存 → 保存（默认）。
        /// </summary>
        public static SaveChoice ShowSaveChanges(Window owner, string message)
        {
            var msgBox = new CustomMessageBox();
            msgBox.Title = LocalizationService.Get("Dialogs.Common.Title.Unsaved");
            msgBox.Owner = owner;

            msgBox.TxtMessage.Text = NormalizeMessage(message);

            msgBox.TxtIcon.Text = "\uE7BA";
            msgBox.TxtIcon.Foreground = ThemeManager.GetThemedBrushFromHex("#F57C00");

            SaveChoice result = SaveChoice.Cancel;

            msgBox.AddCustomButton(LocalizationService.Get("Dialogs.Common.Cancel"), "\uE711", () => result = SaveChoice.Cancel, false);
            msgBox.AddCustomButton(LocalizationService.Get("Dialogs.Common.DontSave"), "\uE926", () => result = SaveChoice.Discard, false);
            msgBox.AddCustomButton(LocalizationService.Get("Dialogs.Common.Save"), "\uE74E", () => result = SaveChoice.Save, true);

            msgBox.ShowDialog();
            return result;
        }

        /// <summary>
        /// 自定义按钮文本和图标的消息框（用于“禁用动画”等特殊场景）。
        /// </summary>
        public static MessageBoxResult ShowCustom(Window owner, string message, string title,
            string yesText, string yesIcon, string noText, string noIcon,
            MessageBoxImage image = MessageBoxImage.Question, string cancelText = null)
        {
            var msgBox = new CustomMessageBox();
            msgBox.Title = title ?? LocalizationService.Get("Dialogs.Common.Title.Info");
            msgBox.Owner = owner;

            msgBox.TxtMessage.Text = NormalizeMessage(message);

            switch (image)
            {
                case MessageBoxImage.Error:
                    msgBox.TxtIcon.Text = "\uEA39";
                    msgBox.TxtIcon.Foreground = ThemeManager.GetThemedBrushFromHex("#D32F2F");
                    break;
                case MessageBoxImage.Warning:
                    msgBox.TxtIcon.Text = "\uE7BA";
                    msgBox.TxtIcon.Foreground = ThemeManager.GetThemedBrushFromHex("#F57C00");
                    break;
                case MessageBoxImage.Question:
                    msgBox.TxtIcon.Text = "\uE9CE";
                    msgBox.TxtIcon.Foreground = ThemeManager.GetThemedBrushFromHex("#0078D7");
                    break;
                default:
                    msgBox.TxtIcon.Text = "\uE946";
                    msgBox.TxtIcon.Foreground = ThemeManager.GetThemedBrushFromHex("#0078D7");
                    break;
            }

            MessageBoxResult result = MessageBoxResult.Cancel;

            // 左侧按钮（取消/否）
            if (!string.IsNullOrWhiteSpace(cancelText))
                msgBox.AddButton(cancelText, MessageBoxResult.Cancel, false, "\uE711");
            msgBox.AddCustomButton(noText, noIcon, () => result = MessageBoxResult.No, false);
            // 右侧按钮（继续/是），默认聚焦
            msgBox.AddCustomButton(yesText, yesIcon, () => result = MessageBoxResult.Yes, true);

            msgBox.ShowDialog();
            return result;
        }

        /// <summary>
        /// 3.82.2-Snapshot-10：限时确认框。超时 / 直接关闭 / 选择左按钮都返回 false；
        /// 只有用户主动选择右按钮（默认按钮）才返回 true。
        /// 用于「窗口尺寸应用后是否保留」，超时后调用方按「恢复原尺寸」处理。
        /// </summary>
        public static bool ShowTimedConfirm(Window owner, string message, string title,
            string yesText, string noText, int timeoutSeconds, out bool timedOut)
        {
            var msgBox = new CustomMessageBox
            {
                Title = title ?? LocalizationService.Get("Dialogs.Common.Title.Info"),
                Owner = owner
            };
            msgBox.TxtMessage.Text = NormalizeMessage(message);
            msgBox.TxtIcon.Text = "\uE9CE";
            msgBox.TxtIcon.Foreground = ThemeManager.GetThemedBrushFromHex("#0078D7");

            bool result = false;
            bool userChosen = false;
            bool timedOutLocal = false;

            msgBox.AddCustomButton(string.IsNullOrWhiteSpace(noText) ? LocalizationService.Get("Dialogs.Common.Cancel") : noText,
                "\uE711", () => { userChosen = true; result = false; }, false);
            msgBox.AddCustomButton(string.IsNullOrWhiteSpace(yesText) ? LocalizationService.Get("Dialogs.Common.Keep") : yesText,
                "\uE73E", () => { userChosen = true; result = true; }, true);

            var timer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(Math.Max(1, timeoutSeconds))
            };
            timer.Tick += (s, e) =>
            {
                timer.Stop();
                if (userChosen) return;
                timedOutLocal = true;
                try { msgBox.Close(); } catch { }
            };
            timer.Start();
            msgBox.ShowDialog();
            timer.Stop();

            timedOut = timedOutLocal;
            return result;
        }

        private void AddButton(string content, MessageBoxResult result, bool isDefault, string iconOverride = null)
        {
            var btn = new Button
            {
                Height = 32,
                Padding = new Thickness(12, 0, 12, 0),
                Margin = new Thickness(10, 0, 0, 0),
                IsDefault = isDefault,
                MinWidth = 90
            };

            string icon = iconOverride ?? "";
            if (string.IsNullOrEmpty(icon))
            {
                if (result == MessageBoxResult.Yes || result == MessageBoxResult.OK)
                    icon = "\uE73E"; // 勾号
                else if (result == MessageBoxResult.No || result == MessageBoxResult.Cancel)
                    icon = "\uE711"; // 叉号
            }

            var stackPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            if (!string.IsNullOrEmpty(icon))
            {
                stackPanel.Children.Add(new TextBlock
                {
                    Text = icon,
                    FontFamily = App.IconFontFamily,
                    FontSize = 13,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 6, 0)
                });
            }

            stackPanel.Children.Add(new TextBlock { Text = content, VerticalAlignment = VerticalAlignment.Center });

            btn.Content = stackPanel;
            btn.Click += (s, e) =>
            {
                _result = result;
                this.Close();
            };

            ButtonPanel.Children.Add(btn);
        }

        /// <summary>
        /// 通用的自定义按钮：图标 + 文字，点击时执行回调（由调用方自行关闭对话框）。
        /// </summary>
        private void AddCustomButton(string text, string icon, Action onClick, bool isDefault)
        {
            var btn = new Button
            {
                Height = 32,
                Padding = new Thickness(12, 0, 12, 0),
                Margin = new Thickness(10, 0, 0, 0),
                IsDefault = isDefault,
                MinWidth = 90
            };

            var stackPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };

            if (!string.IsNullOrEmpty(icon))
            {
                stackPanel.Children.Add(new TextBlock
                {
                    Text = icon,
                    FontFamily = App.IconFontFamily,
                    FontSize = 13,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 6, 0)
                });
            }

            stackPanel.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });

            btn.Content = stackPanel;
            btn.Click += (s, e) =>
            {
                onClick?.Invoke();
                this.Close();
            };

            ButtonPanel.Children.Add(btn);
        }
    }
}
