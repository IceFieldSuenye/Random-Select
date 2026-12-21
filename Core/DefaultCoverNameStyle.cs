using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace RandomDrawer
{
    /// <summary>
    /// 默认封面上卡池名称的统一排版。
    /// 主界面、选项页封面预览、新建 / 编辑卡池页和封面编辑页的批注底图共用这一组比例：
    /// 字号、最大宽度、边距与阴影都按默认封面的实际显示宽度缩放，避免同一名称在不同位置
    /// 出现大小、颜色或阴影不一致。
    /// </summary>
    public static class DefaultCoverNameStyle
    {
        /// <summary>字号占封面显示宽度的比例。</summary>
        public const double FontSizeRatio = 0.04;
        /// <summary>名称最大宽度占封面显示宽度的比例。</summary>
        public const double MaxWidthRatio = 0.75;
        /// <summary>名称左右上下留白占封面显示宽度的比例。</summary>
        public const double MarginRatio = 0.025;
        /// <summary>白色阴影虚化半径占封面显示宽度的比例。</summary>
        public const double ShadowBlurRatio = 0.01;
        /// <summary>最小字号：极小的预览不再继续缩小，避免文字无法辨认。</summary>
        public const double MinFontSize = 8.0;
        /// <summary>白色阴影不透明度。</summary>
        public const double ShadowOpacity = 0.9;

        private static readonly SolidColorBrush TextBrush = CreateTextBrush();

        private static SolidColorBrush CreateTextBrush()
        {
            var brush = new SolidColorBrush(Color.FromRgb(0x33, 0x33, 0x33));
            brush.Freeze();
            return brush;
        }

        /// <summary>默认封面按 Uniform 缩放后，在实际显示区域中的画面宽度。</summary>
        public static double GetDisplayedWidth(double hostWidth, double hostHeight,
            double contentWidth, double contentHeight)
        {
            if (hostWidth <= 0 || hostHeight <= 0) return 0;
            if (contentWidth <= 0 || contentHeight <= 0) return hostWidth;
            double scale = Math.Min(hostWidth / contentWidth, hostHeight / contentHeight);
            return contentWidth * scale;
        }

        public static double GetFontSize(double coverWidth)
        {
            return Math.Max(MinFontSize, coverWidth * FontSizeRatio);
        }

        private static double GetShadowBlur(double coverWidth)
        {
            return Math.Max(1.0, coverWidth * ShadowBlurRatio);
        }

        /// <summary>按默认封面的显示宽度套用统一文字样式。</summary>
        public static void Apply(TextBlock target, double coverWidth)
        {
            if (target == null) return;
            double width = Math.Max(1.0, coverWidth);
            target.FontSize = GetFontSize(width);
            target.FontWeight = FontWeights.Bold;
            target.Foreground = TextBrush;
            target.HorizontalAlignment = HorizontalAlignment.Center;
            target.VerticalAlignment = VerticalAlignment.Center;
            target.TextAlignment = TextAlignment.Center;
            target.TextWrapping = TextWrapping.Wrap;
            target.MaxWidth = width * MaxWidthRatio;
            target.Margin = new Thickness(width * MarginRatio);
            target.Effect = new DropShadowEffect
            {
                Color = Colors.White,
                BlurRadius = GetShadowBlur(width),
                ShadowDepth = 0,
                Opacity = ShadowOpacity
            };
        }

        /// <summary>按宿主区域与默认封面原始尺寸计算实际显示宽度，再套用统一文字样式。</summary>
        public static void Apply(TextBlock target, double hostWidth, double hostHeight,
            double contentWidth, double contentHeight)
        {
            if (target == null) return;
            double width = GetDisplayedWidth(hostWidth, hostHeight, contentWidth, contentHeight);
            if (width <= 0) return;
            Apply(target, width);
        }

        /// <summary>把卡池名按统一排版渲染成与默认封面同尺寸的透明位图（封面编辑页使用）。</summary>
        public static BitmapSource BuildNameOverlay(BitmapSource baseBmp, string poolName)
        {
            try
            {
                if (baseBmp == null) return null;
                int w = Math.Max(16, baseBmp.PixelWidth);
                int h = Math.Max(16, baseBmp.PixelHeight);

                var text = new TextBlock { Text = poolName ?? "" };
                Apply(text, w);

                var host = new Grid { Width = w, Height = h };
                host.Children.Add(text);
                host.Measure(new Size(w, h));
                host.Arrange(new Rect(0, 0, w, h));
                host.UpdateLayout();

                var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(host);
                rtb.Freeze();
                return rtb;
            }
            catch { return null; }
        }
    }
}
