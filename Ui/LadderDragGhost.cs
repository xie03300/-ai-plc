using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;

namespace TiaOpennessController.Ui
{
    /// <summary>
    /// 从模块库拖模块时跟着鼠标走的符号图标:和博途一样只画元件符号,不写模块名。
    /// </summary>
    internal sealed class LadderDragGhost : IDisposable
    {
        private const double GhostWidth = 48;
        private const double GhostHeight = 30;
        private const double FollowX = 14;
        private const double FollowY = 10;

        private readonly AdornerLayer _layer;
        private readonly GhostAdorner _adorner;
        private readonly DispatcherTimer _timer;
        private readonly Window _window;
        private readonly DragEventHandler _dragOver;

        private LadderDragGhost(AdornerLayer layer, LadderModule module, Window window)
        {
            _layer = layer;
            _window = window;
            _adorner = new GhostAdorner(layer, module);
            _layer.Add(_adorner);

            // 拖拽过程中鼠标移动会不断触发 DragOver,拿它更新位置最稳
            _dragOver = OnDragOver;
            if (_window != null)
            {
                _window.AddHandler(UIElement.DragOverEvent, _dragOver, true);
            }

            _timer = new DispatcherTimer(DispatcherPriority.Render);
            _timer.Interval = TimeSpan.FromMilliseconds(16);
            _timer.Tick += OnTick;
            _timer.Start();
            Follow();
        }

        /// <summary>开始显示拖拽图标;没有可用装饰层时返回 null,不影响正常拖放。</summary>
        public static LadderDragGhost Start(Visual source, LadderModule module)
        {
            if (source == null || module == null)
            {
                return null;
            }

            AdornerLayer layer = FindLayer(source, Window.GetWindow(source));
            if (layer == null)
            {
                return null;
            }

            return new LadderDragGhost(layer, module, Window.GetWindow(source));
        }

        private static AdornerLayer FindLayer(Visual source, Window window)
        {
            // 优先用窗口最外层的装饰层:画布、模块库都在它下面,图标不会被某个小面板裁掉
            AdornerLayer layer = window == null ? null : FindLayerIn(window);
            if (layer != null)
            {
                return layer;
            }

            return AdornerLayer.GetAdornerLayer(source);
        }

        private static AdornerLayer FindLayerIn(DependencyObject node)
        {
            if (node == null)
            {
                return null;
            }

            AdornerDecorator decorator = node as AdornerDecorator;
            if (decorator != null && decorator.AdornerLayer != null)
            {
                return decorator.AdornerLayer;
            }

            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++)
            {
                AdornerLayer layer = FindLayerIn(VisualTreeHelper.GetChild(node, i));
                if (layer != null)
                {
                    return layer;
                }
            }

            return null;
        }

        public void Dispose()
        {
            _timer.Stop();
            _timer.Tick -= OnTick;
            if (_window != null)
            {
                _window.RemoveHandler(UIElement.DragOverEvent, _dragOver);
            }

            _layer.Remove(_adorner);
        }

        private void OnDragOver(object sender, DragEventArgs e)
        {
            Point point = e.GetPosition(_adorner);
            _adorner.MoveTo(new Point(point.X + FollowX, point.Y + FollowY));
        }

        private void OnTick(object sender, EventArgs e)
        {
            Follow();
        }

        private void Follow()
        {
            POINT point;
            if (!GetCursorPos(out point))
            {
                return;
            }

            Point local = _adorner.PointFromScreen(new Point(point.X, point.Y));
            _adorner.MoveTo(new Point(local.X + FollowX, local.Y + FollowY));
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out POINT point);

        private sealed class GhostAdorner : Adorner
        {
            private static readonly Brush Fill = Frozen(255, 255, 255, 0xF8);
            private static readonly Brush Shadow = Frozen(0x40, 0x5A, 0x60, 0x68);
            private static readonly Brush Border = Frozen(0xC9, 0xD0, 0xDA, 0xFF);

            private readonly LadderModule _module;
            private Point _origin;

            public GhostAdorner(UIElement parent, LadderModule module)
                : base(parent)
            {
                _module = module;
                IsHitTestVisible = false;
            }

            public void MoveTo(Point origin)
            {
                if (Math.Abs(origin.X - _origin.X) < 0.4 && Math.Abs(origin.Y - _origin.Y) < 0.4)
                {
                    return;
                }

                _origin = origin;
                InvalidateVisual();
            }

            protected override void OnRender(DrawingContext dc)
            {
                Rect box = new Rect(_origin.X + 3, _origin.Y + 3, GhostWidth, GhostHeight);
                dc.DrawRoundedRectangle(Shadow, null,
                    new Rect(box.X + 1.5, box.Y + 2.5, box.Width, box.Height), 5, 5);
                dc.DrawRoundedRectangle(Fill, new Pen(Border, 1.1), box, 5, 5);
                LadderGlyph.Draw(dc, _module, new Rect(box.X + 7, box.Y + 5, box.Width - 14, box.Height - 10));
            }

            private static Brush Frozen(byte a, byte r, byte g, byte b)
            {
                SolidColorBrush brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
                brush.Freeze();
                return brush;
            }
        }
    }

    /// <summary>把模块画成博途里的元件符号(触点/线圈/比较框/指令框)。</summary>
    internal static class LadderGlyph
    {
        private static readonly Brush Ink = Frozen(0x1F, 0x23, 0x28);
        private static readonly Brush Wire = Frozen(0x9C, 0xA5, 0xB2);
        private static readonly Brush Accent = Frozen(0x1F, 0x6F, 0xEB);
        private static readonly Typeface Face = new Typeface("Microsoft YaHei UI");

        public static void Draw(DrawingContext dc, LadderModule module, Rect area)
        {
            string key = module == null || module.Key == null ? "no" : module.Key.ToLowerInvariant();
            switch (key)
            {
                case "coil":
                    DrawCoil(dc, area, null);
                    return;
                case "set":
                    DrawCoil(dc, area, "S");
                    return;
                case "reset":
                    DrawCoil(dc, area, "R");
                    return;
                case "compare":
                    DrawCompare(dc, area);
                    return;
                case "nc":
                    DrawContact(dc, area, true);
                    return;
                case "no":
                    DrawContact(dc, area, false);
                    return;
                default:
                    DrawBlock(dc, area);
                    return;
            }
        }

        private static void DrawContact(DrawingContext dc, Rect area, bool nc)
        {
            double mid = area.Top + area.Height / 2;
            double cx = area.Left + area.Width / 2;
            double gap = 5;
            Pen wire = new Pen(Wire, 1.4);
            Pen ink = new Pen(Ink, 1.9);

            dc.DrawLine(wire, new Point(area.Left, mid), new Point(cx - gap, mid));
            dc.DrawLine(wire, new Point(cx + gap, mid), new Point(area.Right, mid));
            dc.DrawLine(ink, new Point(cx - gap, mid - 9), new Point(cx - gap, mid + 9));
            dc.DrawLine(ink, new Point(cx + gap, mid - 9), new Point(cx + gap, mid + 9));
            if (nc)
            {
                dc.DrawLine(new Pen(Ink, 1.3), new Point(cx - 8, mid + 10), new Point(cx + 8, mid - 10));
            }
        }

        private static void DrawCoil(DrawingContext dc, Rect area, string flag)
        {
            double mid = area.Top + area.Height / 2;
            double cx = area.Left + area.Width / 2;
            Pen wire = new Pen(Wire, 1.4);
            Pen ink = new Pen(Accent, 1.8);

            dc.DrawLine(wire, new Point(area.Left, mid), new Point(cx - 10, mid));
            dc.DrawLine(wire, new Point(cx + 10, mid), new Point(area.Right, mid));
            DrawParen(dc, ink, cx - 9, mid, 20, true);
            DrawParen(dc, ink, cx + 9, mid, 20, false);

            if (!string.IsNullOrEmpty(flag))
            {
                FormattedText text = Text(flag, 9, Accent);
                dc.DrawText(text, new Point(cx - text.Width / 2, mid - text.Height / 2));
            }
        }

        private static void DrawCompare(DrawingContext dc, Rect area)
        {
            double mid = area.Top + area.Height / 2;
            double width = Math.Min(34, area.Width);
            Rect box = new Rect(area.Left + (area.Width - width) / 2, mid - 9, width, 18);
            Pen wire = new Pen(Wire, 1.4);

            dc.DrawLine(wire, new Point(area.Left, mid), new Point(box.Left, mid));
            dc.DrawLine(wire, new Point(box.Right, mid), new Point(area.Right, mid));
            dc.DrawRoundedRectangle(Brushes.White, new Pen(Ink, 1.3), box, 3, 3);

            FormattedText text = Text("≥", 9, Ink);
            dc.DrawText(text, new Point(box.Left + (box.Width - text.Width) / 2, box.Top + (box.Height - text.Height) / 2));
        }

        /// <summary>定时器/计数器/数据运算统一画成博途的指令框:左两脚进、右一脚出。</summary>
        private static void DrawBlock(DrawingContext dc, Rect area)
        {
            double mid = area.Top + area.Height / 2;
            Rect box = new Rect(area.Left + (area.Width - 30) / 2, mid - 11, 30, 22);
            Pen wire = new Pen(Wire, 1.4);

            dc.DrawLine(wire, new Point(area.Left, mid - 5), new Point(box.Left, mid - 5));
            dc.DrawLine(wire, new Point(area.Left, mid + 5), new Point(box.Left, mid + 5));
            dc.DrawLine(wire, new Point(box.Right, mid), new Point(area.Right, mid));
            dc.DrawRoundedRectangle(Brushes.White, new Pen(Ink, 1.3), box, 3, 3);
            dc.DrawLine(new Pen(Accent, 1.4), new Point(box.Left + 6, box.Top + 5), new Point(box.Left + 6, box.Bottom - 5));
        }

        private static void DrawParen(DrawingContext dc, Pen pen, double x, double mid, double height, bool open)
        {
            double bulge = open ? height * 0.32 : -height * 0.32;
            PathFigure figure = new PathFigure { StartPoint = new Point(x, mid - height / 2) };
            figure.Segments.Add(new QuadraticBezierSegment(new Point(x + bulge, mid),
                new Point(x, mid + height / 2), true));
            PathGeometry geometry = new PathGeometry();
            geometry.Figures.Add(figure);
            dc.DrawGeometry(null, pen, geometry);
        }

        private static FormattedText Text(string value, double size, Brush brush)
        {
            return new FormattedText(value, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                Face, size, brush, 1.0);
        }

        private static Brush Frozen(byte r, byte g, byte b)
        {
            SolidColorBrush brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }
    }
}
