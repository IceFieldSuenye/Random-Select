using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace RandomDrawer
{
    /// <summary>
    /// 把 LolPhysics 接到主界面的两个抽取按钮上，坐标与 PCL 参考实现一致：
    /// 鼠标缓存在窗口坐标，按钮内坐标和 PanRoot 内坐标每帧用 TranslatePoint 求。
    /// 本文件是愚人节彩蛋的一部分，参考自 Plain Craft Launcher 2（PCL2）的 TimerFool()，
    /// 署名与许可说明见 THIRD-PARTY-NOTICES.md 第 1.1 节。
    /// </summary>
    public sealed class LolController : IDisposable
    {
        private sealed class ButtonState
        {
            public FrameworkElement Element = null!;
            public ScaleTransform Scale = null!;
            public TranslateTransform Translate = null!;
            public double PosX;
            public double PosY;
            public double SpeedX;
            public double SpeedY;
            public double DifficultyDistance;
            public double ScaleX = 1.0;
            public double ScaleY = 1.0;
            public int IdleFrames;
            public double LastMouseX = double.NaN;
            public double LastMouseY = double.NaN;
        }

        private readonly FrameworkElement _page;
        private readonly FrameworkElement _window;
        private readonly ButtonState[] _buttons;
        private readonly DispatcherTimer _timer;
        private Point _mouseWindow;
        private bool _hasMouse;
        private bool _running;

        public bool IsRunning => _running;

        public LolController(FrameworkElement page, FrameworkElement first, FrameworkElement second)
        {
            _page = page;
            _window = Window.GetWindow(page) ?? page;
            _buttons = new[]
            {
                new ButtonState { Element = first },
                new ButtonState { Element = second }
            };
            _timer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(15.6)
            };
            _timer.Tick += OnTick;
        }

        public void Start()
        {
            if (_running) return;

            foreach (ButtonState state in _buttons)
            {
                ResetTransform(state);
                state.PosX = 0;
                state.PosY = 0;
                state.SpeedX = 0;
                state.SpeedY = 0;
                state.DifficultyDistance = 0;
                state.ScaleX = 1.0;
                state.ScaleY = 1.0;
                state.IdleFrames = 0;
                state.LastMouseX = double.NaN;
                state.LastMouseY = double.NaN;
            }

            _mouseWindow = Mouse.GetPosition(_window);
            _hasMouse = true;
            _page.PreviewMouseMove += OnPreviewMouseMove;
            _running = true;
            _timer.Start();
        }

        public void Stop()
        {
            _running = false;
            _timer.Stop();
            _page.PreviewMouseMove -= OnPreviewMouseMove;

            foreach (ButtonState state in _buttons)
            {
                ResetTransform(state);
            }
        }

        public void Dispose()
        {
            Stop();
        }

        private void OnPreviewMouseMove(object sender, MouseEventArgs e)
        {
            _mouseWindow = e.GetPosition(_window);
            _hasMouse = true;
        }

        private void OnTick(object sender, EventArgs e)
        {
            if (!_running || !_hasMouse) return;

            try
            {
                double panWidth = Math.Max(0, _page.ActualWidth);
                double panHeight = Math.Max(0, _page.ActualHeight);
                if (panWidth <= 0 || panHeight <= 0) return;

                foreach (ButtonState state in _buttons)
                {
                    if (state.Element.ActualWidth <= 0 || state.Element.ActualHeight <= 0) continue;

                    // 与 PCL 的 TimerFool 完全相同的三组坐标：
                    // 鼠标相对按钮左上角、鼠标相对 PanRoot、按钮左上角相对 PanRoot。
                    Point mouseInButton = _window.TranslatePoint(_mouseWindow, state.Element);
                    Point mouseInPan = _window.TranslatePoint(_mouseWindow, _page);
                    Point rel = state.Element.TranslatePoint(new Point(0, 0), _page);

                    double halfW = state.Element.ActualWidth / 2;
                    double halfH = state.Element.ActualHeight / 2;
                    var safePoint = new Vector(halfW, panHeight - halfH * 3);
                    double safeDistance = (new Vector(mouseInPan.X, mouseInPan.Y) - safePoint).Length;

                    var input = new LolPhysicsInput
                    {
                        MouseX = mouseInButton.X,
                        MouseY = mouseInButton.Y,
                        MouseWindowX = _mouseWindow.X,
                        MouseWindowY = _mouseWindow.Y,
                        ButtonWidth = state.Element.ActualWidth,
                        ButtonHeight = state.Element.ActualHeight,
                        PanWidth = panWidth,
                        PanHeight = panHeight,
                        RelX = rel.X,
                        RelY = rel.Y,
                        SafeDistance = safeDistance,
                        PosX = state.PosX,
                        PosY = state.PosY,
                        SpeedX = state.SpeedX,
                        SpeedY = state.SpeedY,
                        DifficultyDistance = state.DifficultyDistance,
                        IdleFrames = state.IdleFrames,
                        LastMouseX = state.LastMouseX,
                        LastMouseY = state.LastMouseY
                    };

                    LolPhysicsOutput output = LolPhysics.Step(input);
                    state.PosX = output.PosX;
                    state.PosY = output.PosY;
                    state.SpeedX = output.SpeedX;
                    state.SpeedY = output.SpeedY;
                    state.DifficultyDistance = output.DifficultyDistance;
                    state.ScaleX = output.ScaleX;
                    state.ScaleY = output.ScaleY;
                    state.IdleFrames = output.IdleFrames;
                    state.LastMouseX = output.LastMouseX;
                    state.LastMouseY = output.LastMouseY;

                    if (output.Moved)
                    {
                        Apply(state);
                    }
                }
            }
            catch (Exception ex)
            {
                // 一帧算错不能把定时器打断；记录后继续下一帧。
                RuntimeLog.Error(ex, "特殊挑战物理帧异常");
            }
        }

        private static void ResetTransform(ButtonState state)
        {
            EnsureTransform(state);
            state.Scale.ScaleX = 1.0;
            state.Scale.ScaleY = 1.0;
            state.Translate.X = 0;
            state.Translate.Y = 0;
        }

        private static void Apply(ButtonState state)
        {
            EnsureTransform(state);
            state.Scale.ScaleX = state.ScaleX;
            state.Scale.ScaleY = state.ScaleY;
            state.Translate.X = state.PosX;
            state.Translate.Y = state.PosY;
        }

        private static void EnsureTransform(ButtonState state)
        {
            if (state.Scale is not null && state.Translate is not null)
            {
                return;
            }

            FrameworkElement element = state.Element;
            element.RenderTransformOrigin = new Point(0.5, 0.5);

            if (element.RenderTransform is not TransformGroup group)
            {
                group = new TransformGroup();
                element.RenderTransform = group;
            }

            ScaleTransform? scale = null;
            TranslateTransform? translate = null;
            foreach (Transform child in group.Children)
            {
                if (child is ScaleTransform s) scale = s;
                else if (child is TranslateTransform t) translate = t;
            }

            if (scale is null)
            {
                scale = new ScaleTransform(1.0, 1.0);
                group.Children.Insert(0, scale);
            }

            if (translate is null)
            {
                translate = new TranslateTransform();
                group.Children.Add(translate);
            }

            state.Scale = scale;
            state.Translate = translate;
        }
    }
}