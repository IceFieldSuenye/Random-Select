using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace RandomDrawer
{
    /// <summary>
    /// 全局「省略号完整提示」：任何被截断（显示省略号）的 TextBlock，
    /// 鼠标悬浮时用 HintBubble 显示完整文本，样式与选项页「?」气泡一致。
    /// 安装一次（主窗口），所有页面内的 TextBlock 都会自动生效。
    /// </summary>
    public static class EllipsisHint
    {
        private static Window _window;
        private static HintBubble _bubble;
        private static TextBlock _target;
        private static Point _lastMouse;
        private static bool _installed;

        /// <summary>在窗口上安装全局悬浮提示。重复调用无副作用。</summary>
        public static void Install(Window window)
        {
            if (window == null || _installed) return;
            _installed = true;
            _window = window;
            _bubble = new HintBubble(window, "");
            window.AddHandler(UIElement.MouseMoveEvent, new MouseEventHandler(OnMouseMove), true);
            window.AddHandler(UIElement.MouseLeaveEvent, new MouseEventHandler(OnMouseLeave), true);
            window.AddHandler(UIElement.PreviewMouseDownEvent, new MouseButtonEventHandler(OnMouseDown), true);
            window.AddHandler(UIElement.PreviewMouseWheelEvent, new MouseWheelEventHandler(OnMouseWheel), true);
        }

        private static void OnMouseMove(object sender, MouseEventArgs e)
        {
            if (_window == null || _bubble == null) return;
            Point pos = e.GetPosition(_window);
            if (Math.Abs(pos.X - _lastMouse.X) < 2.0 && Math.Abs(pos.Y - _lastMouse.Y) < 2.0) return;
            _lastMouse = pos;

            TextBlock block = FindTextBlock(e.OriginalSource as DependencyObject);
            if (block == null || !IsClipped(block))
            {
                Hide();
                return;
            }

            if (!ReferenceEquals(block, _target))
            {
                _target = block;
                _bubble.Text = block.Text;
            }
            _bubble.Show(e.GetPosition(block));
        }

        private static void OnMouseLeave(object sender, MouseEventArgs e) => Hide();

        private static void OnMouseDown(object sender, MouseButtonEventArgs e) => Hide();

        private static void OnMouseWheel(object sender, MouseWheelEventArgs e) => Hide();

        private static void Hide()
        {
            _target = null;
            _bubble?.Hide();
        }

        /// <summary>从命中的元素向上找最近的 TextBlock（兼容 Run / 模板内部元素）。</summary>
        private static TextBlock FindTextBlock(DependencyObject source)
        {
            for (int i = 0; i < 24 && source != null; i++)
            {
                if (source is TextBlock block) return block;
                if (source is Run run) source = run.Parent;
                if (source == null) return null;
                source = VisualTreeHelper.GetParent(source) ?? LogicalTreeHelper.GetParent(source);
            }
            return null;
        }

        /// <summary>TextBlock 当前显示的内容是否被截断（省略号）。</summary>
        private static bool IsClipped(TextBlock block)
        {
            if (block == null || string.IsNullOrEmpty(block.Text)) return false;
            if (block.TextTrimming == TextTrimming.None) return false;
            if (block.ActualWidth <= 0.0) return false;
            try
            {
                double pixelsPerDip = VisualTreeHelper.GetDpi(block).PixelsPerDip;
                var formatted = new FormattedText(
                    block.Text,
                    CultureInfo.CurrentUICulture,
                    FlowDirection.LeftToRight,
                    new Typeface(block.FontFamily, block.FontStyle, block.FontWeight, block.FontStretch),
                    block.FontSize,
                    Brushes.Black,
                    pixelsPerDip);

                if (block.TextWrapping == TextWrapping.NoWrap)
                {
                    return formatted.WidthIncludingTrailingWhitespace > block.ActualWidth + 1.5;
                }

                formatted.MaxTextWidth = Math.Max(1.0, block.ActualWidth);
                return formatted.Height > block.ActualHeight + 1.5;
            }
            catch
            {
                return false;
            }
        }
    }
}