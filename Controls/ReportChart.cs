using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace RandomDrawer
{
    /// <summary>
    /// 抽取报告里的圆环占比图（3.82.0-Snapshot-4）。
    ///
    /// 只画环与中心数字；图例由页面用 <see cref="GetSliceColor"/> 取同一套配色后自行排布
    /// （支持 1 / 2 列与滚动）。纯 <see cref="DrawingContext"/> 自绘，零第三方依赖；
    /// 颜色取自主题令牌，主题切换后自动重绘；<see cref="IsHitTestVisible"/> 固定为 false。
    /// </summary>
    public sealed class ReportChart : FrameworkElement
    {
        private static readonly Typeface TextTypeface =
            new Typeface(new FontFamily("Microsoft YaHei UI, Microsoft YaHei, Segoe UI, SimSun"),
                FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

        private static readonly Typeface EmphTypeface =
            new Typeface(new FontFamily("Microsoft YaHei UI, Microsoft YaHei, Segoe UI, SimSun"),
                FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

        public ReportChart()
        {
            SnapsToDevicePixels = true;
            // 3.82.0-Snapshot-7：需要接收悬浮事件；只处理 MouseMove/MouseLeave，不处理滚轮
            IsHitTestVisible = true;
            Loaded += ChartLoaded;
            Unloaded += ChartUnloaded;
            MouseMove += ChartMouseMove;
            MouseLeave += ChartMouseLeave;
        }

        /// <summary>当前悬浮的扇区下标（-1 = 没有）。</summary>
        public int HoverIndex { get; private set; } = -1;

        /// <summary>悬浮扇区变化；参数为扇区下标，-1 表示离开。</summary>
        public event Action<int> SliceHovered;

        private void ChartMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
        {
            try
            {
                int index = HitTestSlice(e.GetPosition(this));
                if (index == HoverIndex) return;

                HoverIndex = index;
                InvalidateVisual();
                SliceHovered?.Invoke(index);
            }
            catch { }
        }

        private void ChartMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
        {
            try
            {
                if (HoverIndex < 0) return;
                HoverIndex = -1;
                InvalidateVisual();
                SliceHovered?.Invoke(-1);
            }
            catch { }
        }

        /// <summary>把鼠标位置换算成扇区下标；只在圆环厚度范围内命中。</summary>
        private int HitTestSlice(Point point)
        {
            var values = Values ?? Array.Empty<double>();
            int count = values.Count;
            if (count < 1) return -1;

            double total = 0;
            for (int i = 0; i < count; i++) total += Math.Max(0, values[i]);
            if (total <= 0) return -1;

            double w = ActualWidth, h = ActualHeight;
            if (w < 40 || h < 40) return -1;

            double radius = Math.Min(w, h) / 2.0 - 6;
            double inner = radius * 0.58;
            double dx = point.X - w / 2.0;
            double dy = point.Y - h / 2.0;
            double distance = Math.Sqrt(dx * dx + dy * dy);
            if (distance < inner || distance > radius) return -1;

            // 绘图从顶部（-90°）开始顺时针；换算成「从起点开始的累计角」
            double angle = Math.Atan2(dy, dx) * 180.0 / Math.PI;
            double fromStart = (angle + 90 + 360) % 360;

            double progress = Clamp01(Progress);
            double acc = 0;
            for (int i = 0; i < count; i++)
            {
                double sweep = Math.Max(0, values[i]) / total * 360.0 * progress;
                if (fromStart >= acc && fromStart < acc + sweep) return i;
                acc += sweep;
            }
            return -1;
        }

        /// <summary>各段数值（次数）。段数 = 全部对象，不再合并「其它」。</summary>
        public IReadOnlyList<double> Values { get; set; } = Array.Empty<double>();

        /// <summary>圆环中心的说明文字（例如「共 345 次抽取」）。</summary>
        public string CenterCaption { get; set; } = "";

        /// <summary>绘制进度 0~1，动画直接驱动它重绘。</summary>
        public static readonly DependencyProperty ProgressProperty =
            DependencyProperty.Register(nameof(Progress), typeof(double), typeof(ReportChart),
                new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));

        public double Progress
        {
            get => (double)GetValue(ProgressProperty);
            set => SetValue(ProgressProperty, value);
        }

        /// <summary>入场动画：进度 0 → 1；禁用动画或低配模式直接给终值。</summary>
        public void PlayEntrance()
        {
            try
            {
                Progress = 1;
                if (App.IsAnimationDisabled || App.LowEndMode)
                {
                    BeginAnimation(ProgressProperty, null);
                    return;
                }

                var anim = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(240))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                BeginAnimation(ProgressProperty, anim);
            }
            catch { }
        }

        /// <summary>导出长图前固定为终态，避免动画中途截到半截图。</summary>
        public void ForceComplete()
        {
            try
            {
                BeginAnimation(ProgressProperty, null);
                Progress = 1;
                InvalidateVisual();
            }
            catch { }
        }

        /// <summary>
        /// 取第 index 段的颜色（图例与圆环共用）。按段数均匀分布色相，首段用主题主色，
        /// 保证同一个元素在圆环与图例里颜色一致。
        /// </summary>
        public static Color GetSliceColor(int index, int count)
        {
            Color accent = GetColor("Fl_0078D7", Color.FromRgb(0x00, 0x78, 0xD7));
            if (count <= 1 || index <= 0) return accent;

            double baseHue = HueOf(accent);
            double hue = (baseHue + index * 360.0 / Math.Max(1, count)) % 360.0;
            double luminance = ThemeManager.IsDark ? 0.62 : 0.50;
            return FromHsl(hue, 0.58, luminance);
        }

        private void ChartLoaded(object sender, RoutedEventArgs e)
        {
            ThemeManager.ThemeChanged -= OnThemeChanged;
            ThemeManager.ThemeChanged += OnThemeChanged;
        }

        private void ChartUnloaded(object sender, RoutedEventArgs e)
        {
            ThemeManager.ThemeChanged -= OnThemeChanged;
        }

        private void OnThemeChanged(object sender, EventArgs e)
        {
            try { InvalidateVisual(); } catch { }
        }

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            try
            {
                double w = ActualWidth;
                double h = ActualHeight;
                if (w < 40 || h < 40 || dc == null) return;

                DrawDonut(dc, w, h);
            }
            catch
            {
                // 自绘控件绝不把异常抛到布局线程：任何异常都只是这一帧画不出来
            }
        }

        private void DrawDonut(DrawingContext dc, double w, double h)
        {
            var values = Values ?? Array.Empty<double>();
            int count = values.Count;

            double total = 0;
            for (int i = 0; i < count; i++) total += Math.Max(0, values[i]);
            // 最低 1 条记录（1 次抽取）即可生成饼图；总量为 0 时才显示数据不足
            if (count < 1 || total < 1)
            {
                DrawEmpty(dc, w, h);
                return;
            }

            double radius = Math.Min(w, h) / 2.0 - 6;
            if (radius < 24) { DrawEmpty(dc, w, h); return; }

            double centerX = w / 2.0;
            double centerY = h / 2.0;
            double inner = radius * 0.58;
            double progress = Clamp01(Progress);

            double angle = -90;
            Geometry hoverGeometry = null;
            for (int i = 0; i < count; i++)
            {
                double value = Math.Max(0, values[i]);
                if (value <= 0) continue;

                double sweep = value / total * 360.0 * progress;
                if (sweep <= 0.05) continue;

                double from = angle;
                double to = angle + sweep;
                var brush = new SolidColorBrush(GetSliceColor(i, count));

                Geometry geometry;
                if (to - from >= 359.9)
                {
                    geometry = new CombinedGeometry(
                        GeometryCombineMode.Exclude,
                        new EllipseGeometry(new Point(centerX, centerY), radius, radius),
                        new EllipseGeometry(new Point(centerX, centerY), inner, inner));
                }
                else
                {
                    geometry = BuildRingSlice(centerX, centerY, radius, inner, from, to);
                }

                dc.DrawGeometry(brush, null, geometry);
                if (i == HoverIndex) hoverGeometry = geometry;

                angle = to;
            }

            // 3.82.0-Snapshot-7：悬浮扇区加高亮边界（白色 2px，深浅主题都可见）
            if (hoverGeometry != null)
            {
                var hoverPen = new Pen(new SolidColorBrush(Colors.White), 2);
                dc.DrawGeometry(null, hoverPen, hoverGeometry);
            }

            // 中心数字与说明
            var titleBrush = GetBrush("Ui.TitleText", Colors.Black);
            var captionBrush = GetBrush("Fg_888888", Colors.Gray);
            double totalSize = total >= 100000 ? 18 : (total >= 10000 ? 20 : 24);
            DrawText(dc, FormatNumber(total), totalSize, titleBrush,
                new Point(centerX - radius + 4, centerY - 12), radius * 2 - 8,
                TextAlignment.Center, TextTrimming.None, EmphTypeface);

            if (!string.IsNullOrEmpty(CenterCaption))
            {
                DrawText(dc, CenterCaption, 11, captionBrush,
                    new Point(centerX - radius + 2, centerY + 16), radius * 2 - 4,
                    TextAlignment.Center, TextTrimming.CharacterEllipsis);
            }
        }

        private static Geometry BuildRingSlice(double cx, double cy, double outer, double inner,
            double fromDeg, double toDeg)
        {
            bool large = toDeg - fromDeg > 180;
            Point outerStart = PointOnCircle(cx, cy, outer, fromDeg);
            Point outerEnd = PointOnCircle(cx, cy, outer, toDeg);
            Point innerEnd = PointOnCircle(cx, cy, inner, toDeg);
            Point innerStart = PointOnCircle(cx, cy, inner, fromDeg);

            var geo = new StreamGeometry();
            using (StreamGeometryContext ctx = geo.Open())
            {
                ctx.BeginFigure(outerStart, true, true);
                ctx.ArcTo(outerEnd, new Size(outer, outer), 0, large, SweepDirection.Clockwise, true, false);
                ctx.LineTo(innerEnd, true, false);
                ctx.ArcTo(innerStart, new Size(inner, inner), 0, large, SweepDirection.Counterclockwise, true, false);
            }
            geo.Freeze();
            return geo;
        }

        private static Point PointOnCircle(double cx, double cy, double radius, double angleDeg)
        {
            double rad = angleDeg * Math.PI / 180.0;
            return new Point(cx + radius * Math.Cos(rad), cy + radius * Math.Sin(rad));
        }

        // ================================================================
        // 颜色工具
        // ================================================================
        private static double HueOf(Color c)
        {
            double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
            double max = Math.Max(r, Math.Max(g, b));
            double min = Math.Min(r, Math.Min(g, b));
            double d = max - min;

            if (d < 0.0001) return 200;

            double hue;
            if (max == r) hue = 60 * ((g - b) / d % 6);
            else if (max == g) hue = 60 * ((b - r) / d + 2);
            else hue = 60 * ((r - g) / d + 4);

            return (hue + 360) % 360;
        }

        private static Color FromHsl(double hue, double s, double l)
        {
            hue = ((hue % 360) + 360) % 360;
            double c = (1 - Math.Abs(2 * l - 1)) * s;
            double x = c * (1 - Math.Abs((hue / 60.0) % 2 - 1));
            double m = l - c / 2;
            double r = 0, g = 0, b = 0;

            if (hue < 60) { r = c; g = x; }
            else if (hue < 120) { r = x; g = c; }
            else if (hue < 180) { g = c; b = x; }
            else if (hue < 240) { g = x; b = c; }
            else if (hue < 300) { r = x; b = c; }
            else { r = c; b = x; }

            return Color.FromRgb(
                (byte)Math.Round(Math.Min(1, r + m) * 255),
                (byte)Math.Round(Math.Min(1, g + m) * 255),
                (byte)Math.Round(Math.Min(1, b + m) * 255));
        }

        // ================================================================
        // 公共绘制工具
        // ================================================================
        private void DrawEmpty(DrawingContext dc, double w, double h)
        {
            var brush = GetBrush("Fg_999999", Colors.Gray);
            string text = LocalizationService.Get("GachaReport.Chart.NotEnough");
            DrawText(dc, text, 12, brush, new Point(0, h / 2), w,
                TextAlignment.Center, TextTrimming.CharacterEllipsis);
        }

        private void DrawText(DrawingContext dc, string text, double size, Brush brush,
            Point anchor, double maxWidth, TextAlignment align, TextTrimming trimming,
            Typeface typeface = null)
        {
            if (string.IsNullOrEmpty(text) || maxWidth <= 4) return;

            double dpi;
            try { dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip; }
            catch { dpi = 1; }

            var ft = new FormattedText(
                text,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                typeface ?? TextTypeface,
                size,
                brush,
                dpi)
            {
                MaxTextWidth = Math.Max(4, maxWidth),
                MaxLineCount = 1,
                Trimming = trimming,
                TextAlignment = align
            };

            // anchor 是「文字行的垂直中心」：换算成左上角
            double x = anchor.X;
            double y = anchor.Y - ft.Height / 2;
            dc.DrawText(ft, new Point(x, y));
        }

        private static string FormatNumber(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) return "0";
            return value.ToString(Math.Abs(value - Math.Round(value)) < 0.001 ? "0" : "0.#",
                CultureInfo.CurrentCulture);
        }

        private static Brush GetBrush(string key, Color fallback)
        {
            try
            {
                var brush = ThemeManager.GetBrush(key);
                if (brush != null) return brush;
            }
            catch { }
            return new SolidColorBrush(fallback);
        }

        private static Color GetColor(string key, Color fallback)
        {
            try
            {
                if (ThemeManager.GetBrush(key) is SolidColorBrush solid) return solid.Color;
            }
            catch { }
            return fallback;
        }

        private static double Clamp01(double v)
        {
            if (double.IsNaN(v) || v < 0) return 0;
            if (v > 1) return 1;
            return v;
        }
    }
}
