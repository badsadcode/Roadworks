using System.Numerics;
using Roadworks.Geometry;
using Roadworks.Planning;
using Roadworks.Recipes;

namespace Roadworks.Meshing;

public enum MarkingKind { Centre, Lane, Edge, BikeLane, Crossing, Bay }

/// <summary>One painted line as data: a path on the ground, its width, and its dash pattern (0, 0 for an unbroken line).</summary>
public sealed record Marking(MarkingKind Kind, string Road, double Width, double Dash, double Gap, IReadOnlyList<P2> Path);

/// <summary>Draws lane and edge lines between the junctions (D10).</summary>
internal static class MarkingPlanner
{
    public static List<Marking> Plan(Planner plan)
    {
        var (chains, rim) = (plan.Chains, plan.Rim);
        var result = new List<Marking>();
        foreach (var c in chains)
        {
            var free = plan.Without(c, rim.Free(c), 0.4);
            foreach (var s in c.Sections)
            {
                var t = s.Type;
                // painted lines need a hard road
                if (t.Surface is not (Surface.Asphalt or Surface.Concrete)) continue;
                double scale(double at) => c.Half(at) / t.Half;
                double left = s.Side(false).Lanes * t.LaneWidth, right = s.Side(true).Lanes * t.LaneWidth;
                foreach (var (from, to) in free)
                {
                    double a = Math.Max(from, s.Start), b = Math.Min(to, s.End);
                    if ((a > 0.05 && a == from) || (a < 0.05 && c.DeadStart)) a += 0.5;
                    if ((b < c.Length - 0.05 && b == to) || (b > c.Length - 0.05 && c.DeadEnd)) b -= 0.5;
                    if (b - a < 3) continue;
                    void Line(MarkingKind kind, double offset, double width, double dash, double gap) =>
                        Add(result, c, s, kind, a, b, q => offset * scale(q), width, dash, gap);
                    double divide = s.Divide;
                    if (t.Median == 0 && left > 0 && right > 0)
                    {
                        if (t.CentreLine == CentreLine.Dashed) Line(MarkingKind.Centre, divide, 0.12, 3, 6);
                        if (t.CentreLine == CentreLine.Solid) Line(MarkingKind.Centre, divide, 0.12, 0, 0);
                        if (t.CentreLine == CentreLine.Double) { Line(MarkingKind.Centre, divide - 0.12, 0.12, 0, 0); Line(MarkingKind.Centre, divide + 0.12, 0.12, 0, 0); }
                    }
                    if (t.LaneLines)
                        foreach (bool r in new[] { false, true })
                            for (int i = 1; i < s.Side(r).Lanes; i++)
                                Line(MarkingKind.Lane, divide + (r ? 1 : -1) * (t.Median / 2 + i * t.LaneWidth), 0.12, 2, 4);
                }
                // lines along the edge go on past a side road on the other side
                foreach (bool r in new[] { false, true })
                {
                    var side = s.Side(r);
                    if (side.BikeLane > 0 ? !rim.FullBikeLanes.TryGetValue((c.Index, r), out var lines) : !rim.Exposed.TryGetValue((c.Index, r), out lines) || !side.EdgeLine) continue;
                    foreach (var (from, to) in plan.Without(c, lines!, 0.4))
                    {
                        double a = Math.Max(from, s.Start), b = Math.Min(to, s.End), inside = side.BikeLane > 0 ? side.BikeLane : 0.25;
                        if (b - a > 1) Add(result, c, s, side.BikeLane > 0 ? MarkingKind.BikeLane : MarkingKind.Edge, a, b, q => (r ? 1 : -1) * (c.Half(q) - inside), 0.12, 0, 0);
                    }
                }
            }
        }
        foreach (var x in plan.Crossings.Where(x => x.Stripes))
        {
            // bars half a metre wide, half a metre apart, from kerb to kerb
            double mid = (x.From + x.To) / 2, half = x.Chain.Half(mid);
            int n = (int)Math.Floor((2 * half - 0.6 + 0.5) / 1.0);
            for (int i = 0; i < n; i++)
            {
                double at = (i - (n - 1) / 2.0) * 1.0;
                Add(result, x.Chain, x.Chain.SectionAt(mid), MarkingKind.Crossing, x.From, x.To, _ => at, 0.5, 0, 0);
            }
        }
        foreach (var (area, shape) in plan.Areas) if (area.Bays && area.Kind == AreaKind.CarPark && !shape.IsEmpty) Bays(result, area, shape, chains);
        return result;
    }

    /// <summary>Parking bays, 2.5 by 5 m, in rows along the longest side with 6 m to drive between them.</summary>
    private static void Bays(List<Marking> to, Area area, Region shape, List<Chain> roads)
    {
        var ring = shape.Rings.OrderByDescending(r => P2.Area(r)).First();
        int longest = Enumerable.Range(0, area.Outline.Count).MaxBy(i => P2.Distance(area.Outline[i], area.Outline[(i + 1) % area.Outline.Count]));
        P2 o = area.Outline[longest], u = (area.Outline[(longest + 1) % area.Outline.Count] - o).Unit(), v = u.Right;
        if (ring.Average(p => P2.Dot(p - o, v)) < 0) v = -v;
        double u0 = ring.Min(p => P2.Dot(p - o, u)), u1 = ring.Max(p => P2.Dot(p - o, u)), v1 = ring.Max(p => P2.Dot(p - o, v));
        const double deep = 5, wide = 2.5, aisle = 6, edge = 0.4;
        // only the pieces of road that come near this car park
        P2 low = new(ring.Min(p => p.X) - 30, ring.Min(p => p.Z) - 30), high = new(ring.Max(p => p.X) + 30, ring.Max(p => p.Z) + 30);
        var near = roads.SelectMany(c => Enumerable.Range(0, c.Points.Count - 1).Select(i => (A: c.Points[i], B: c.Points[i + 1], Half: c.Half(c.At[i]))))
            .Where(q => Math.Max(q.A.X, q.B.X) > low.X && Math.Min(q.A.X, q.B.X) < high.X && Math.Max(q.A.Z, q.B.Z) > low.Z && Math.Min(q.A.Z, q.B.Z) < high.Z).ToList();
        bool Free(P2 p)
        {
            if (!Shapes.Holds(shape, p)) return false;
            for (int i = 0; i < ring.Count; i++) if (p.ToSegment(ring[i], ring[(i + 1) % ring.Count], out _) < edge - 0.05) return false;
            return near.All(q => p.ToSegment(q.A, q.B, out _) > q.Half + 0.3);
        }
        int count = (int)Math.Floor((u1 - u0 - 2 * edge) / wide);
        double first = u0 + (u1 - u0 - count * wide) / 2;
        // rows: against the edge, an aisle, two back to back, an aisle, two back to back, ...
        int row = 0;
        for (double at = edge; at + deep <= v1 - edge + 1e-6; row++)
        {
            double back = row % 2 == 0 ? at : at + deep; // where the bays' closed end is
            var bays = new bool[count];
            for (int i = 0; i < count; i++)
            {
                P2 a = o + u * (first + i * wide);
                bays[i] = new[] { 0.02, 0.5, 0.98 }.All(s => new[] { 0.01, 0.35, 0.7, 0.99 }.All(q => Free(a + u * (wide * s) + v * (at + deep * q))));
            }
            for (int i = 0; i <= count; i++)
                if ((i > 0 && bays[i - 1]) || (i < count && bays[i]))
                {
                    P2 a = o + u * (first + i * wide);
                    to.Add(new Marking(MarkingKind.Bay, area.Id, 0.1, 0, 0, [a + v * at, a + v * (at + deep)]));
                }
            for (int i = 0; i < count; i++)
            {
                if (!bays[i] || row == 0) continue; // the first row ends at the kerb
                int j = i;
                while (j + 1 < count && bays[j + 1]) j++;
                if (row % 2 == 0) to.Add(new Marking(MarkingKind.Bay, area.Id, 0.1, 0, 0, [o + u * (first + i * wide) + v * back, o + u * (first + (j + 1) * wide) + v * back]));
                i = j;
            }
            at += deep + (row % 2 == 0 ? aisle : 0);
        }
    }

    private static void Add(List<Marking> to, Chain c, Section s, MarkingKind kind, double a, double b, Func<double, double> offset, double width, double dash, double gap)
    {
        var path = new List<P2>();
        foreach (double q in c.Stations(a, b))
        {
            var p = c.Beside(q, offset(q));
            // points that make no visible difference only cost triangles
            while (path.Count > 1 && path[^1].ToSegment(path[^2], p, out _) < 0.004) path.RemoveAt(path.Count - 1);
            path.Add(p);
        }
        to.Add(new Marking(kind, s.Road.Id, width, dash, gap, path));
    }
}

/// <summary>Lays the painted lines exactly on the plan's own triangles, a few millimetres up, so that they never sink into a slope.</summary>
internal sealed class MarkingMesher
{
    private const float Above = 0.006f;
    private readonly Plan _plan;
    private readonly Grid<int> _grid = new(8);
    private List<P2> _clipped = [], _other = [];

    /// <param name="plan">The ground.</param>
    /// <param name="everywhere">Whether things are laid on all of it, not only where vehicles drive.</param>
    public MarkingMesher(Plan plan, bool everywhere = false)
    {
        _plan = plan;
        for (int t = 0; t < plan.Triangles.Count; t++)
        {
            if (!everywhere && !plan.Owner[t].Driven) continue;
            var (a, b, c) = plan.Triangles[t];
            P2 p = plan.Vertices[a].ToP2(), q = plan.Vertices[b].ToP2(), r = plan.Vertices[c].ToP2();
            _grid.Add(new P2(Math.Min(p.X, Math.Min(q.X, r.X)), Math.Min(p.Z, Math.Min(q.Z, r.Z))), new P2(Math.Max(p.X, Math.Max(q.X, r.X)), Math.Max(p.Z, Math.Max(q.Z, r.Z))), t);
        }
    }

    public List<MeshPart> Build(IReadOnlyList<Marking> markings, string layer)
    {
        var part = new MeshPart("marking_white", layer);
        foreach (var m in markings)
        {
            var at = new List<double> { 0 };
            for (int i = 1; i < m.Path.Count; i++) at.Add(at[^1] + P2.Distance(m.Path[i - 1], m.Path[i]));
            double total = at[^1];
            if (m.Dash <= 0) { Stroke(part, m, at, 0, total); continue; }
            int n = (int)Math.Floor((total + m.Gap) / (m.Dash + m.Gap));
            double start = (total - (n * (m.Dash + m.Gap) - m.Gap)) / 2;
            for (int i = 0; i < n; i++) Stroke(part, m, at, start + i * (m.Dash + m.Gap), start + i * (m.Dash + m.Gap) + m.Dash);
        }
        return part.Triangles > 0 ? [part] : [];
    }

    /// <summary>The rails of tracks: two thin strips each.</summary>
    public MeshPart? Rails(Tracks tracks, IReadOnlyDictionary<string, Track> recipe, string layer)
    {
        const double width = 0.07;
        var part = new MeshPart("rail", layer);
        foreach (var c in tracks.Chains)
            foreach (int side in new[] { -1, 1 })
            {
                var path = new List<P2>();
                foreach (double s in c.Stations(0, c.Length))
                {
                    var p = c.Beside(s, side * (recipe[c.SectionAt(s).Road.Id].Gauge + width) / 2);
                    while (path.Count > 1 && path[^1].ToSegment(path[^2], p, out _) < 0.004) path.RemoveAt(path.Count - 1);
                    path.Add(p);
                }
                var at = new List<double> { 0 };
                for (int i = 1; i < path.Count; i++) at.Add(at[^1] + P2.Distance(path[i - 1], path[i]));
                Stroke(part, new Marking(MarkingKind.Edge, "", width, 0, 0, path), at, 0, at[^1]);
            }
        return part.Triangles > 0 ? part : null;
    }

    private void Stroke(MeshPart part, Marking m, List<double> at, double from, double to)
    {
        for (int i = 0; i + 1 < m.Path.Count; i++)
        {
            double a = Math.Max(from, at[i]), b = Math.Min(to, at[i + 1]);
            if (b - a < 1e-4) continue;
            P2 p = m.Path[i], q = m.Path[i + 1], d = (q - p).Unit();
            P2 ra = d.Right, rb = d.Right;
            if (a == at[i] && i > 0) ra = Chain.Mitre((p - m.Path[i - 1]).Unit(), d);
            if (b == at[i + 1] && i + 2 < m.Path.Count) rb = Chain.Mitre(d, (m.Path[i + 2] - q).Unit());
            P2 u = p + d * (a - at[i]), v = p + d * (b - at[i]);
            double h = m.Width / 2;
            Drape(part, [u - ra * h, v - rb * h, v + rb * h, u + ra * h]);
        }
    }

    private void Drape(MeshPart part, P2[] quad)
    {
        P2 min = new(quad.Min(p => p.X), quad.Min(p => p.Z)), max = new(quad.Max(p => p.X), quad.Max(p => p.Z));
        var cut = new List<(int T, List<P2> Shape)>();
        foreach (int t in _grid.In(min, max))
        {
            var (a, b, c) = _plan.Triangles[t];
            P2 p = _plan.Vertices[a].ToP2(), q = _plan.Vertices[b].ToP2(), r = _plan.Vertices[c].ToP2();
            _clipped.Clear();
            _clipped.AddRange(quad);
            Clip(p, q); Clip(q, r); Clip(r, p);
            if (_clipped.Count > 2 && P2.Area(_clipped) > 1e-6) cut.Add((t, _clipped.ToList()));
        }
        if (cut.Count == 0) return;
        double covered = cut.Sum(s => P2.Area(s.Shape)), whole = P2.Area(quad);
        // on ground that is flat here, the piece stays whole
        var first = Plane(cut[0].T);
        if (covered > whole * 0.999 && cut.All(s => { if (_plan.Owner[s.T].Raised != _plan.Owner[cut[0].T].Raised) return false; var (a, b, c) = _plan.Triangles[s.T]; return On(first, a) && On(first, b) && On(first, c); })) { Emit(part, quad, first); return; }
        foreach (var (t, shape) in cut) Emit(part, shape, Plane(t));

        bool On((double Y, double Dx, double Dz) f, int v)
        {
            var p = _plan.Vertices[v].ToP2();
            return Math.Abs(f.Y + f.Dx * p.X + f.Dz * p.Z - _plan.Height[v] - (_plan.Owner[cut[0].T].Raised ? _plan.Lift[v] : 0)) < 5e-4;
        }
    }

    private (double Y, double Dx, double Dz) Plane(int t)
    {
        var (a, b, c) = _plan.Triangles[t];
        P2 p = _plan.Vertices[a].ToP2(), u = _plan.Vertices[b].ToP2() - p, v = _plan.Vertices[c].ToP2() - p;
        double Up(int v) => _plan.Height[v] + (_plan.Owner[t].Raised ? _plan.Lift[v] : 0);
        double hp = Up(a), hu = Up(b) - hp, hv = Up(c) - hp, d = P2.Cross(u, v);
        double dx = (hu * v.Z - hv * u.Z) / d, dz = (hv * u.X - hu * v.X) / d;
        return (hp - dx * p.X - dz * p.Z, dx, dz);
    }

    private static void Emit(MeshPart part, IReadOnlyList<P2> shape, (double Y, double Dx, double Dz) f)
    {
        int first = part.Positions.Count;
        var normal = Vector3.Normalize(new Vector3((float)-f.Dx, 1, (float)-f.Dz));
        foreach (var p in shape)
        {
            part.Positions.Add(new Vector3((float)p.X, (float)(f.Y + f.Dx * p.X + f.Dz * p.Z) + Above, (float)p.Z));
            part.Normals.Add(normal);
            part.Uv.Add(new Vector2((float)p.X, (float)p.Z));
        }
        for (int i = 1; i + 1 < shape.Count; i++) part.Add(first, first + i + 1, first + i);
    }

    /// <summary>Keeps what lies to the right of a→b.</summary>
    private void Clip(P2 a, P2 b)
    {
        var (shape, result) = (_clipped, _other);
        result.Clear();
        var d = b - a;
        for (int i = 0; i < shape.Count; i++)
        {
            P2 p = shape[i], q = shape[(i + 1) % shape.Count];
            double sp = P2.Cross(d, p - a), sq = P2.Cross(d, q - a);
            if (sp >= 0) result.Add(p);
            if (sp > 0 && sq < 0 || sp < 0 && sq > 0) result.Add(P2.Lerp(p, q, sp / (sp - sq)));
        }
        (_clipped, _other) = (result, shape);
    }
}
