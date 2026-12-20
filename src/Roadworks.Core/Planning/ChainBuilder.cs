using Roadworks.Geometry;
using Roadworks.Recipes;

namespace Roadworks.Planning;

/// <summary>Joins the recipe's roads into chains and draws their middle lines.</summary>
internal static class ChainBuilder
{
    private readonly record struct Arm(Road Road, bool AtStart);

    /// <param name="recipe">The network.</param>
    /// <param name="driveways">Only the driveways, or everything but them: the two do not make junctions with each other.</param>
    public static List<Chain> Build(Recipe recipe, bool driveways = false)
    {
        var roads = recipe.Roads.Where(r => r.Driveway == driveways).ToList();
        var types = new Dictionary<string, RoadType>();
        foreach (var t in recipe.Types.Concat(RoadTypes.All)) types.TryAdd(t.Id, t);
        var nodes = recipe.Nodes.ToDictionary(n => n.Id);
        var arms = recipe.Nodes.ToDictionary(n => n.Id, _ => new List<Arm>());
        foreach (var r in roads) { arms[r.From].Add(new(r, true)); arms[r.To].Add(new(r, false)); }
        bool Through(string id) => nodes[id].Kind != NodeKind.Roundabout && arms[id].Count == 2 && arms[id][0].Road != arms[id][1].Road;

        var used = new HashSet<Road>();
        var chains = new List<Chain>();
        // first from every node that is not just passed through, then what is left: closed loops, cut at their first road
        foreach (bool loops in new[] { false, true })
            foreach (var road in roads)
                foreach (bool atStart in new[] { true, false })
                {
                    if (used.Contains(road) || (!loops && Through(atStart ? road.From : road.To))) continue;
                    var list = new List<(Road, bool)>();
                    var arm = new Arm(road, atStart);
                    string first = atStart ? road.From : road.To, end;
                    while (true)
                    {
                        used.Add(arm.Road);
                        list.Add((arm.Road, !arm.AtStart));
                        end = arm.AtStart ? arm.Road.To : arm.Road.From;
                        if (!Through(end) || end == first) break;
                        var next = arms[end][0].Road == arm.Road ? arms[end][1] : arms[end][0];
                        if (used.Contains(next.Road)) break;
                        arm = next;
                    }
                    chains.Add(Draw(chains.Count, list, nodes, types, (id, kind) => nodes[id].Kind == kind && arms[id].Count == 1));
                }
        return chains;
    }

    private sealed record Knot(P2 P, int RoadBefore, int RoadAfter);

    private static Chain Draw(int index, List<(Road Road, bool Reversed)> roads, Dictionary<string, Node> nodes, Dictionary<string, RoadType> types, Func<string, NodeKind, bool> ends)
    {
        // all recipe points of the chain, without repeats
        var knots = new List<Knot>();
        string start = roads[0].Reversed ? roads[0].Road.To : roads[0].Road.From, end = start;
        for (int i = 0; i < roads.Count; i++)
        {
            var (r, rev) = roads[i];
            var pts = new List<P2> { nodes[r.From].At };
            pts.AddRange(r.Via);
            pts.Add(nodes[r.To].At);
            if (rev) pts.Reverse();
            end = rev ? r.From : r.To;
            for (int k = i == 0 ? 0 : 1; k < pts.Count; k++)
            {
                var knot = new Knot(pts[k], k == 0 ? i - 1 : i, k == pts.Count - 1 ? i + 1 : i);
                if (knots.Count > 0 && P2.Distance(knots[^1].P, pts[k]) < 0.1)
                    knots[^1] = knots[^1] with { RoadAfter = knot.RoadAfter };
                else knots.Add(knot);
            }
        }
        if (knots.Count == 1) knots.Add(new Knot(knots[0].P + new P2(0.5, 0), 0, roads.Count)); // cannot happen after RecipeCheck

        int n = knots.Count;
        bool Smooth(int seg) => roads[Math.Clamp(knots[seg].RoadAfter, 0, roads.Count - 1)].Road.Curve == CurveKind.Smooth;
        double Radius(int k) => Math.Max(Bend(knots[k].RoadBefore), Bend(knots[k].RoadAfter));
        double Bend(int road) => roads[Math.Clamp(road, 0, roads.Count - 1)].Road.BendRadius;
        double HalfOf(int k) => types[roads[Math.Clamp(knots[k].RoadAfter, 0, roads.Count - 1)].Road.Type].Half;

        // corners between straight lines become arcs; smooth stretches leave straight ones in their direction
        var line = new List<P2>();
        var joints = new Dictionary<int, P2>(); // knot → its place on the line
        var cut = new double[n];
        for (int k = 1; k + 1 < n; k++)
        {
            if (Smooth(k - 1) || Smooth(k)) continue;
            P2 a = knots[k].P - knots[k - 1].P, b = knots[k + 1].P - knots[k].P;
            double turn = Math.Abs(Math.Atan2(P2.Cross(a, b), P2.Dot(a, b)));
            if (turn < 0.005) continue;
            cut[k] = Math.Min(Radius(k) * Math.Tan(Math.Min(turn, 3.0) / 2), 0.48 * Math.Min(a.Length, b.Length));
        }
        for (int k = 0; k < n; k++)
        {
            var p = knots[k].P;
            if (cut[k] > 0.01)
            {
                P2 d1 = (p - knots[k - 1].P).Unit(), d2 = (knots[k + 1].P - p).Unit();
                double turn = Math.Atan2(P2.Cross(d1, d2), P2.Dot(d1, d2));
                double radius = cut[k] / Math.Tan(Math.Abs(turn) / 2);
                P2 from = p - d1 * cut[k], centre = from + d1.Right * (Math.Sign(turn) * radius);
                int half = Math.Max(1, (int)Math.Ceiling(Math.Abs(turn) / 2 / Shapes.Step(radius + HalfOf(k))));
                for (int i = 0; i <= 2 * half; i++)
                {
                    var q = centre + Shapes.Turn(from - centre, turn * i / (2 * half));
                    Append(line, q);
                    if (i == half) joints[k] = q;
                }
            }
            else { Append(line, p); joints[k] = p; }

            if (k + 1 < n && Smooth(k))
            {
                P2 a = p, b = knots[k + 1].P;
                P2 ta = Tangent(k, true), tb = Tangent(k + 1, false);
                Curve(line, a, ta, b, tb, 0, 1, HalfOf(k), 0);
            }
        }

        // the slope of the smooth curve at a knot, scaled to the segment before or after it (centripetal Catmull-Rom)
        P2 Tangent(int k, bool after)
        {
            P2 here = knots[k].P, own = after ? knots[k + 1].P - here : here - knots[k - 1].P;
            if (k == 0 || k == n - 1) return own;
            if (!Smooth(k - 1)) return (here - knots[k - 1].P).Unit() * own.Length;
            if (!Smooth(k)) return (knots[k + 1].P - here).Unit() * own.Length;
            P2 a = here - knots[k - 1].P, b = knots[k + 1].P - here;
            double t1 = Math.Sqrt(a.Length), t2 = Math.Sqrt(b.Length);
            return (a * (1 / t1) - (a + b) * (1 / (t1 + t2)) + b * (1 / t2)) * (after ? t2 : t1);
        }

        // running distance, then the sections and the points where widths change
        var at = Measure(line);
        double Find(P2 p)
        {
            double best = double.MaxValue, s = 0;
            for (int i = 0; i + 1 < line.Count; i++)
            {
                double d = p.ToSegment(line[i], line[i + 1], out double t);
                if (d < best - 1e-9) { best = d; s = at[i] + t * (at[i + 1] - at[i]); }
            }
            return s;
        }
        var bounds = new double[roads.Count + 1];
        bounds[^1] = at[^1];
        for (int i = 1; i < roads.Count; i++)
        {
            int k = knots.FindIndex(q => q.RoadBefore < i && q.RoadAfter >= i);
            bounds[i] = Math.Clamp(Find(joints[k]), bounds[i - 1], at[^1]);
        }
        var sections = new List<Section>();
        for (int i = 0; i < roads.Count; i++)
            if (bounds[i + 1] - bounds[i] > 0.01 || roads.Count == 1)
                sections.Add(new Section(roads[i].Road, types[roads[i].Road.Type], roads[i].Reversed, bounds[i], bounds[i + 1]));
        var chain = new Chain { Index = index, From = nodes[start], To = nodes[end], Sections = sections, Points = line, At = at, 
            DeadStart = ends(start, NodeKind.Auto), DeadEnd = ends(end, NodeKind.Auto), CutStart = ends(start, NodeKind.OpenEnd), CutEnd = ends(end, NodeKind.OpenEnd) };
        foreach (double s in chain.Changes().ToList())
        {
            int i = at.BinarySearch(s);
            if (i >= 0) continue;
            i = ~i;
            if (i == 0 || i == at.Count || s - at[i - 1] < 0.005 || at[i] - s < 0.005) continue;
            line.Insert(i, P2.Lerp(line[i - 1], line[i], (s - at[i - 1]) / (at[i] - at[i - 1])));
            at.Insert(i, s);
        }
        return chain;
    }

    private static List<double> Measure(List<P2> line)
    {
        var at = new List<double>(line.Count) { 0 };
        for (int i = 1; i < line.Count; i++) at.Add(at[^1] + P2.Distance(line[i - 1], line[i]));
        return at;
    }

    private static void Append(List<P2> line, P2 p)
    {
        if (line.Count == 0 || P2.Distance(line[^1], p) > 0.01) line.Add(p);
        else if (line.Count > 1) line[^1] = p;
    }

    /// <summary>Adds the curve after its first point, with more points where it bends more.</summary>
    private static void Curve(List<P2> line, P2 a, P2 ta, P2 b, P2 tb, double t0, double t1, double half, int depth)
    {
        P2 At(double t)
        {
            double t2 = t * t, t3 = t2 * t;
            return a * (2 * t3 - 3 * t2 + 1) + ta * (t3 - 2 * t2 + t) + b * (3 * t2 - 2 * t3) + tb * (t3 - t2);
        }
        P2 p = At(t0), q = At(t1);
        bool flat = depth >= 12;
        if (!flat && depth >= 1)
        {
            // the road's edge swings wider than its middle, so the line is judged at the outer edge
            P2 m1 = At(t0 + (t1 - t0) * 0.25), m2 = At((t0 + t1) / 2), m3 = At(t0 + (t1 - t0) * 0.75);
            P2 u = (m1 - p).Unit(), v = (q - m3).Unit();
            double bend = Math.Abs(Math.Atan2(P2.Cross(u, v), P2.Dot(u, v)));
            double off = Math.Max(m2.ToSegment(p, q, out _), Math.Max(m1.ToSegment(p, q, out _), m3.ToSegment(p, q, out _)));
            flat = off + half * bend * bend / 8 < Shapes.CurveTolerance || P2.Distance(p, q) < 0.2;
        }
        if (flat) { Append(line, q); return; }
        double m = (t0 + t1) / 2;
        Curve(line, a, ta, b, tb, t0, m, half, depth + 1);
        Curve(line, a, ta, b, tb, m, t1, half, depth + 1);
    }
}
