using Roadworks.Geometry;

namespace Roadworks.Planning;

/// <summary>
/// One claim on the ground: a shape and what it would be. Of all claims on a spot the first in the list wins.
/// <paramref name="NeedsRoad"/>: only counts on the carriageway. <paramref name="Undecided"/>: the surface follows from the neighbours.
/// Track beds have a rule of their own, wherever they are in the list: they win from everything that is not driven on.
/// </summary>
internal sealed record Claim(Ground Ground, Region Shape, bool NeedsRoad = false, bool Undecided = false);

/// <summary>
/// Turns claims into a plan: draw all outlines on one sheet, triangulate it once, read off who owns each triangle,
/// rub out the lines nobody needs, triangulate what is left (docs/CONCEPT.md).
/// </summary>
internal static class Divider
{
    public sealed record Result(List<Mm> Vertices, List<(int, int, int)> Triangles, List<Ground> Owner, List<int> Across);

    /// <param name="claims">In order of priority.</param>
    /// <param name="road">Number of the claim that is the carriageway as a whole.</param>
    /// <param name="deviation">How far outlines may be moved to save triangles, metres.</param>
    /// <param name="dropKerbs">Give the kerb strips to their neighbours (distant versions).</param>
    /// <param name="bendsAt">Where a straight line between two spots needs a vertex because the ground is not straight (0..1), or a negative number.</param>
    /// <param name="decide">For undecided claims: picks from the neighbours (most shared edge first) and a spot inside.</param>
    /// <param name="nails">Points that stay exactly where they are wherever an outline comes by: where this sheet meets another.</param>
    /// <param name="pins">Short lines on which the outlines must have vertices.</param>
    public static Result Divide(IReadOnlyList<Claim> claims, int road, double deviation, bool dropKerbs, Func<P2, P2, double> bendsAt, Func<Ground, List<Ground>, P2, Ground> decide, IReadOnlyList<(P2, P2)> pins, IReadOnlyList<P2> nails)
    {
        if (claims.Count > Tag.Claims) throw new InvalidOperationException("Too many kinds of ground in one plan.");
        var sheet = Arrangement.Borrow();
        try { return Divide(sheet, claims, road, deviation, dropKerbs, bendsAt, decide, pins, nails); }
        finally { Arrangement.Return(sheet); }
    }

    private static Result Divide(Arrangement sheet, IReadOnlyList<Claim> claims, int road, double deviation, bool dropKerbs, Func<P2, P2, double> bendsAt, Func<Ground, List<Ground>, P2, Ground> decide, IReadOnlyList<(P2, P2)> pins, IReadOnlyList<P2> nails)
    {
        sheet.Nail(nails);
        // the carriageway first: where vertices are merged, the earlier one keeps its place
        sheet.Add(claims[road].Shape, road);
        for (int i = 0; i < claims.Count; i++) if (i != road) sheet.Add(claims[i].Shape, i);
        if (sheet.Lines.Count == 0) return new([], [], [], []);
        sheet.Settle();

        // ---- who owns what
        var lines = sheet.Lines;
        var (tri, map) = Triangulate(sheet.Points, lines.Select(l => (l.U, l.V)).ToList());
        var tags = new Dictionary<long, Tag>(lines.Count);
        foreach (var (u, v, tag) in lines) tags[CellKey.Of(map[u], map[v])] = tag;

        var labels = new List<Ground> { default };
        var open = new List<bool> { false };
        int Label(Ground g, bool undecided)
        {
            for (int i = 0; i < labels.Count; i++) if (labels[i] == g && open[i] == undecided) return i;
            labels.Add(g); open.Add(undecided);
            return labels.Count - 1;
        }
        int Read(Tag winding)
        {
            Span<bool> has = stackalloc bool[claims.Count];
            winding.Read(has);
            int first = -1, bed = -1;
            for (int i = 0; i < claims.Count; i++)
            {
                if (!has[i] || (claims[i].NeedsRoad && !has[road])) continue;
                if (claims[i].Ground.Kind == Kind.Track) { if (bed < 0) bed = i; }
                else if (first < 0) first = i;
            }
            if (bed >= 0 && (first < 0 || !claims[first].Ground.Driven)) first = bed;
            return first < 0 ? 0 : Label(claims[first].Ground, claims[first].Undecided);
        }
        int n = tri.TriangleCount;
        var owner = new int[n];
        Array.Fill(owner, -1);
        var wind = new Tag[n];
        var todo = new Stack<int>();
        int seed = 0;
        while (!tri.IsOuter(seed)) seed++;
        owner[seed] = 0;
        todo.Push(seed);
        var read = new Dictionary<Tag, int> { [default] = 0 };
        while (todo.Count > 0)
        {
            int t = todo.Pop();
            for (int i = 0; i < 3; i++)
            {
                int u = tri.Neighbour(t, i);
                if (u < 0 || owner[u] >= 0) continue;
                var w = wind[t];
                if (tri.IsFixed(t, i))
                {
                    // t lies to the right of its own edge a→b; u to the left
                    int a = tri.Corner(t, (i + 1) % 3), b = tri.Corner(t, (i + 2) % 3);
                    if (tags.TryGetValue(CellKey.Of(a, b), out var tag)) w -= tag;
                    else if (tags.TryGetValue(CellKey.Of(b, a), out tag)) w += tag;
                }
                wind[u] = w;
                if (!read.TryGetValue(w, out int l)) read[w] = l = Read(w);
                owner[u] = l;
                todo.Push(u);
            }
        }
        Tidy(tri, owner, labels, open, Label, decide, dropKerbs);

        // ---- only lines between different owners stay
        var graph = new Outlines(tri.Points);
        for (int t = 0; t < n; t++)
            for (int i = 0; i < 3; i++)
            {
                int u = tri.Neighbour(t, i);
                if (u < t || owner[u] == owner[t]) continue;
                graph.Add(tri.Corner(t, (i + 1) % 3), tri.Corner(t, (i + 2) % 3), owner[t], owner[u]);
            }
        Triangulation.Return(tri);
        graph.Simplify(deviation, nails.Select(Mm.From).ToHashSet());
        graph.Pin(pins);
        graph.Split(bendsAt);

        // ---- the final triangles
        Triangulation end;
        List<(int U, int V, int Right, int Left)> final;
        int[] map2;
        for (int round = 0; ; round++)
        {
            final = graph.Lines().ToList();
            if (final.Count == 0) return new([], [], [], []);
            (end, map2) = Triangulate(graph.Points, final.Select(l => (l.U, l.V)).ToList());
            AddInside(end, final, map2, bendsAt);
            end.Thicken(0.02);
            // in a narrow strip a splinter can be unavoidable with the points there are; one more, opposite it, helps
            if (round == 3 || !graph.Widen(Splinters(end, map2))) break;
            Triangulation.Return(end);
        }
        var belongs = Flood(end, final, map2);

        var verts = new List<Mm>();
        var number = new int[end.Points.Count];
        Array.Fill(number, -1);
        int Number(int v)
        {
            if (number[v] < 0) { number[v] = verts.Count; verts.Add(end.Points[v]); }
            return number[v];
        }
        var place = new int[end.TriangleCount];
        var triangles = new List<(int, int, int)>();
        var grounds = new List<Ground>();
        for (int t = 0; t < end.TriangleCount; t++)
        {
            place[t] = belongs[t] > 0 ? triangles.Count : -1;
            if (belongs[t] <= 0) continue;
            triangles.Add((Number(end.Corner(t, 0)), Number(end.Corner(t, 1)), Number(end.Corner(t, 2))));
            grounds.Add(labels[belongs[t]]);
        }
        var across = new List<int>(triangles.Count * 3);
        for (int t = 0; t < end.TriangleCount; t++)
            if (place[t] >= 0)
                for (int i = 0; i < 3; i++) across.Add(end.Neighbour(t, i) is >= 0 and var u ? place[u] : -1);
        Triangulation.Return(end);
        return new(verts, triangles, grounds, across);
    }

    private static (Triangulation, int[]) Triangulate(IReadOnlyList<Mm> points, List<(int U, int V)> lines)
    {
        var map = new int[points.Count];
        Array.Fill(map, -1);
        var used = new List<int>();
        Mm min = new(long.MaxValue, long.MaxValue), max = new(long.MinValue, long.MinValue);
        void Use(int i)
        {
            if (map[i] == -2) return;
            map[i] = -2;
            used.Add(i);
            var p = points[i];
            min = new(Math.Min(min.X, p.X), Math.Min(min.Z, p.Z));
            max = new(Math.Max(max.X, p.X), Math.Max(max.Z, p.Z));
        }
        foreach (var (u, v) in lines) { Use(u); Use(v); }
        var tri = Triangulation.Borrow(min, max);
        // rows of 20 m, back and forth: neighbours in the list are neighbours on the ground, which keeps searching short
        long Row(int i) => (points[i].Z - min.Z) / 20_000;
        foreach (int i in used.OrderBy(Row).ThenBy(i => Row(i) % 2 == 0 ? points[i].X : -points[i].X).ThenBy(i => points[i].Z))
            map[i] = tri.Add(points[i]);
        foreach (var (u, v) in lines) tri.Fix(map[u], map[v]);
        return (tri, map);
    }

    /// <summary>Settles undecided surfaces and gives crumbs to their neighbours.</summary>
    private static void Tidy(Triangulation tri, int[] owner, List<Ground> labels, List<bool> open, Func<Ground, bool, int> label, Func<Ground, List<Ground>, P2, Ground> decide, bool dropKerbs)
    {
        P2 At(int t, int i) => tri.Points[tri.Corner(t, i % 3)].ToP2();
        for (int round = 0; round < 6; round++)
        {
            bool changed = false;
            var seen = new bool[owner.Length];
            var part = new List<int>();
            // the world outside comes first, so that what is left of "outside" afterwards are holes
            int away = 0;
            while (!tri.IsOuter(away)) away++;
            var flood = new Stack<int>([away]);
            seen[away] = true;
            while (flood.Count > 0)
            {
                int t = flood.Pop();
                for (int i = 0; i < 3; i++)
                    if (tri.Neighbour(t, i) is >= 0 and var u && !seen[u] && owner[u] == 0) { seen[u] = true; flood.Push(u); }
            }
            for (int s = 0; s < owner.Length; s++)
            {
                if (seen[s]) continue;
                part.Clear();
                part.Add(s);
                seen[s] = true;
                double area = 0, around = 0;
                var beside = new SortedDictionary<int, double>();
                for (int k = 0; k < part.Count; k++)
                {
                    int t = part[k];
                    P2 a = At(t, 0);
                    area += P2.Cross(At(t, 1) - a, At(t, 2) - a) / 2;
                    for (int i = 0; i < 3; i++)
                    {
                        int u = tri.Neighbour(t, i);
                        if (owner[u] == owner[s]) { if (!seen[u]) { seen[u] = true; part.Add(u); } continue; }
                        double l = P2.Distance(At(t, i + 1), At(t, i + 2));
                        around += l;
                        beside[owner[u]] = beside.GetValueOrDefault(owner[u]) + l;
                    }
                }
                int now = owner[s], become = now;
                bool crumb = now == 0 ? area < 1 || 2 * area / around < 0.12 : area < 0.02 || (area < 1 && 2 * area / around < 0.04);
                var near = beside.OrderByDescending(q => q.Value).ThenBy(q => q.Key).Select(q => q.Key).ToList();
                if (near.Count == 0) continue; // a neighbour joined it a moment ago; the next round sees them as one
                if (open[now])
                    become = label(decide(labels[now], near.Where(q => !open[q]).Select(q => labels[q]).ToList(), (At(s, 0) + At(s, 1) + At(s, 2)) * (1 / 3.0)), false);
                else if (crumb) become = near[0];
                else if (dropKerbs && labels[now].Kind == Kind.Kerb)
                {
                    int to = near.FindIndex(q => labels[q].Raised && labels[q].Kind != Kind.Kerb);
                    if (to >= 0) become = near[to];
                }
                if (become == now) continue;
                foreach (int t in part) owner[t] = become;
                changed = true;
            }
            if (!changed) break;
        }
    }

    /// <summary>Adds vertices inside areas where the ground needs them.</summary>
    private static void AddInside(Triangulation tri, List<(int U, int V, int Right, int Left)> lines, int[] map, Func<P2, P2, double> bendsAt)
    {
        for (int round = 0; round < 12; round++)
        {
            var belongs = Flood(tri, lines, map);
            var add = new List<Mm>();
            for (int t = 0; t < tri.TriangleCount; t++)
            {
                if (belongs[t] <= 0) continue;
                for (int i = 0; i < 3; i++)
                {
                    if (tri.IsFixed(t, i) || tri.Neighbour(t, i) < t) continue;
                    P2 a = tri.Points[tri.Corner(t, (i + 1) % 3)].ToP2(), b = tri.Points[tri.Corner(t, (i + 2) % 3)].ToP2();
                    if (P2.Distance(a, b) < 1) continue;
                    double at = bendsAt(a, b);
                    if (at > 0) add.Add(Mm.From(P2.Lerp(a, b, at)));
                }
            }
            if (add.Count == 0) return;
            // not closer than a hand to what is there: the ground is followed well enough and no thin triangle appears
            var grid = new PointGrid(tri.Points, 1000);
            for (int i = 3; i < tri.Points.Count; i++) grid.Add(i);
            bool any = false;
            foreach (var p in add)
            {
                if (grid.Nearest(p, 300) >= 0 || BesideLine(tri, p)) continue;
                grid.Add(tri.Add(p));
                any = true;
            }
            if (!any) return;
        }
    }

    /// <summary>For every triangle thinner than 5 mm: its flat corner, and the fixed lines on the far side of its long edge.</summary>
    private static List<(Mm At, int U, int V)> Splinters(Triangulation tri, int[] map)
    {
        var found = new List<(Mm, int, int)>();
        var back = new Dictionary<int, int>();
        for (int i = 0; i < map.Length; i++) if (map[i] >= 0) back[map[i]] = i;
        for (int t = 0; t < tri.TriangleCount; t++)
        {
            if (tri.IsOuter(t)) continue;
            P2 At(int i) => tri.Points[tri.Corner(t, i % 3)].ToP2();
            int flat = Enumerable.Range(0, 3).MaxBy(i => P2.Distance(At(i + 1), At(i + 2)));
            P2 a = At(flat + 1), b = At(flat + 2);
            if (P2.Cross(b - a, At(flat) - a) / P2.Distance(a, b) >= 0.005 || tri.IsFixed(t, flat)) continue;
            int u = tri.Neighbour(t, flat);
            for (int i = 0; i < 3; i++)
                if (tri.IsFixed(u, i) && back.TryGetValue(tri.Corner(u, (i + 1) % 3), out int p) && back.TryGetValue(tri.Corner(u, (i + 2) % 3), out int q))
                    found.Add((tri.Points[tri.Corner(t, flat)], p, q));
        }
        return found;
    }

    private static bool BesideLine(Triangulation tri, Mm p)
    {
        int t = tri.Find(p);
        for (int i = 0; i < 3; i++)
            if (tri.IsFixed(t, i) && p.ToP2().ToSegment(tri.Points[tri.Corner(t, (i + 1) % 3)].ToP2(), tri.Points[tri.Corner(t, (i + 2) % 3)].ToP2(), out _) < 0.04) return true;
        return false;
    }

    /// <summary>The owner of every triangle, read from the lines around it.</summary>
    private static int[] Flood(Triangulation tri, List<(int U, int V, int Right, int Left)> lines, int[] map)
    {
        var sides = new Dictionary<long, int>(lines.Count * 2);
        foreach (var (u, v, right, left) in lines) { sides[CellKey.Of(map[u], map[v])] = right; sides[CellKey.Of(map[v], map[u])] = left; }
        int n = tri.TriangleCount;
        var owner = new int[n];
        Array.Fill(owner, -1);
        var todo = new Stack<int>();
        int Side(int t, int i) => sides[CellKey.Of(tri.Corner(t, (i + 1) % 3), tri.Corner(t, (i + 2) % 3))];
        for (int s = 0; s < n; s++)
        {
            if (owner[s] >= 0) continue;
            int found = -1;
            for (int i = 0; i < 3 && found < 0; i++)
                if (tri.IsFixed(s, i)) found = Side(s, i);
            if (found < 0) continue;
            owner[s] = found;
            todo.Push(s);
            while (todo.Count > 0)
            {
                int t = todo.Pop();
                for (int i = 0; i < 3; i++)
                {
                    if (tri.IsFixed(t, i))
                    {
                        if (Side(t, i) != found) throw new InvalidOperationException("Two owners claim one area.");
                        continue;
                    }
                    int u = tri.Neighbour(t, i);
                    if (u >= 0 && owner[u] < 0) { owner[u] = found; todo.Push(u); }
                }
            }
        }
        return owner;
    }
}
