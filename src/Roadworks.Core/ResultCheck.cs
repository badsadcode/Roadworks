using System.Numerics;
using Roadworks.Geometry;
using Roadworks.Meshing;
using Roadworks.Planning;

namespace Roadworks;

/// <summary>
/// Looks at a finished network and says what is wrong with it. It trusts nothing about how the network was made: it works
/// from the triangles alone. Used by the tests on thousands of random networks, and free for games to use.
/// </summary>
public static class ResultCheck
{
    /// <summary>A triangle flatter than this (its smallest height, metres) is a sliver.</summary>
    public const double Sliver = 0.003;

    public static List<string> Check(RoadworksResult result)
    {
        var bad = new List<string>();
        foreach (var layer in result.Layers)
        {
            var found = new List<string>();
            CheckPlan(layer.Plan, found);
            CheckMeshes(layer, found);
            bad.AddRange(layer.Name == "ground" ? found : found.Select(f => layer.Name + ": " + f));
        }
        CheckSeams(result, bad);
        return bad;
    }

    private static void CheckPlan(Plan plan, List<string> bad)
    {
        void Say(string what, int vertex)
        {
            if (bad.Count < 30) bad.Add(FormattableString.Invariant($"{what} at ({plan.Vertices[vertex].X / 1000.0}, {plan.Vertices[vertex].Z / 1000.0})"));
        }
        var v = plan.Vertices;
        // every vertex once
        if (v.Distinct().Count() != v.Count) bad.Add("Two vertices in the same place.");
        // the ground beside a track's bed has come down to it
        var bed = new HashSet<int>();
        for (int t = 0; t < plan.Triangles.Count; t++) if (plan.Owner[t].Kind == Kind.Track) { var (a, b, c) = plan.Triangles[t]; bed.Add(a); bed.Add(b); bed.Add(c); }
        foreach (int i in bed.Order()) if (plan.Lift[i] > 0.001) Say(FormattableString.Invariant($"Step of {plan.Lift[i]:0.000} m beside a track"), i);
        // every triangle the right way round, and none too thin
        var edges = new Dictionary<(int, int), int>();
        double sum = 0;
        for (int t = 0; t < plan.Triangles.Count; t++)
        {
            var (a, b, c) = plan.Triangles[t];
            if (Exact.Orient(v[a], v[b], v[c]) <= 0) Say("Flipped or empty triangle", a);
            double area = plan.AreaOf(t), longest = Math.Max(Dist(a, b), Math.Max(Dist(b, c), Dist(c, a)));
            sum += area;
            if (2 * area / longest < Sliver) Say(FormattableString.Invariant($"Sliver {2 * area / longest * 1000:0.0} mm thin, {longest:0.0} m long"), a);
            if (plan.Owner[t].Kind == Kind.Outside) Say("Triangle without an owner", a);
            // an edge is walked once in each direction, or only once on the outside
            foreach (var e in new[] { (a, b), (b, c), (c, a) })
                if (!edges.TryAdd(e, t)) Say("Edge used twice in one direction (overlap)", e.Item1);
        }
        // the neighbours the plan names are the real ones
        for (int t = 0; t < plan.Triangles.Count; t++)
        {
            var (a, b, c) = plan.Triangles[t];
            var e = new[] { (c, b), (a, c), (b, a) };
            for (int i = 0; i < 3; i++)
                if (edges.GetValueOrDefault(e[i], -1) != plan.Across[3 * t + i]) Say("Wrong neighbour", a);
        }
        // the outer edge: closed rings that no vertex touches from the side (a crack would show as a vertex on an edge)
        var rim = edges.Keys.Where(e => !edges.ContainsKey((e.Item2, e.Item1))).OrderBy(e => e).ToList();
        var grid = new PointGrid(v.ToList(), 1000);
        for (int i = 0; i < v.Count; i++) grid.Add(i);
        var near = new List<int>();
        foreach (var (a, b) in rim)
        {
            grid.Along(v[a], v[b], 10, near);
            // the tip of the triangle standing on this edge may be close to it: that triangle fills what is between them
            var (p, q, r) = plan.Triangles[edges[(a, b)]];
            foreach (int w in near) if (w != a && w != b && w != p && w != q && w != r) Say("Crack: a vertex lies on an outer edge it does not belong to", w);
        }
        // no two triangles anywhere on the same ground, measured by another library's hands: the area of all triangles
        // together must be the area of the shape they cover
        if (bad.Count == 0)
        {
            var shape = Shapes.Union(plan.Triangles.Select(t => new[] { v[t.A].ToP2(), v[t.B].ToP2(), v[t.C].ToP2() }));
            double covered = shape.Rings.Sum(r => P2.Area(r));
            if (Math.Abs(covered - sum) > 0.02 + sum * 1e-6) bad.Add(FormattableString.Invariant($"Triangles have {sum:0.000} m2 but cover {covered:0.000} m2 (overlap)."));
            // holes are grass between roads; a tiny one would be a gap
            foreach (var r in shape.Rings)
            {
                double area = P2.Area(r), round = Enumerable.Range(0, r.Count).Sum(i => P2.Distance(r[i], r[(i + 1) % r.Count]));
                if (area < 0 && (-area < 0.25 || -2 * area / round < 0.05)) bad.Add(FormattableString.Invariant($"Gap of {-area:0.000} m2 at ({r[0].X:0.00}, {r[0].Z:0.00})."));
            }
        }
        double Dist(int a, int b) => P2.Distance(v[a].ToP2(), v[b].ToP2());
    }

    private static void CheckMeshes(BuiltLayer result, List<string> bad)
    {
        // all surfaces of a layer together form one closed sheet: an edge in space has exactly two faces, except the lower rim
        // of the skirt, the upper rim of a cutting and the seams to other layers
        var edges = new Dictionary<(Vector3, Vector3), int>();
        var lower = new HashSet<Vector3>();
        var down = new Dictionary<(float, float), float>();
        bool trench = result.Kind == LayerKind.Trench;
        foreach (var m in result.Meshes)
        {
            foreach (var p in m.Positions) if (!float.IsFinite(p.X + p.Y + p.Z)) { bad.Add("Broken position in " + m.Material); return; }
            foreach (var q in m.Normals) if (Math.Abs(q.Length() - 1) > 0.01) { bad.Add("Broken normal in " + m.Material); return; }
            if (m.Laid) continue;
            for (int i = 0; i < m.Indices.Count; i += 3)
                for (int k = 0; k < 3; k++)
                {
                    Vector3 a = m.Positions[m.Indices[i + k]], b = m.Positions[m.Indices[i + (k + 1) % 3]];
                    if (a == b) { bad.Add("Empty triangle in " + m.Material); continue; }
                    edges[(a, b)] = edges.GetValueOrDefault((a, b)) + 1;
                }
        }
        int open = 0;
        Vector3 where = default;
        foreach (var ((a, b), n) in edges)
        {
            int back = edges.GetValueOrDefault((b, a));
            if (n == back) continue;
            // open: allowed only as the lowest edge there
            if (n == 1 && back == 0 && result.Kind is LayerKind.Ground or LayerKind.Trench && IsLast(a) && IsLast(b)) continue;
            if (n == 1 && back == 0 && result.Kind is LayerKind.Trench or LayerKind.Tunnel && result.Seams.Any(s => On(s, a) && On(s, b))) continue;
            open++;
            where = a;
        }
        if (open > 0) bad.Add(FormattableString.Invariant($"{open} open edges in the surface, one at {where}."));

        static bool On((P2 A, P2 B) seam, Vector3 p) => new P2(p.X, p.Z).ToSegment(seam.A, seam.B, out _) < 0.04;
        bool IsLast(Vector3 p)
        {
            if (down.Count == 0)
                foreach (var ((a, b), _) in edges)
                    foreach (var q in new[] { a, b })
                        if (!down.TryGetValue((q.X, q.Z), out float y) || (trench ? q.Y > y : q.Y < y)) down[(q.X, q.Z)] = q.Y;
            return down[(p.X, p.Z)] == p.Y;
        }
    }

    /// <summary>
    /// Where a road goes from one layer onto another, no point of one side may lie on an edge of the other without being a
    /// corner there: that is where light shines through. (A bridge that begins on top of another road is fine: the
    /// ground goes on under it.)
    /// </summary>
    private static void CheckSeams(RoadworksResult result, List<string> bad)
    {
        foreach (var seam in result.Layers.SelectMany(l => l.Seams).Distinct())
        {
            var ends = new List<(string Layer, List<(Mm U, Mm V)> Edges)>();
            foreach (var l in result.Layers)
            {
                var edges = new List<(Mm, Mm)>();
                var p = l.Plan;
                bool On(int v) => p.Vertices[v].ToP2().ToSegment(seam.A, seam.B, out _) < 0.03;
                for (int t = 0; t < p.Triangles.Count; t++)
                    for (int i = 0; i < 3; i++)
                    {
                        if (p.Across[3 * t + i] >= 0) continue;
                        var (a, b, c) = p.Triangles[t];
                        var (u, v) = i == 0 ? (b, c) : i == 1 ? (c, a) : (a, b);
                        if (On(u) && On(v)) edges.Add((p.Vertices[u], p.Vertices[v]));
                    }
                if (edges.Count > 0) ends.Add((l.Name, edges));
            }
            foreach (var (layer, edges) in ends)
                foreach (var (other, points) in ends)
                {
                    if (layer == other) continue;
                    var cracks = points.SelectMany(e => new[] { e.U, e.V }).Distinct().Where(q =>
                        !edges.Any(e => e.U == q || e.V == q) && edges.Any(e => q.ToP2().ToSegment(e.U.ToP2(), e.V.ToP2(), out double t) < 0.03 && t is > 0 and < 1)).ToList();
                    if (cracks.Count > 0) bad.Add($"{layer} has no corner where {other} has one, at {string.Join(" ", cracks.Take(3).Select(q => q.ToP2()))}.");
                }
        }
    }

    /// <summary>A fingerprint of everything that was built: the same recipe gives the same one.</summary>
    public static string Fingerprint(RoadworksResult result)
    {
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        foreach (var m in result.Meshes)
        {
            hash.AppendData(System.Text.Encoding.UTF8.GetBytes(m.Material));
            hash.AppendData(System.Runtime.InteropServices.MemoryMarshal.AsBytes(m.Positions.ToArray().AsSpan()));
            hash.AppendData(System.Runtime.InteropServices.MemoryMarshal.AsBytes(m.Normals.ToArray().AsSpan()));
            hash.AppendData(System.Runtime.InteropServices.MemoryMarshal.AsBytes(m.Indices.ToArray().AsSpan()));
        }
        return Convert.ToHexString(hash.GetHashAndReset())[..16].ToLowerInvariant();
    }
}
