// WPF's pen, finger and ink types over Avalonia's pointer events, for the planning board: stylus and touch events, strokes whose
// width follows the pen's pressure, erasing, and the live line under the pen.
using System.Collections.ObjectModel;
using System.Windows.Ink;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using CloudLauncher.Shared;
using CloudLauncher.Wpf;

namespace System.Windows.Input
{
    public struct StylusPoint(double x, double y, float pressureFactor = 0.5f)
    {
        public double X { get; set; } = x;
        public double Y { get; set; } = y;
        public float PressureFactor { get; set; } = pressureFactor;
        public readonly Point ToPoint() => new(X, Y);
    }

    public sealed class StylusPointCollection : List<StylusPoint>
    {
        public StylusPointCollection() { }
        public StylusPointCollection(int capacity) : base(capacity) { }
        public StylusPointCollection(IEnumerable<StylusPoint> points) : base(points) { }
        public StylusPointCollection Clone() => new(this);
    }

    public enum TabletDeviceType { Stylus, Touch }
    public sealed class TabletDevice(int id, TabletDeviceType type, string name)
    {
        public int Id { get; } = id;
        public TabletDeviceType Type { get; } = type;
        public string Name { get; } = name;
    }

    /// <summary>Avalonia says pen or finger, not which tablet: one of each stands for them all.</summary>
    public static class Tablet
    {
        internal static readonly TabletDevice Pen = new(1, TabletDeviceType.Stylus, "Pen"), Touch = new(2, TabletDeviceType.Touch, "Touch");
        public static IReadOnlyList<TabletDevice> TabletDevices { get; } = [Pen, Touch];
        internal static TabletDevice Of(PointerType type) => type == PointerType.Pen ? Pen : Touch;
    }

    public enum StylusButtonState { Up, Down }
    public sealed class StylusButton(Guid guid, StylusButtonState state) { public Guid Guid { get; } = guid; public StylusButtonState StylusButtonState { get; } = state; }
    public sealed class StylusPointProperty(Guid id) { public Guid Id { get; } = id; }
    public static class StylusPointProperties { public static StylusPointProperty BarrelButton { get; } = new(new Guid("f0720328-663b-418f-85a6-9531ae3ecdfa")); }
    public enum SystemGesture { None, Tap, RightTap, Drag, RightDrag, HoldEnter, HoldLeave, HoverEnter, HoverLeave, Flick, TwoFingerTap }

    public sealed class StylusDevice(IPointer pointer)
    {
        internal PointerPointProperties Now;
        internal bool Touching, Near = true;
        public int Id => pointer.Id;
        public TabletDevice TabletDevice => Tablet.Of(pointer.Type);
        public bool Inverted => Now.IsInverted || Now.IsEraser;
        public bool InRange => Near;
        public bool InAir => !Touching;
        public IInputElement? Captured => pointer.Captured;
        public bool Capture(IInputElement? element) { pointer.Capture(element); return true; }
        public IReadOnlyList<StylusButton> StylusButtons =>
            [new(StylusPointProperties.BarrelButton.Id, Now.IsBarrelButtonPressed || Now.IsRightButtonPressed ? StylusButtonState.Down : StylusButtonState.Up)];
    }

    public class StylusEventArgs : InputEventArgs
    {
        private readonly PointerEventArgs? _pointer;
        internal StylusEventArgs(StylusDevice device, PointerEventArgs? pointer) { StylusDevice = device; _pointer = pointer; }
        public StylusDevice StylusDevice { get; }
        public Point GetPosition(IInputElement? relativeTo) => _pointer?.GetPosition(relativeTo as Visual) ?? Mouse.GetPosition(relativeTo);
        public StylusPointCollection GetStylusPoints(Visual relativeTo)
        {
            if (_pointer is null) return [];
            var points = _pointer is PointerPressedEventArgs or PointerReleasedEventArgs ? [_pointer.GetCurrentPoint(relativeTo)] : _pointer.GetIntermediatePoints(relativeTo);
            return new StylusPointCollection(points.Select(p => new StylusPoint(p.Position.X, p.Position.Y,
                _pointer.Pointer.Type == PointerType.Pen && p.Properties.Pressure > 0 ? p.Properties.Pressure : 0.5f)));
        }
    }

    public sealed class StylusDownEventArgs : StylusEventArgs { internal StylusDownEventArgs(StylusDevice d, PointerEventArgs? p) : base(d, p) { } }
    public sealed class StylusSystemGestureEventArgs : StylusEventArgs
    {
        internal StylusSystemGestureEventArgs(StylusDevice d, PointerEventArgs? p, SystemGesture gesture) : base(d, p) => SystemGesture = gesture;
        public SystemGesture SystemGesture { get; }
    }

    public delegate void StylusEventHandler(object sender, StylusEventArgs e);
    public delegate void StylusDownEventHandler(object sender, StylusDownEventArgs e);
    public delegate void StylusSystemGestureEventHandler(object sender, StylusSystemGestureEventArgs e);

    public sealed class TouchPoint(Point position) { public Point Position { get; } = position; }
    public sealed class TouchDevice(IPointer pointer)
    {
        internal bool Active = true;
        public int Id => pointer.Id;
        public bool IsActive => Active;
        public bool Capture(IInputElement? element) { pointer.Capture(element); return true; }
    }
    public sealed class TouchEventArgs : InputEventArgs
    {
        private readonly PointerEventArgs? _pointer;
        internal TouchEventArgs(TouchDevice device, PointerEventArgs? pointer) { TouchDevice = device; _pointer = pointer; }
        public TouchDevice TouchDevice { get; }
        public TouchPoint GetTouchPoint(Visual relativeTo) => new(_pointer?.GetPosition(relativeTo) ?? default);
    }

    public static class Stylus
    {
        private static readonly Dictionary<int, StylusDevice> Devices = [];
        private static readonly Dictionary<int, TouchDevice> Fingers = [];

        internal static StylusDevice? DeviceOf(PointerEventArgs? e)
        {
            if (e is null || e.Pointer.Type == PointerType.Mouse) return null;
            if (!Devices.TryGetValue(e.Pointer.Id, out var d)) Devices[e.Pointer.Id] = d = new StylusDevice(e.Pointer);
            d.Now = e.GetCurrentPoint(null).Properties;
            d.Touching = e is not PointerReleasedEventArgs && d.Now.IsLeftButtonPressed;
            return d;
        }

        internal static TouchDevice? FingerOf(PointerEventArgs e)
        {
            if (e.Pointer.Type != PointerType.Touch) return null;
            if (!Fingers.TryGetValue(e.Pointer.Id, out var d)) Fingers[e.Pointer.Id] = d = new TouchDevice(e.Pointer);
            return d;
        }

        private static WpfEvent<T> Pen<T, TArgs>(string name, RoutedEvent<TArgs> ev, RoutingStrategies how, Func<StylusDevice, TArgs, bool> when,
            Func<StylusDevice, PointerEventArgs?, StylusEventArgs> make, Action<T, object, StylusEventArgs> call) where T : Delegate where TArgs : PointerEventArgs =>
            new(name, (c, h, too) =>
            {
                void On(object? s, TArgs e)
                {
                    if (DeviceOf(e) is not { } d || !when(d, e)) return;
                    var args = make(d, e);
                    args.Source = e.Source;
                    args.Handled = e.Handled;
                    h(c, args);
                    if (args.Handled) e.Handled = true;
                }
                c.AddHandler(ev, On, how, too);
                return () => c.RemoveHandler(ev, On);
            }, (h, s, e) => call(h, s, (StylusEventArgs)e));

        private static WpfEvent<StylusEventHandler> Simple<TArgs>(string name, RoutedEvent<TArgs> ev, RoutingStrategies how, Func<StylusDevice, TArgs, bool> when) where TArgs : PointerEventArgs =>
            Pen<StylusEventHandler, TArgs>(name, ev, how, when, (d, e) => new StylusEventArgs(d, e), (h, s, e) => h(s, e));

        private const RoutingStrategies Bubble = RoutingStrategies.Bubble, Tunnel = RoutingStrategies.Tunnel;
        private static bool Always(StylusDevice d, PointerEventArgs e) => true;
        private static bool Touches(StylusDevice d, PointerEventArgs e) => d.Touching;
        private static bool Hovers(StylusDevice d, PointerEventArgs e) => !d.Touching && d.TabletDevice.Type == TabletDeviceType.Stylus;

        public static readonly WpfEvent<StylusDownEventHandler>
            StylusDownEvent = Pen<StylusDownEventHandler, PointerPressedEventArgs>("StylusDown", InputElement.PointerPressedEvent, Bubble, Always, (d, e) => new StylusDownEventArgs(d, e), (h, s, e) => h(s, (StylusDownEventArgs)e)),
            PreviewStylusDownEvent = Pen<StylusDownEventHandler, PointerPressedEventArgs>("PreviewStylusDown", InputElement.PointerPressedEvent, Tunnel, Always, (d, e) => new StylusDownEventArgs(d, e), (h, s, e) => h(s, (StylusDownEventArgs)e));

        public static readonly WpfEvent<StylusEventHandler>
            StylusMoveEvent = Simple("StylusMove", InputElement.PointerMovedEvent, Bubble, Touches), PreviewStylusMoveEvent = Simple("PreviewStylusMove", InputElement.PointerMovedEvent, Tunnel, Touches),
            StylusUpEvent = Simple("StylusUp", InputElement.PointerReleasedEvent, Bubble, Always), PreviewStylusUpEvent = Simple("PreviewStylusUp", InputElement.PointerReleasedEvent, Tunnel, Always),
            StylusInAirMoveEvent = Simple("StylusInAirMove", InputElement.PointerMovedEvent, Bubble, Hovers), PreviewStylusInAirMoveEvent = Simple("PreviewStylusInAirMove", InputElement.PointerMovedEvent, Tunnel, Hovers),
            StylusInRangeEvent = Simple("StylusInRange", InputElement.PointerEnteredEvent, RoutingStrategies.Direct, Hovers), PreviewStylusInRangeEvent = Simple("PreviewStylusInRange", InputElement.PointerEnteredEvent, RoutingStrategies.Direct, Hovers),
            StylusOutOfRangeEvent = Simple("StylusOutOfRange", InputElement.PointerExitedEvent, RoutingStrategies.Direct, Always), PreviewStylusOutOfRangeEvent = Simple("PreviewStylusOutOfRange", InputElement.PointerExitedEvent, RoutingStrategies.Direct, Always),
            LostStylusCaptureEvent = new("LostStylusCapture", (c, h, too) =>
            {
                void On(object? s, PointerCaptureLostEventArgs e)
                {
                    if (e.Pointer.Type == PointerType.Mouse || !Devices.TryGetValue(e.Pointer.Id, out var d)) return;
                    d.Touching = false;
                    h(c, new StylusEventArgs(d, null) { Source = e.Source });
                }
                c.AddHandler(InputElement.PointerCaptureLostEvent, On, RoutingStrategies.Direct | Bubble, too);
                return () => c.RemoveHandler(InputElement.PointerCaptureLostEvent, On);
            }, (h, s, e) => h(s, (StylusEventArgs)e));

        /// <summary>Only the right tap (the barrel button's click) has a counterpart: Avalonia reports it as a context request.</summary>
        public static readonly WpfEvent<StylusSystemGestureEventHandler> StylusSystemGestureEvent = new("StylusSystemGesture", (_, _, _) => () => { }, (h, s, e) => h(s, (StylusSystemGestureEventArgs)e));

        internal static WpfEvent<EventHandler<TouchEventArgs>> Finger<TArgs>(string name, RoutedEvent<TArgs> ev, bool ends) where TArgs : PointerEventArgs => new(name, (c, h, too) =>
        {
            void On(object? s, TArgs e)
            {
                if (FingerOf(e) is not { } d || !ends && e is PointerEventArgs and not PointerPressedEventArgs && !e.GetCurrentPoint(null).Properties.IsLeftButtonPressed) return;
                var args = new TouchEventArgs(d, e) { Source = e.Source, Handled = e.Handled };
                h(c, args);
                if (args.Handled) e.Handled = true;
                if (ends) { d.Active = false; Fingers.Remove(d.Id); }
            }
            c.AddHandler(ev, On, Tunnel, too);
            return () => c.RemoveHandler(ev, On);
        }, (h, s, e) => h(s, (TouchEventArgs)e));

        internal static readonly WpfEvent<EventHandler<TouchEventArgs>>
            TouchDown = Finger("PreviewTouchDown", InputElement.PointerPressedEvent, false), TouchMove = Finger("PreviewTouchMove", InputElement.PointerMovedEvent, false),
            TouchUp = Finger("PreviewTouchUp", InputElement.PointerReleasedEvent, true),
            LostTouch = new("LostTouchCapture", (c, h, too) =>
            {
                void On(object? s, PointerCaptureLostEventArgs e)
                {
                    if (!Fingers.Remove(e.Pointer.Id, out var d)) return;
                    d.Active = false;
                    h(c, new TouchEventArgs(d, null) { Source = e.Source });
                }
                c.AddHandler(InputElement.PointerCaptureLostEvent, On, RoutingStrategies.Direct | Bubble, too);
                return () => c.RemoveHandler(InputElement.PointerCaptureLostEvent, On);
            }, (h, s, e) => h(s, (TouchEventArgs)e));

        // Windows' own pen gestures, which Linux has none of.
        public static void SetIsPressAndHoldEnabled(AvaloniaObject o, bool value) { }
        public static void SetIsFlicksEnabled(AvaloniaObject o, bool value) { }
        public static void SetIsTapFeedbackEnabled(AvaloniaObject o, bool value) { }
        public static void SetIsTouchFeedbackEnabled(AvaloniaObject o, bool value) { }
    }
}

namespace System.Windows.Ink
{
    using System.Windows.Input;

    public enum StylusTip { Rectangle, Ellipse }

    public sealed class DrawingAttributes
    {
        public Color Color { get; set; } = Colors.Black;
        public double Width { get; set; } = 2;
        public double Height { get; set; } = 2;
        public bool FitToCurve { get; set; }
        public bool IgnorePressure { get; set; }
        public bool IsHighlighter { get; set; }
        public StylusTip StylusTip { get; set; } = StylusTip.Ellipse;
        public DrawingAttributes Clone() => (DrawingAttributes)MemberwiseClone();
    }

    public abstract class StylusShape(double width, double height) { public double Width { get; } = width; public double Height { get; } = height; }
    public sealed class EllipseStylusShape(double width, double height) : StylusShape(width, height);

    public sealed class StrokeCollection : ObservableCollection<Stroke>;

    public class Stroke(StylusPointCollection points, DrawingAttributes look)
    {
        public StylusPointCollection StylusPoints { get; } = points;
        public DrawingAttributes DrawingAttributes { get; } = look;

        /// <summary>Half the line's width at a point: WPF scales it with the pen's pressure.</summary>
        private double Radius(float pressure) => Math.Max(0.025, DrawingAttributes.Width * (DrawingAttributes.IgnorePressure ? 1 : PlanInkCodec.PressureScale(pressure)) / 2);

        /// <summary>The filled outline: a round-ended piece between each pair of points, all wound the same way, so the
        /// non-zero fill makes one line of them.</summary>
        public Geometry GetGeometry()
        {
            var pts = DrawingAttributes.FitToCurve ? Smooth(StylusPoints) : StylusPoints;
            var shape = new Avalonia.Media.StreamGeometry();
            using var c = shape.Open();
            c.SetFillRule(FillRule.NonZero);
            for (var i = 0; i < pts.Count; i++)
            {
                var p = pts[i];
                Dot(c, p, Radius(p.PressureFactor));
                if (i == pts.Count - 1) break;
                var q = pts[i + 1];
                double dx = q.X - p.X, dy = q.Y - p.Y, length = Math.Sqrt(dx * dx + dy * dy);
                if (length < 1e-6) continue;
                double nx = -dy / length, ny = dx / length, r0 = Radius(p.PressureFactor), r1 = Radius(q.PressureFactor);
                c.BeginFigure(new Point(p.X + nx * r0, p.Y + ny * r0), true);
                c.LineTo(new Point(q.X + nx * r1, q.Y + ny * r1));
                c.LineTo(new Point(q.X - nx * r1, q.Y - ny * r1));
                c.LineTo(new Point(p.X - nx * r0, p.Y - ny * r0));
                c.EndFigure(true);
            }
            return shape;
        }

        private static void Dot(Avalonia.Media.StreamGeometryContext c, StylusPoint at, double r)
        {
            var sides = r < 1.5 ? 8 : r < 6 ? 12 : 20;
            c.BeginFigure(new Point(at.X + r, at.Y), true);
            for (var k = 1; k < sides; k++)
            {
                var t = -2 * Math.PI * k / sides;   // the same winding as the pieces between
                c.LineTo(new Point(at.X + r * Math.Cos(t), at.Y + r * Math.Sin(t)));
            }
            c.EndFigure(true);
        }

        /// <summary>A curve through the points, so a few long steps still read as one smooth line.</summary>
        private static List<StylusPoint> Smooth(List<StylusPoint> pts)
        {
            if (pts.Count < 3) return pts;
            var list = new List<StylusPoint>(pts.Count * 2);
            for (var i = 0; i < pts.Count - 1; i++)
            {
                StylusPoint p0 = pts[Math.Max(0, i - 1)], p1 = pts[i], p2 = pts[i + 1], p3 = pts[Math.Min(pts.Count - 1, i + 2)];
                var length = Math.Sqrt((p2.X - p1.X) * (p2.X - p1.X) + (p2.Y - p1.Y) * (p2.Y - p1.Y));
                var steps = (int)Math.Clamp(Math.Ceiling(length / 3), 1, 8);
                list.Add(p1);
                for (var s = 1; s < steps; s++)
                {
                    double t = s / (double)steps, t2 = t * t, t3 = t2 * t;
                    double At(double a, double b, double c, double d) => 0.5 * (2 * b + (-a + c) * t + (2 * a - 5 * b + 4 * c - d) * t2 + (-a + 3 * b - 3 * c + d) * t3);
                    list.Add(new StylusPoint(At(p0.X, p1.X, p2.X, p3.X), At(p0.Y, p1.Y, p2.Y, p3.Y), (float)(p1.PressureFactor + (p2.PressureFactor - p1.PressureFactor) * t)));
                }
            }
            list.Add(pts[^1]);
            return list;
        }

        public bool HitTest(Point point, double diameter) => HitTest([point], new EllipseStylusShape(diameter, diameter));

        public bool HitTest(IEnumerable<Point> path, StylusShape shape) => Pieces(path, shape) is not null;

        /// <summary>What is left after an eraser went along <paramref name="path"/>.</summary>
        public StrokeCollection GetEraseResult(IEnumerable<Point> path, StylusShape shape)
        {
            var result = new StrokeCollection();
            foreach (var piece in Pieces(path, shape) ?? [StylusPoints]) result.Add(new Stroke(piece, DrawingAttributes.Clone()));
            return result;
        }

        private List<StylusPointCollection>? Pieces(IEnumerable<Point> path, StylusShape shape)
        {
            var way = path.ToList();
            if (way.Count == 1) way.Add(way[0]);
            var reach = shape.Width / 2;
            var pts = StylusPoints;
            bool[] gone = new bool[pts.Count], cut = new bool[pts.Count];
            var touched = false;
            for (var w = 1; w < way.Count; w++)
            {
                Point from = way[w - 1], to = way[w];
                for (var i = 0; i < pts.Count; i++)
                    if (ToSegment(pts[i].ToPoint(), from, to) <= reach + Radius(pts[i].PressureFactor)) gone[i] = touched = true;
                for (var i = 0; i + 1 < pts.Count; i++)
                    if (!gone[i] && !gone[i + 1] && Between(pts[i].ToPoint(), pts[i + 1].ToPoint(), from, to) <= reach + Math.Max(Radius(pts[i].PressureFactor), Radius(pts[i + 1].PressureFactor)))
                        cut[i] = touched = true;
            }
            if (!touched) return null;
            var pieces = new List<StylusPointCollection>();
            StylusPointCollection? piece = null;
            for (var i = 0; i < pts.Count; i++)
            {
                if (gone[i]) { piece = null; continue; }
                if (piece is null) pieces.Add(piece = []);
                piece.Add(pts[i]);
                if (cut[i]) piece = null;
            }
            return pieces;
        }

        private static double ToSegment(Point p, Point a, Point b)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y, l2 = dx * dx + dy * dy;
            var t = l2 < 1e-12 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / l2, 0, 1);
            double ex = a.X + t * dx - p.X, ey = a.Y + t * dy - p.Y;
            return Math.Sqrt(ex * ex + ey * ey);
        }

        private static double Between(Point a, Point b, Point c, Point d)
        {
            static double Cross(Point o, Point p, Point q) => (p.X - o.X) * (q.Y - o.Y) - (p.Y - o.Y) * (q.X - o.X);
            double d1 = Cross(a, b, c), d2 = Cross(a, b, d), d3 = Cross(c, d, a), d4 = Cross(c, d, b);
            if ((d1 > 0 && d2 < 0 || d1 < 0 && d2 > 0) && (d3 > 0 && d4 < 0 || d3 < 0 && d4 > 0)) return 0;
            return Math.Min(Math.Min(ToSegment(a, c, d), ToSegment(b, c, d)), Math.Min(ToSegment(c, a, b), ToSegment(d, a, b)));
        }
    }
}

namespace System.Windows.Input.StylusPlugIns
{
    public sealed class RawStylusInput(int device, int tablet, StylusPointCollection points)
    {
        public int StylusDeviceId { get; } = device;
        public int TabletDeviceId { get; } = tablet;
        public StylusPointCollection GetStylusPoints() => points;
    }

    /// <summary>The line under the pen while it is being drawn.</summary>
    public class DynamicRenderer
    {
        private readonly Dictionary<int, Stroke> _lines = [];
        private bool _enabled = true;
        public DrawingAttributes DrawingAttributes { get; set; } = new();
        public LineVisual RootVisual { get; } = new() { IsHitTestVisible = false };
        public bool Enabled
        {
            get => _enabled;
            set { _enabled = value; _lines.Clear(); RootVisual.Show(_lines.Values); }
        }

        protected virtual void OnStylusDown(RawStylusInput rawStylusInput) =>
            _lines[rawStylusInput.StylusDeviceId] = new Stroke(new StylusPointCollection(rawStylusInput.GetStylusPoints()), DrawingAttributes.Clone());
        protected virtual void OnStylusMove(RawStylusInput rawStylusInput)
        {
            if (_lines.TryGetValue(rawStylusInput.StylusDeviceId, out var line)) line.StylusPoints.AddRange(rawStylusInput.GetStylusPoints());
        }
        protected virtual void OnStylusUp(RawStylusInput rawStylusInput) => _lines.Remove(rawStylusInput.StylusDeviceId);

        internal void Listen(Control surface)
        {
            void Feed(PointerEventArgs e, Action<RawStylusInput> to)
            {
                if (!_enabled || e.Pointer.Type != PointerType.Pen || Stylus.DeviceOf(e) is not { } d) return;
                to(new RawStylusInput(d.Id, d.TabletDevice.Id, new StylusEventArgs(d, e).GetStylusPoints(surface)));
                RootVisual.Show(_lines.Values);
            }
            // Before the surface's own handlers: the board asks on the press whether this line is being drawn.
            surface.AddHandler(InputElement.PointerPressedEvent, (_, e) => Feed(e, OnStylusDown), RoutingStrategies.Tunnel, true);
            surface.AddHandler(InputElement.PointerMovedEvent, (_, e) => { if (e.GetCurrentPoint(null).Properties.IsLeftButtonPressed) Feed(e, OnStylusMove); }, RoutingStrategies.Tunnel, true);
            surface.AddHandler(InputElement.PointerReleasedEvent, (_, e) => Feed(e, OnStylusUp), RoutingStrategies.Tunnel, true);
        }

        public sealed class LineVisual : Control
        {
            private Stroke[] _strokes = [];
            internal void Show(IEnumerable<Stroke> strokes) { _strokes = strokes.ToArray(); InvalidateVisual(); }
            public override void Render(DrawingContext context) { foreach (var s in _strokes) Controls.InkPresenter.Draw(context, s); }
        }
    }

    public sealed class PlugInCollection(Control owner)
    {
        public void Add(DynamicRenderer renderer) => renderer.Listen(owner);
    }
}

namespace System.Windows.Controls
{
    using System.Windows.Input;
    using System.Windows.Input.StylusPlugIns;

    /// <summary>Draws strokes, and hosts the pen's live line above them.</summary>
    public sealed class InkPresenter : Decorator
    {
        private readonly Panel _live = new();
        public StrokeCollection Strokes { get; } = [];
        public InkPresenter() { Child = _live; Strokes.CollectionChanged += (_, _) => InvalidateVisual(); }
        public void AttachVisuals(DynamicRenderer.LineVisual visual, DrawingAttributes look) => _live.Children.Add(visual);
        public void DetachVisuals(DynamicRenderer.LineVisual visual) => _live.Children.Remove(visual);
        public override void Render(DrawingContext context) { foreach (var s in Strokes) Draw(context, s); }

        internal static void Draw(DrawingContext context, Stroke s)
        {
            var c = s.DrawingAttributes.Color;
            // WPF draws highlighter ink at half opacity.
            if (s.DrawingAttributes.IsHighlighter) c = Color.FromArgb((byte)(c.A / 2), c.R, c.G, c.B);
            context.DrawGeometry(new SolidColorBrush(c), null, s.GetGeometry());
        }
    }
}

namespace CloudLauncher.Wpf
{
    using System.Windows.Input;
    using System.Windows.Input.StylusPlugIns;

    public static class InkMembers
    {
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, PlugInCollection> PlugIns = new();

        extension(Control c)
        {
            public PlugInCollection StylusPlugIns => PlugIns.GetValue(c, o => new PlugInCollection(o));
            public EventSlot<StylusDownEventHandler> StylusDown { get => new(c, Stylus.StylusDownEvent); set { } }
            public EventSlot<StylusEventHandler> StylusMove { get => new(c, Stylus.StylusMoveEvent); set { } }
            public EventSlot<StylusEventHandler> StylusUp { get => new(c, Stylus.StylusUpEvent); set { } }
            public EventSlot<StylusEventHandler> StylusInAirMove { get => new(c, Stylus.StylusInAirMoveEvent); set { } }
            public EventSlot<StylusEventHandler> StylusInRange { get => new(c, Stylus.StylusInRangeEvent); set { } }
            public EventSlot<StylusEventHandler> StylusOutOfRange { get => new(c, Stylus.StylusOutOfRangeEvent); set { } }
            public EventSlot<StylusSystemGestureEventHandler> StylusSystemGesture { get => new(c, Stylus.StylusSystemGestureEvent); set { } }
            public EventSlot<StylusEventHandler> LostStylusCapture { get => new(c, Stylus.LostStylusCaptureEvent); set { } }
            public EventSlot<StylusEventHandler> PreviewStylusInRange { get => new(c, Stylus.PreviewStylusInRangeEvent); set { } }
            public EventSlot<StylusEventHandler> PreviewStylusInAirMove { get => new(c, Stylus.PreviewStylusInAirMoveEvent); set { } }
            public EventSlot<StylusEventHandler> PreviewStylusOutOfRange { get => new(c, Stylus.PreviewStylusOutOfRangeEvent); set { } }
            public EventSlot<EventHandler<TouchEventArgs>> PreviewTouchDown { get => new(c, Stylus.TouchDown); set { } }
            public EventSlot<EventHandler<TouchEventArgs>> PreviewTouchMove { get => new(c, Stylus.TouchMove); set { } }
            public EventSlot<EventHandler<TouchEventArgs>> PreviewTouchUp { get => new(c, Stylus.TouchUp); set { } }
            public EventSlot<EventHandler<TouchEventArgs>> LostTouchCapture { get => new(c, Stylus.LostTouch); set { } }
        }

        extension(MouseEventArgs e)
        {
            /// <summary>The pen or finger this mouse event really came from; null for a mouse.</summary>
            public StylusDevice? StylusDevice => Stylus.DeviceOf(e.Pointer);
        }
    }
}
