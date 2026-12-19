using System.Numerics;
using Roadworks.Geometry;
using Roadworks.Planning;
using Roadworks.Recipes;

namespace Roadworks.Meshing;

/// <summary>
/// Lifts the plan into 3D. Every plan vertex gives at most three points: on the road, on the kerb, and under the outer
/// edge. Wherever the two sides of an edge stand at different heights, a wall joins the same two vertices (D9).
/// </summary>
internal sealed class SurfaceMesher(Plan plan, BuildOptions options)
{
    private enum Level { Road, Raised, Under }
    private readonly Dictionary<string, MeshPart> _parts = [];
    private readonly Dictionary<(string, int, Level, Vector3), int> _made = [];

    private Vector3 Point(int v, Level level)
    {
        var p = plan.Vertices[v].ToP2();
        double y = plan.Height[v] + (level == Level.Raised ? plan.Lift[v] : level == Level.Under ? -options.Skirt : 0);
        return new Vector3((float)p.X, (float)y, (float)p.Z);
    }

    private MeshPart Part(string material) => _parts.TryGetValue(material, out var p) ? p : _parts[material] = new MeshPart(material);

    private int Vertex(string material, int v, Level level, Vector3 normal, Vector2 uv, bool share)
    {
        if (share && _made.TryGetValue((material, v, level, normal), out int i)) return i;
        var part = Part(material);
        i = part.Positions.Count;
        part.Positions.Add(Point(v, level)); part.Normals.Add(normal); part.Uv.Add(uv);
        if (share) _made[(material, v, level, normal)] = i;
        return i;
    }

    public List<MeshPart> Build()
    {
        int n = plan.Triangles.Count;
        // one normal per vertex and level, so that light runs on across materials
        var normals = new Vector3[plan.Vertices.Count * 2];
        for (int t = 0; t < n; t++)
        {
            var (a, b, c) = plan.Triangles[t];
            var level = plan.Owner[t].Raised ? Level.Raised : Level.Road;
            Vector3 p = Point(a, level), up = Vector3.Cross(Point(c, level) - p, Point(b, level) - p);
            foreach (int v in (ReadOnlySpan<int>)[a, b, c]) normals[v * 2 + (int)level] += up;
        }
        for (int t = 0; t < n; t++)
        {
            var (a, b, c) = plan.Triangles[t];
            var owner = plan.Owner[t];
            var level = owner.Raised ? Level.Raised : Level.Road;
            int Top(int v)
            {
                var p = plan.Vertices[v].ToP2();
                return Vertex(owner.Name, v, level, Vector3.Normalize(normals[v * 2 + (int)level]), new Vector2((float)p.X, (float)p.Z), true);
            }
            int i = Top(a), j = Top(b), k = Top(c);
            Part(owner.Name).Indices.AddRange([i, k, j]); // the plan turns right seen from above; upward faces turn left
        }
        Walls();
        return _parts.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Value).ToList();
    }

    private readonly record struct Wall(int A, int B, Level Top, Level Bottom, string Material);

    private void Walls()
    {
        var walls = new List<Wall>();
        var low = new bool[plan.Vertices.Count]; // touched by ground at road level
        for (int t = 0; t < plan.Triangles.Count; t++)
            if (!plan.Owner[t].Raised) { var (a, b, c) = plan.Triangles[t]; low[a] = low[b] = low[c] = true; }
        for (int t = 0; t < plan.Triangles.Count; t++)
        {
            var (a, b, c) = plan.Triangles[t];
            var owner = plan.Owner[t];
            for (int i = 0; i < 3; i++)
            {
                // the edge with this triangle on its right; a wall faces left, away from it
                var (u, v) = i == 0 ? (b, c) : i == 1 ? (c, a) : (a, b);
                int o = plan.Across[3 * t + i];
                string stone = owner.Kind is Kind.Pavement && !options.Kerbs || owner.Raised ? "kerb" : owner.Name;
                if (o < 0) { if (options.Skirt > 0) walls.Add(new(u, v, owner.Raised ? Level.Raised : Level.Road, Level.Under, stone)); }
                else if (owner.Raised && !plan.Owner[o].Raised && (plan.Lift[u] > 0 || plan.Lift[v] > 0)) walls.Add(new(u, v, Level.Raised, Level.Road, stone));
            }
        }
        // smooth light round curved kerbs: walls that meet at a small angle share their normal
        Vector3 Facing(Wall w)
        {
            P2 d = (plan.Vertices[w.B].ToP2() - plan.Vertices[w.A].ToP2()).Unit();
            return new Vector3((float)d.Z, 0, (float)-d.X);
        }
        var starts = walls.ToLookup(w => (w.A, w.Top, w.Bottom));
        var ends = walls.ToLookup(w => (w.B, w.Top, w.Bottom));
        Vector3 Soft(Wall w, IEnumerable<Wall> others)
        {
            Vector3 f = Facing(w), sum = f;
            foreach (var o in others) if (Vector3.Dot(Facing(o), f) is > 0.82f and var _) sum += Facing(o);
            return Vector3.Normalize(sum);
        }
        foreach (var w in walls)
        {
            Vector3 na = Soft(w, ends[(w.A, w.Top, w.Bottom)]), nb = Soft(w, starts[(w.B, w.Top, w.Bottom)]);
            P2 pa = plan.Vertices[w.A].ToP2(), pb = plan.Vertices[w.B].ToP2(), d = (pb - pa).Unit();
            int V(int v, Level l, Vector3 normal) => Vertex(w.Material, v, l, normal, new Vector2((float)P2.Dot(plan.Vertices[v].ToP2(), d), Point(v, l).Y), false);
            // down one side, up the other. Where a low wall ends against a tall one, the tall one gets its corner too
            var corners = new List<int> { V(w.A, w.Top, na), V(w.B, w.Top, nb) };
            if (Step(w.B)) corners.Add(V(w.B, Level.Road, nb));
            if (Point(w.B, w.Top) != Point(w.B, w.Bottom)) corners.Add(V(w.B, w.Bottom, nb));
            if (Point(w.A, w.Top) != Point(w.A, w.Bottom)) corners.Add(V(w.A, w.Bottom, na));
            if (Step(w.A)) corners.Add(V(w.A, Level.Road, na));
            bool Step(int v) => w.Top == Level.Raised && w.Bottom == Level.Under && low[v] && plan.Lift[v] > 0;
            // a fan from a corner that has no other corner straight above or below it on the way
            int first = Step(w.B) && !Step(w.A) ? corners.Count - 1 : Step(w.A) && Step(w.B) ? -1 : 0;
            var into = Part(w.Material).Indices;
            if (first < 0) { int[] c = [.. corners]; into.AddRange([c[0], c[1], c[2], c[0], c[2], c[5], c[5], c[2], c[3], c[5], c[3], c[4]]); continue; }
            if (Step(w.A)) first = 1;
            for (int i = 1; i + 1 < corners.Count; i++)
                into.AddRange([corners[first], corners[(first + i) % corners.Count], corners[(first + i + 1) % corners.Count]]);
        }
    }
}
