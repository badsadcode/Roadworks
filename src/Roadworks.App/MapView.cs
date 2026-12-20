using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Roadworks.Editing;
using Roadworks.Geometry;
using Roadworks.Meshing;
using Roadworks.Planning;
using Roadworks.Recipes;

namespace Roadworks.App;

public enum Tool { Select, Road, Square, CarPark, Green, Crossing, KerbDrop }

/// <summary>The drawing board: shows the built roads from above and lets the pointer work on the document.</summary>
public sealed class MapView : Control
{
    private Document _document = new();
    private readonly List<(IBrush Fill, IPen Edge, StreamGeometry Shape)> _ground = [];
    private readonly List<(double Width, double Dash, double Gap, StreamGeometry Line)> _paint = [];
    private readonly List<P2> _points = [];
    private P2 _pointer;
    private double _scale = 5;             // pixels per metre
    private P2 _centre;
    private (P2 Last, bool Moved)? _drag;  // moving the selection
    private Point? _pan;
    private (P2 From, P2 To)? _box;

    public Document Document
    {
        get => _document;
        set
        {
            _document.Changed -= InvalidateVisual;
            _document = value;
            _document.Changed += InvalidateVisual;
            _points.Clear();
            InvalidateVisual();
        }
    }

    public Tool Tool { get; private set; }
    public string RoadType { get; set; } = "urban_street";
    public bool Smooth { get; set; }
    public bool Driveway { get; set; }
    public Structure Structure { get; set; }
    public event Action? ToolChanged, SelectionChanged;
    public event Action<P2>? PointerAt;
    public event Action<string>? Said;

    public MapView()
    {
        Focusable = true;
        ClipToBounds = true;
    }

    public void Use(Tool tool)
    {
        Tool = tool;
        _points.Clear();
        ToolChanged?.Invoke();
        InvalidateVisual();
    }

    // ---- where things are

    public Point ToScreen(P2 p) => new((p.X - _centre.X) * _scale + Bounds.Width / 2, (p.Z - _centre.Z) * _scale + Bounds.Height / 2);
    private P2 ToGround(Point p) => new((p.X - Bounds.Width / 2) / _scale + _centre.X, (p.Y - Bounds.Height / 2) / _scale + _centre.Z);
    /// <summary>How near the pointer must come to something, in metres.</summary>
    private double Reach => 9 / _scale;

    public void FrameAll()
    {
        var all = _document.Recipe.Nodes.Select(n => n.At).Concat(_document.Recipe.Areas.SelectMany(a => a.Outline)).Concat(_document.Recipe.Roads.SelectMany(r => r.Via)).Concat(_document.Recipe.Tracks.SelectMany(t => t.Points)).ToList();
        if (all.Count == 0) { _centre = default; _scale = 5; InvalidateVisual(); return; }
        double x0 = all.Min(p => p.X), x1 = all.Max(p => p.X), z0 = all.Min(p => p.Z), z1 = all.Max(p => p.Z);
        _centre = new((x0 + x1) / 2, (z0 + z1) / 2);
        _scale = Math.Clamp(Math.Min(Bounds.Width / (x1 - x0 + 30), Bounds.Height / (z1 - z0 + 30)), 0.05, 40);
        InvalidateVisual();
    }

    // ---- what was built

    /// <summary>Takes over a built network. One shape per kind of ground, outlined from the plan, so that no triangle shows.</summary>
    public void Show(RoadworksResult result)
    {
        _ground.Clear();
        _paint.Clear();
        static int Order(BuiltLayer l) => l.Name.StartsWith("tunnel") ? 0 : l.Name.StartsWith("cutting") ? 1 : l.Name == "ground" ? 2 : 3;
        foreach (var layer in result.Layers.OrderBy(Order))
        {
            var plan = layer.Plan;
            var edges = new Dictionary<string, Dictionary<int, List<int>>>();
            for (int t = 0; t < plan.Triangles.Count; t++)
            {
                var (a, b, c) = plan.Triangles[t];
                string name = plan.Owner[t].Name;
                for (int i = 0; i < 3; i++)
                {
                    int o = plan.Across[3 * t + i];
                    if (o >= 0 && plan.Owner[o].Name == name) continue;
                    var (u, v) = i == 0 ? (b, c) : i == 1 ? (c, a) : (a, b);
                    if (!edges.TryGetValue(name, out var mine)) edges[name] = mine = [];
                    if (!mine.TryGetValue(u, out var next)) mine[u] = next = [];
                    next.Add(v);
                }
            }
            foreach (var (name, from) in edges.OrderBy(e => e.Key, StringComparer.Ordinal))
            {
                var (r, g, b) = Palette.Of(name);
                if (layer.Name.StartsWith("tunnel")) (r, g, b) = ((byte)(r / 2), (byte)(g / 2), (byte)(b / 2));
                var brush = new SolidColorBrush(Color.FromRgb(r, g, b)).ToImmutable();
                var shape = new StreamGeometry();
                using (var pen = shape.Open())
                {
                    pen.SetFillRule(FillRule.EvenOdd);
                    Point At(int v) { var p = plan.Vertices[v].ToP2(); return new(p.X, p.Z); }
                    while (from.Count > 0)
                    {
                        int start = from.Keys.First(), v = start;
                        pen.BeginFigure(At(start), true);
                        while (from.TryGetValue(v, out var next))
                        {
                            int to = next[^1];
                            next.RemoveAt(next.Count - 1);
                            if (next.Count == 0) from.Remove(v);
                            v = to;
                            if (v == start) break;
                            pen.LineTo(At(v));
                        }
                        pen.EndFigure(true);
                    }
                }
                // a hair of the same colour over the edge, or the background shines through between two neighbours
                _ground.Add((brush, new Pen(brush, 0.03).ToImmutable(), shape));
            }
        }
        foreach (var g in result.Markings.GroupBy(m => (m.Width, m.Dash, m.Gap)))
        {
            var lines = new StreamGeometry();
            using (var pen = lines.Open())
                foreach (var m in g)
                {
                    pen.BeginFigure(new(m.Path[0].X, m.Path[0].Z), false);
                    foreach (var p in m.Path.Skip(1)) pen.LineTo(new(p.X, p.Z));
                    pen.EndFigure(false);
                }
            _paint.Add((g.Key.Width, g.Key.Dash, g.Key.Gap, lines));
        }
        InvalidateVisual();
    }

    private static readonly IBrush Background = new SolidColorBrush(Color.FromRgb(46, 62, 48)).ToImmutable();
    private static readonly IBrush White = new SolidColorBrush(Color.FromRgb(235, 235, 230)).ToImmutable();
    private static readonly IBrush Accent = new SolidColorBrush(Color.FromRgb(214, 245, 120)).ToImmutable();
    private static readonly IBrush Dark = new SolidColorBrush(Color.FromRgb(16, 24, 20)).ToImmutable();
    private static readonly IBrush Veil = new SolidColorBrush(Color.FromArgb(60, 214, 245, 120)).ToImmutable();
    private static readonly IPen GridPen = new Pen(new SolidColorBrush(Color.FromArgb(28, 255, 255, 255)), 1).ToImmutable();

    public override void Render(DrawingContext g)
    {
        g.FillRectangle(Background, new Rect(Bounds.Size));
        double step = _scale > 4 ? 10 : _scale > 0.6 ? 50 : 500;
        P2 a = ToGround(default), b = ToGround(new(Bounds.Width, Bounds.Height));
        for (double x = Math.Ceiling(a.X / step) * step; x < b.X; x += step) g.DrawLine(GridPen, ToScreen(new(x, a.Z)), ToScreen(new(x, b.Z)));
        for (double z = Math.Ceiling(a.Z / step) * step; z < b.Z; z += step) g.DrawLine(GridPen, ToScreen(new(a.X, z)), ToScreen(new(b.X, z)));

        var o = ToScreen(default);
        using (g.PushTransform(new Matrix(_scale, 0, 0, _scale, o.X, o.Y)))
        {
            foreach (var (fill, edge, shape) in _ground) g.DrawGeometry(fill, edge, shape);
            foreach (var (width, dash, gap, line) in _paint)
                g.DrawGeometry(null, new Pen(White, width, dash > 0 ? new DashStyle([dash / width, gap / width], 0) : null), line);
        }

        var r = _document.Recipe;
        var thin = new Pen(Accent, 1.2);
        var bold = new Pen(Accent, 2.5);
        var nodes = r.Nodes.ToDictionary(n => n.Id, n => n.At);
        foreach (var road in r.Roads)
        {
            bool on = Picked(road.Id, ItemKind.Road, ItemKind.Via);
            if (!on && _scale < 1.5) continue;
            Line(on ? bold : new Pen(Accent, 0.7) { }, [nodes[road.From], .. road.Via, nodes[road.To]], false, on ? 1 : 0.45);
            if (on) for (int i = 0; i < road.Via.Count; i++) Dot(road.Via[i], 4, _document.Selection.Contains(new(ItemKind.Via, road.Id, i)));
        }
        foreach (var area in r.Areas)
        {
            if (!Picked(area.Id, ItemKind.Area, ItemKind.Corner)) continue;
            Line(bold, area.Outline, true, 1);
            for (int i = 0; i < area.Outline.Count; i++) Dot(area.Outline[i], 4, _document.Selection.Contains(new(ItemKind.Corner, area.Id, i)));
        }
        if (_scale > 1.2) foreach (var n in r.Nodes) Dot(n.At, 5, _document.Selection.Contains(new(ItemKind.Node, n.Id)));
        for (int i = 0; i < r.Crossings.Count; i++) if (_scale > 2.5) Square(r.Crossings[i].At, _document.Selection.Contains(new(ItemKind.Crossing, "", i)));
        for (int i = 0; i < r.KerbDrops.Count; i++) if (_scale > 2.5) Square(r.KerbDrops[i].At, _document.Selection.Contains(new(ItemKind.KerbDrop, "", i)));

        if (_points.Count > 0)
        {
            bool ring = Tool is Tool.Square or Tool.CarPark or Tool.Green;
            Line(thin, [.. _points, _pointer], ring && _points.Count > 1, 1);
            if (Tool == Tool.Road && RoadTypes.All.Concat(r.Types).FirstOrDefault(t => t.Id == RoadType) is { } type) Line(new Pen(Veil, type.Width * _scale, lineJoin: PenLineJoin.Round), [.. _points, _pointer], false, 1);
            foreach (var p in _points) Dot(p, 4, true);
        }
        if (_box is { } box) g.DrawRectangle(Veil, thin, new Rect(ToScreen(box.From), ToScreen(box.To)));

        bool Picked(string id, ItemKind whole, ItemKind part) => _document.Selection.Any(s => s.Id == id && (s.Kind == whole || s.Kind == part));
        void Line(IPen pen, IReadOnlyList<P2> line, bool closed, double opacity)
        {
            if (line.Count < 2) return;
            var shape = new StreamGeometry();
            using (var c = shape.Open())
            {
                c.BeginFigure(ToScreen(line[0]), false);
                for (int i = 1; i < line.Count; i++) c.LineTo(ToScreen(line[i]));
                c.EndFigure(closed);
            }
            using (g.PushOpacity(opacity)) g.DrawGeometry(null, pen, shape);
        }
        void Dot(P2 p, double size, bool on) => g.DrawEllipse(on ? Accent : Dark, thin, ToScreen(p), size, size);
        void Square(P2 p, bool on) { var c = ToScreen(p); g.DrawRectangle(on ? Accent : Dark, thin, new Rect(c.X - 4, c.Y - 4, 8, 8)); }
    }

    // ---- the pointer

    private void Try(Action action)
    {
        try { action(); }
        catch (RecipeException e) { Said?.Invoke(e.Message); }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        var at = e.GetPosition(this);
        var before = ToGround(at);
        _scale = Math.Clamp(_scale * Math.Pow(1.2, e.Delta.Y), 0.02, 200);
        _centre += before - ToGround(at);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        Focus();
        var at = e.GetPosition(this);
        var p = ToGround(at);
        _pointer = p;
        var b = e.GetCurrentPoint(this).Properties;
        e.Pointer.Capture(this);
        if (b.IsRightButtonPressed && _points.Count > 0) { Finish(); return; }
        if (b.IsMiddleButtonPressed || b.IsRightButtonPressed) { _pan = at; return; }
        if (!b.IsLeftButtonPressed) return;
        bool more = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        switch (Tool)
        {
            case Tool.Road or Tool.Square or Tool.CarPark or Tool.Green:
                if (e.ClickCount > 1 && _points.Count > 1) { Finish(); return; }
                // clicking the first corner again closes an area
                if (Tool != Tool.Road && _points.Count > 2 && P2.Distance(_points[0], p) < Reach) { Finish(); return; }
                if (_points.Count == 0 || P2.Distance(_points[^1], p) > 0.3) _points.Add(p);
                break;
            case Tool.Crossing: Try(() => _document.AddCrossing(p)); SelectionChanged?.Invoke(); break;
            case Tool.KerbDrop: Try(() => _document.AddKerbDrop(p)); SelectionChanged?.Invoke(); break;
            default:
                var hit = _document.At(p, Reach);
                if (hit is { } item && e.ClickCount > 1 && item.Kind is ItemKind.Road or ItemKind.Area && _document.AddPoint(item, p) is { } made) hit = made;
                if (hit is not { } found)
                {
                    if (!more) _document.Selection.Clear();
                    _box = (p, p);
                }
                else
                {
                    if (more && !_document.Selection.Add(found)) _document.Selection.Remove(found);
                    else if (!more && !_document.Selection.Contains(found)) { _document.Selection.Clear(); _document.Selection.Add(found); }
                    _drag = (p, false);
                }
                SelectionChanged?.Invoke();
                break;
        }
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        var at = e.GetPosition(this);
        if (_pan is { } from)
        {
            _centre -= new P2((at.X - from.X) / _scale, (at.Y - from.Y) / _scale);
            _pan = at;
        }
        _pointer = ToGround(at);
        PointerAt?.Invoke(_pointer);
        if (_box is { } box) _box = (box.From, _pointer);
        if (_drag is { } drag && _document.Selection.Count > 0)
        {
            var by = _pointer - drag.Last;
            // a click that trembles is not a drag
            if (drag.Moved || by.Length * _scale > 4)
            {
                if (!drag.Moved) _document.Begin();
                _document.MoveSelection(by);
                _drag = (_pointer, true);
            }
        }
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        _pan = null;
        if (_drag is { Moved: true }) { Try(() => _document.JoinDropped(Reach)); _document.End(); SelectionChanged?.Invoke(); }
        _drag = null;
        if (_box is { } box)
        {
            double x0 = Math.Min(box.From.X, box.To.X), x1 = Math.Max(box.From.X, box.To.X), z0 = Math.Min(box.From.Z, box.To.Z), z1 = Math.Max(box.From.Z, box.To.Z);
            bool In(P2 p) => p.X >= x0 && p.X <= x1 && p.Z >= z0 && p.Z <= z1;
            var r = _document.Recipe;
            foreach (var n in r.Nodes) if (In(n.At)) _document.Selection.Add(new(ItemKind.Node, n.Id));
            foreach (var q in r.Roads) if (_document.Line(q).All(In)) _document.Selection.Add(new(ItemKind.Road, q.Id));
            foreach (var q in r.Areas) if (q.Outline.All(In)) _document.Selection.Add(new(ItemKind.Area, q.Id));
            for (int i = 0; i < r.Crossings.Count; i++) if (In(r.Crossings[i].At)) _document.Selection.Add(new(ItemKind.Crossing, "", i));
            for (int i = 0; i < r.KerbDrops.Count; i++) if (In(r.KerbDrops[i].At)) _document.Selection.Add(new(ItemKind.KerbDrop, "", i));
            _box = null;
            SelectionChanged?.Invoke();
        }
        e.Pointer.Capture(null);
        InvalidateVisual();
    }

    /// <summary>Makes what was being drawn.</summary>
    private void Finish()
    {
        var points = _points.ToList();
        _points.Clear();
        Try(() =>
        {
            if (Tool == Tool.Road) { if (points.Count > 1) _document.AddRoad(points, RoadType, Reach, Smooth ? CurveKind.Smooth : CurveKind.Straight, Structure, Driveway); }
            else if (points.Count > 2) _document.AddArea(points, Tool switch { Tool.Square => AreaKind.Square, Tool.CarPark => AreaKind.CarPark, _ => AreaKind.Green });
        });
        SelectionChanged?.Invoke();
        InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        e.Handled = true;
        switch (e.Key)
        {
            case Key.Enter: Finish(); break;
            case Key.Back when _points.Count > 0: _points.RemoveAt(_points.Count - 1); InvalidateVisual(); break;
            case Key.Escape:
                if (_drag is { Moved: true }) { _document.Cancel(); _drag = null; }
                else if (_points.Count > 0) _points.Clear();
                else if (Tool != Tool.Select) Use(Tool.Select);
                else { _document.Selection.Clear(); SelectionChanged?.Invoke(); }
                InvalidateVisual();
                break;
            case Key.Delete or Key.Back: Try(_document.DeleteSelection); SelectionChanged?.Invoke(); break;
            case Key.F: FrameAll(); break;
            case Key.T: Try(_document.TurnSelection); break;
            case Key.V or Key.D1: Use(Tool.Select); break;
            case Key.R or Key.D2: Use(Tool.Road); break;
            case Key.D3: Use(Tool.Square); break;
            case Key.D4: Use(Tool.CarPark); break;
            case Key.D5: Use(Tool.Green); break;
            case Key.D6: Use(Tool.Crossing); break;
            case Key.D7: Use(Tool.KerbDrop); break;
            default: e.Handled = false; break;
        }
    }
}
