using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace RandomDrawer
{
    /// <summary>
    /// 窗口顶部气泡通知：圆角卡片从窗口上边缘「钻」出来，停靠在窗口顶部正中，再缩回去。
    ///
    /// ★ 3.15.1：以前是挂在窗口外的 Popup，窗口一动气泡就不跟手，而且它的起始位置比窗口顶部还高，
    ///   滑入 / 滑出的前半段会飘到标题栏甚至窗口外面去（用户看到的就是「没有严格贴在窗口顶部」）。
    ///   现在改成直接叠在窗口根容器里的图层：由窗口自己裁剪，出现和消失都严格贴着上边缘。
    /// </summary>
    public static class ToastNotification
    {
        /// <summary>收起时向上多移这么多像素，保证完全看不见。</summary>
        private const double HiddenExtra = 8;

        /// <summary>停靠位置距窗口上边缘的距离：贴太紧会压住标题栏 / 顶部按钮，留一点呼吸空间。</summary>
        private const double TopGap = 12;

        // 必须高于 FloatingOverlay 的 5000：弹窗打开时气泡也要能被看到（和以前的 Popup 行为一致）
        private const int LayerZIndex = 6000;

        private static readonly Dictionary<Window, FrameworkElement> _activeLayers =
            new Dictionary<Window, FrameworkElement>();

        // 每个气泡对应的「根容器 + 尺寸变化回调」，回收时一并解绑
        private static readonly Dictionary<Window, Tuple<Panel, SizeChangedEventHandler>> _activeHandlers =
            new Dictionary<Window, Tuple<Panel, SizeChangedEventHandler>>();

        // ★ 3.77.0-snapshot-4：每条气泡带自己的「代号 + 收起计时器」。
        //   以前旧计时器不会随气泡被替换而停止，反复触发时旧计时器到点会把**新**气泡提前收掉，
        //   看起来就是「提示气泡动画有概率显示异常」。
        private static readonly Dictionary<Window, DispatcherTimer> _activeTimers =
            new Dictionary<Window, DispatcherTimer>();

        private static readonly Dictionary<Window, int> _activeGen = new Dictionary<Window, int>();

        private static int _genSeq;

        /// <summary>在窗口顶部显示一条成功提示（绿色对勾）。</summary>
        public static void ShowSuccess(Window owner, string message, double durationMs = 2400)
        {
            Show(owner, message, "\uE73E", Color.FromRgb(0x2F, 0xA8, 0x4F), durationMs);
        }

        /// <summary>在窗口顶部显示一条提醒（橙色叉号），用于「当前不能这样做」这类反馈。</summary>
        public static void ShowWarning(Window owner, string message, double durationMs = 2400)
        {
            Show(owner, message, "\uE711", Color.FromRgb(0xE0, 0x6C, 0x2B), durationMs);
        }

        /// <summary>
        /// 顶部信息气泡（蓝色问号）。传了 onClick 时卡片可点，点击后先回调，再立即收起。
        /// </summary>
        public static void ShowInfo(Window owner, string message, double durationMs = 2400, Action onClick = null)
        {
            Color accent = ((SolidColorBrush)ThemeManager.GetBrush("Fg_0078D4")).Color;
            Show(owner, message, "\uE897", accent, durationMs, onClick);
        }

        private static void Show(Window owner, string message, string iconGlyph, Color iconColor, double durationMs,
            Action onClick = null)
        {
            try
            {
                if (owner == null) return;
                if (owner.Content is not Panel root) return;   // 没有可叠的根容器就不显示

                message = (message ?? "").Trim();
                string period = LocalizationService.Get("Common.SentenceEnd");
                if (message.Length > 0 && !message.EndsWith(period, StringComparison.Ordinal))
                    message += period;

                // 同一窗口只保留一条：新的来了先把旧的收掉，避免叠在一起
                RemoveLayer(owner);

                // 新的代号：之后所有异步收尾都要先核对自己是不是「当前那条」
                int gen = ++_genSeq;
                _activeGen[owner] = gen;

                var icon = new TextBlock
                {
                    Text = iconGlyph,
                    FontFamily = App.IconFontFamily,
                    FontSize = 13,
                    Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };

                var iconCircle = new Border
                {
                    Width = 22,
                    Height = 22,
                    CornerRadius = new CornerRadius(11),
                    Background = new SolidColorBrush(iconColor),
                    Child = icon,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 10, 0)
                };

                var text = new TextBlock
                {
                    Text = message,
                    FontSize = 13,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = ThemeManager.GetBrush("Fg_333333")
                };

                var row = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    VerticalAlignment = VerticalAlignment.Center
                };
                row.Children.Add(iconCircle);
                row.Children.Add(text);

                var card = new Border
                {
                    Background = ThemeManager.GetBrush("Bg_FFFFFF"),
                    // ★ 常态边界框：跟随主题的卡片描边（深色下是深灰，不会出现刺眼白边）
                    BorderBrush = ThemeManager.GetBrush("Ui.CardBorder"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(22),
                    Padding = new Thickness(16, 10, 20, 10),
                    Child = row
                };

                // ★ 3.79.0-Snapshot-10：外层只负责「胶囊底 + 投影」，内层负责边框与文字；
                //   阴影不作用到文字上（与项目里 ShadowCard 同一思路），左右两端由圆角取高度一半做成半圆。
                var shadowHost = new Border
                {
                    Background = ThemeManager.GetBrush("Bg_FFFFFF"),
                    CornerRadius = new CornerRadius(22),
                    Child = card,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, TopGap, 0, 0),
                    Effect = new System.Windows.Media.Effects.DropShadowEffect
                    {
                        BlurRadius = 18,
                        ShadowDepth = 4,
                        Direction = 270,
                        Opacity = 0.18,
                        Color = System.Windows.Media.Colors.Black
                    }
                };

                // 先放到「屏幕外」再挂进窗口：否则第一帧会在顶部闪一下
                var move = new TranslateTransform(0, -200);
                shadowHost.RenderTransform = move;
                shadowHost.Opacity = 0;

                // ★ 用 Canvas 当宿主：Canvas 的 DesiredSize 恒为 0，不会撑大窗口根 Grid 的行，
                //   否则气泡挂到第 0 行（顶栏那行是 Auto）时会把整页往下挤一下，看起来像界面抖了一下。
                var host = new Canvas { IsHitTestVisible = onClick != null };
                Panel.SetZIndex(host, LayerZIndex);

                // 覆盖整个窗口的透明图层：由窗口负责裁剪，气泡不会跑到窗口外面
                var layer = new Grid
                {
                    ClipToBounds = true,
                    IsHitTestVisible = onClick != null,
                    Width = Math.Max(1, root.ActualWidth > 0 ? root.ActualWidth : owner.ActualWidth),
                    Height = Math.Max(1, root.ActualHeight > 0 ? root.ActualHeight : owner.ActualHeight)
                };
                layer.Children.Add(shadowHost);
                host.Children.Add(layer);

                if (onClick != null)
                {
                    shadowHost.Cursor = Cursors.Hand;
                    shadowHost.MouseLeftButtonUp += (s, e) =>
                    {
                        try { onClick(); } catch { }
                        RemoveLayer(owner);
                    };
                }

                root.Children.Add(host);

                // 窗口尺寸变化时让图层跟着变（否则窗口放大后气泡会偏）
                SizeChangedEventHandler onRootResize = (s, e) =>
                {
                    try
                    {
                        layer.Width = Math.Max(1, root.ActualWidth);
                        layer.Height = Math.Max(1, root.ActualHeight);
                    }
                    catch { }
                };
                root.SizeChanged += onRootResize;

                _activeLayers[owner] = host;
                _activeHandlers[owner] = new Tuple<Panel, SizeChangedEventHandler>(root, onRootResize);

                owner.Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        // 排队期间又被新的气泡顶替了：这条直接作废（连同刚挂上的空图层）
                        if (!_activeGen.TryGetValue(owner, out int curGen) || curGen != gen)
                        {
                            try { root.Children.Remove(host); } catch { }
                            return;
                        }

                        double height = shadowHost.ActualHeight > 0 ? shadowHost.ActualHeight : shadowHost.DesiredSize.Height;
                        if (height <= 0) height = 44;
                        // 两端半圆：圆角取实际高度一半（单行时为 22，多行时也保持胶囊端）
                        double radius = Math.Max(14, (card.ActualHeight > 0 ? card.ActualHeight : height) / 2);
                        shadowHost.CornerRadius = new CornerRadius(radius);
                        card.CornerRadius = new CornerRadius(radius);

                        double hiddenY = -(height + TopGap + HiddenExtra);
                        move.Y = hiddenY;

                        var easeOut = new QuadraticEase { EasingMode = EasingMode.EaseOut };
                        move.BeginAnimation(TranslateTransform.YProperty,
                            new DoubleAnimation(hiddenY, 0, TimeSpan.FromMilliseconds(260))
                            {
                                EasingFunction = easeOut
                            });
                        shadowHost.BeginAnimation(UIElement.OpacityProperty,
                            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200))
                            {
                                EasingFunction = easeOut
                            });

                        var timer = new DispatcherTimer
                        {
                            Interval = TimeSpan.FromMilliseconds(Math.Max(600, durationMs))
                        };
                        _activeTimers[owner] = timer;

                        timer.Tick += (s2, e2) =>
                        {
                            timer.Stop();
                            try { if (_activeTimers.TryGetValue(owner, out var t0) && ReferenceEquals(t0, timer)) _activeTimers.Remove(owner); } catch { }

                            var easeIn = new QuadraticEase { EasingMode = EasingMode.EaseIn };

                            var slideUp = new DoubleAnimation(0, hiddenY, TimeSpan.FromMilliseconds(220))
                            {
                                EasingFunction = easeIn
                            };

                            var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(200))
                            {
                                EasingFunction = easeIn
                            };

                            // 只有「还是自己这条」才允许回收 —— 否则会把刚弹出来的新气泡一起摘掉
                            fadeOut.Completed += (s3, e3) =>
                            {
                                if (_activeGen.TryGetValue(owner, out int g2) && g2 == gen) RemoveLayer(owner);
                            };

                            move.BeginAnimation(TranslateTransform.YProperty, slideUp);
                            shadowHost.BeginAnimation(UIElement.OpacityProperty, fadeOut);
                        };

                        timer.Start();
                    }
                    catch { RemoveLayer(owner); }
                }), DispatcherPriority.Loaded);
            }
            catch { }
        }

        /// <summary>把当前窗口上的气泡图层摘掉（重复调用安全）。</summary>
        private static void RemoveLayer(Window owner)
        {
            try
            {
                if (owner == null) return;

                // 停止还在跑的收起计时器 + 让该条的代号失效
                if (_activeTimers.TryGetValue(owner, out var timer))
                {
                    _activeTimers.Remove(owner);
                    try { timer.Stop(); } catch { }
                }
                _activeGen.Remove(owner);

                if (!_activeLayers.TryGetValue(owner, out var hostElement)) return;

                _activeLayers.Remove(owner);

                if (_activeHandlers.TryGetValue(owner, out var handler))
                {
                    _activeHandlers.Remove(owner);
                    try { handler.Item1.SizeChanged -= handler.Item2; } catch { }
                }

                if (owner.Content is Panel root && hostElement.Parent == root)
                    root.Children.Remove(hostElement);
                else if (hostElement.Parent is Panel parent)
                    parent.Children.Remove(hostElement);
            }
            catch { }
        }
    }
}
