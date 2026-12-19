using System.Numerics;
using Roadworks.Geometry;
using Roadworks.Planning;
using Roadworks.Recipes;

namespace Roadworks.Meshing;

public enum MarkingKind { Centre, Lane, Edge, BikeLane }

/// <summary>One painted line as data: a path on the ground, its width, and its dash pattern (0, 0 for an unbroken line).</summary>
public sealed record Marking(MarkingKind Kind, string Road, double Width, double Dash, double Gap, IReadOnlyList<P2> Path);

/// <summary>Draws lane and edge lines between the junctions (D10).</summary>
internal static class MarkingPlanner
{
    public static List<Marking> Plan(List<Chain> chains, Rim rim)
    {
        var result = new List<Marking>();
        foreach (var c in chains)
        {
            var free = rim.Free(c);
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
                    if (!rim.Exposed.TryGetValue((c.Index, r), out var exposed) || (side.BikeLane == 0 && !side.EdgeLine)) continue;
                    foreach (var (from, to) in exposed)
                    {
                        double a = Math.Max(from, s.Start), b = Math.Min(to, s.End);
                        if (side.BikeLane > 0)
                        {
                            // only where the bike lane has its full width: not along its pointed ends
                            double point = side.BikeLane * 3;
                            if ((a > 0.05 && (a == from || a == s.Start)) || (a < 0.05 && c.DeadStart)) a += Ends(a, -1) ? point : 0;
                            if ((b < c.Length - 0.05 && (b == to || b == s.End)) || (b > c.Length - 0.05 && c.DeadEnd)) b -= Ends(b, 1) ? point : 0;
                            bool Ends(double at, int way) => at == from || at == to || c.Bike(at + way * 0.01, r) == 0;
                            if (b - a > 1) Add(result, c, s, MarkingKind.BikeLane, a, b, q => (r ? 1 : -1) * (c.Half(q) - side.BikeLane), 0.12, 0, 0);
                        }
                        else if (b - a > 1) Add(result, c, s, MarkingKind.Edge, a, b, q => (r ? 1 : -1) * (c.Half(q) - 0.25), 0.12, 0, 0);
                    }
                }
            }
        }
        return result;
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

    public MarkingMesher(Plan plan)
    {
        _plan = plan;
        for (int t = 0; t < plan.Triangles.Count; t++)
        {
            if (!plan.Owner[t].Driven) continue;
            var (a, b, c) = plan.Triangles[t];
            P2 p = plan.Vertices[a].ToP2(), q = plan.Vertices[b].ToP2(), r = plan.Vertices[c].ToP2();
            _grid.Add(new P2(Math.Min(p.X, Math.Min(q.X, r.X)), Math.Min(p.Z, Math.Min(q.Z, r.Z))), new P2(Math.Max(p.X, Math.Max(q.X, r.X)), Math.Max(p.Z, Math.Max(q.Z, r.Z))), t);
        }
    }

    public List<MeshPart> Build(IReadOnlyList<Marking> markings)
    {
        var part = new MeshPart("marking_white");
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
            var shape = quad.ToList();
            P2 p = _plan.Vertices[a].ToP2(), q = _plan.Vertices[b].ToP2(), r = _plan.Vertices[c].ToP2();
            Clip(ref shape, p, q); Clip(ref shape, q, r); Clip(ref shape, r, p);
            if (shape.Count > 2 && P2.Area(shape) > 1e-6) cut.Add((t, shape));
        }
        if (cut.Count == 0) return;
        double covered = cut.Sum(s => P2.Area(s.Shape)), whole = P2.Area(quad);
        // on ground that is flat here, the piece stays whole
        var first = Plane(cut[0].T);
        if (covered > whole * 0.999 && cut.All(s => { var (a, b, c) = _plan.Triangles[s.T]; return On(first, a) && On(first, b) && On(first, c); })) { Emit(part, quad, first); return; }
        foreach (var (t, shape) in cut) Emit(part, shape, Plane(t));

        bool On((double Y, double Dx, double Dz) f, int v)
        {
            var p = _plan.Vertices[v].ToP2();
            return Math.Abs(f.Y + f.Dx * p.X + f.Dz * p.Z - _plan.Height[v]) < 5e-4;
        }
    }

    private (double Y, double Dx, double Dz) Plane(int t)
    {
        var (a, b, c) = _plan.Triangles[t];
        P2 p = _plan.Vertices[a].ToP2(), u = _plan.Vertices[b].ToP2() - p, v = _plan.Vertices[c].ToP2() - p;
        double hp = _plan.Height[a], hu = _plan.Height[b] - hp, hv = _plan.Height[c] - hp, d = P2.Cross(u, v);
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
        for (int i = 1; i + 1 < shape.Count; i++) part.Indices.AddRange([first, first + i + 1, first + i]);
    }

    /// <summary>Keeps what lies to the right of a→b.</summary>
    private static void Clip(ref List<P2> shape, P2 a, P2 b)
    {
        var result = new List<P2>(shape.Count + 1);
        var d = b - a;
        for (int i = 0; i < shape.Count; i++)
        {
            P2 p = shape[i], q = shape[(i + 1) % shape.Count];
            double sp = P2.Cross(d, p - a), sq = P2.Cross(d, q - a);
            if (sp >= 0) result.Add(p);
            if (sp > 0 && sq < 0 || sp < 0 && sq > 0) result.Add(P2.Lerp(p, q, sp / (sp - sq)));
        }
        shape = result;
    }
}
