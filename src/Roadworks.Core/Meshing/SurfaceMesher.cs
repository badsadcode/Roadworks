using System.Numerics;
using Roadworks.Geometry;
using Roadworks.Planning;

namespace Roadworks.Meshing;

/// <summary>
/// Lifts a plan into 3D. A plan vertex can be used at several levels: on the road, on the raised ground, on top of a
/// parapet, under the outer edge. Wherever the two sides of an edge stand at different levels, a wall joins the same two
/// vertices, and it has a corner at every level in between that anything else uses there (D9).
/// </summary>
internal sealed class SurfaceMesher
{
    private enum Level { Road, Raised, Parapet, Under, Ceiling, Top }
    private const int Levels = 6;

    private readonly Plan _plan;
    private readonly BuildOptions _options;
    private readonly LayerKind _kind;
    private readonly string _layer;
    private readonly float[] _height;
    private readonly bool[] _used;
    private readonly List<Structures.Cut> _cuts;
    private readonly Dictionary<string, MeshPart> _parts = [];
    private readonly Tracks _tracks;
    private readonly Dictionary<(MeshPart, int, Level, Vector3, int), int> _made = [];

    public SurfaceMesher(Plan plan, BuildOptions options, LayerKind kind, string layer, List<Structures.Cut> cuts, Func<double, double, double> ground, Tracks tracks)
    {
        _tracks = tracks;
        (_plan, _options, _kind, _layer, _cuts) = (plan, options, kind, layer, cuts);
        int n = plan.Vertices.Count;
        _height = new float[n * Levels];
        _used = new bool[n * Levels];
        for (int v = 0; v < n; v++)
        {
            double road = plan.Height[v], raised = road + plan.Lift[v];
            void Set(Level l, double h) => _height[v * Levels + (int)l] = (float)h;
            Set(Level.Road, road);
            Set(Level.Raised, raised);
            Set(Level.Parapet, road + 1.1);
            Set(Level.Under, road - (kind == LayerKind.Bridge ? Structures.Deck : options.Skirt));
            Set(Level.Ceiling, road + Structures.Clear);
            if (kind is LayerKind.Trench or LayerKind.Tunnel)
            {
                var p = plan.Vertices[v].ToP2();
                Set(Level.Top, Math.Max(ground(p.X, p.Z), kind == LayerKind.Tunnel ? road + Structures.Clear : raised));
            }
        }
        for (int t = 0; t < plan.Triangles.Count; t++)
        {
            var (a, b, c) = plan.Triangles[t];
            foreach (int v in (ReadOnlySpan<int>)[a, b, c]) _used[v * Levels + (int)LevelOf(t)] = true;
        }
    }

    private Level LevelOf(int t) => _plan.Owner[t].Kind == Kind.Parapet ? Level.Parapet : _plan.Owner[t].Raised ? Level.Raised : Level.Road;

    private Vector3 Point(int v, Level level)
    {
        var p = _plan.Vertices[v].ToP2();
        return new Vector3((float)p.X, _height[v * Levels + (int)level], (float)p.Z);
    }

    private MeshPart Part(string material) => _parts.TryGetValue(material, out var p) ? p : _parts[material] = new MeshPart(material, _layer);

    private int Vertex(string material, int v, Level level, Vector3 normal, Vector2 uv, bool share, int track = -1)
    {
        var part = Part(material);
        if (share && _made.TryGetValue((part, v, level, normal, track), out int i)) return i;
        i = part.Positions.Count;
        part.Positions.Add(Point(v, level)); part.Normals.Add(normal); part.Uv.Add(uv);
        if (share) _made[(part, v, level, normal, track)] = i;
        return i;
    }

    public List<MeshPart> Build()
    {
        Faces(LevelOf, t => _plan.Owner[t].Name, false);
        if (_kind == LayerKind.Bridge) Faces(_ => Level.Under, _ => "bridge_concrete", true);
        if (_kind == LayerKind.Tunnel) Faces(_ => Level.Ceiling, _ => "tunnel_concrete", true);
        Walls();
        return _parts.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Value).ToList();
    }

    /// <summary>All triangles of the plan at a level, facing up, or down for what is seen from below.</summary>
    private void Faces(Func<int, Level> levelOf, Func<int, string> material, bool down)
    {
        // one normal per vertex and level, so that light runs on across materials
        var normals = new Vector3[_plan.Vertices.Count * Levels];
        for (int t = 0; t < _plan.Triangles.Count; t++)
        {
            var (a, b, c) = _plan.Triangles[t];
            var level = levelOf(t);
            Vector3 p = Point(a, level), up = Vector3.Cross(Point(c, level) - p, Point(b, level) - p);
            foreach (int v in (ReadOnlySpan<int>)[a, b, c]) normals[v * Levels + (int)level] += down ? -up : up;
        }
        for (int t = 0; t < _plan.Triangles.Count; t++)
        {
            var (a, b, c) = _plan.Triangles[t];
            var level = levelOf(t);
            string name = material(t);
            // a gravel bed is seen from its track, so that sleepers can lie across it
            P2 middle = (_plan.Vertices[a].ToP2() + _plan.Vertices[b].ToP2() + _plan.Vertices[c].ToP2()) * (1 / 3.0);
            var track = !down && _plan.Owner[t] is { Kind: Kind.Track, Surface: Recipes.Surface.Gravel } g ? _tracks.Of(g.Track, middle) : null;
            int Make(int v)
            {
                var p = _plan.Vertices[v].ToP2();
                var uv = track is { } k ? _tracks.Along(k.Chain, k.At, P2.Distance(p, middle) * 1.5 + 5, p) : new Vector2((float)p.X, (float)p.Z);
                return Vertex(name, v, level, Vector3.Normalize(normals[v * Levels + (int)level]), uv, true, track?.Chain ?? -1);
            }
            int i = Make(a), j = Make(b), k = Make(c);
            if (down) Part(name).Add(i, j, k); else Part(name).Add(i, k, j); // the plan turns right seen from above; upward faces turn left
        }
    }

    /// <summary>A wall over the edge A→B, which has its own ground on the right. It faces away from that ground, or towards it when Inward.</summary>
    private readonly record struct Wall(int A, int B, Level Top, Level Bottom, bool Inward, string Material);

    private bool OnCut(int u, int v) => _cuts.Any(c => _plan.Vertices[u].ToP2().ToSegment(c.A, c.B, out _) < 0.03 && _plan.Vertices[v].ToP2().ToSegment(c.A, c.B, out _) < 0.03);

    private void Walls()
    {
        var walls = new List<Wall>();
        void Add(int a, int b, Level top, Level bottom, bool inward, string material)
        {
            walls.Add(new(a, b, top, bottom, inward, material));
            foreach (int v in (ReadOnlySpan<int>)[a, b]) _used[v * Levels + (int)top] = _used[v * Levels + (int)bottom] = true;
        }
        for (int t = 0; t < _plan.Triangles.Count; t++)
        {
            var (a, b, c) = _plan.Triangles[t];
            var owner = _plan.Owner[t];
            var level = LevelOf(t);
            for (int i = 0; i < 3; i++)
            {
                var (u, v) = i == 0 ? (b, c) : i == 1 ? (c, a) : (a, b);
                int o = _plan.Across[3 * t + i];
                string stone = owner.Kind == Kind.Parapet ? owner.Name : owner.Raised ? "kerb" : owner.Name;
                if (o >= 0)
                {
                    if (level > LevelOf(o)) Add(u, v, level, LevelOf(o), false, stone);
                    continue;
                }
                switch (_kind)
                {
                    case LayerKind.Ground: if (_options.Skirt > 0) Add(u, v, level, Level.Under, false, stone); break;
                    case LayerKind.Bridge: Add(u, v, level, Level.Under, false, "bridge_concrete"); break;
                    case LayerKind.Trench: if (!OnCut(u, v)) Add(u, v, Level.Top, level, true, "tunnel_concrete"); break;
                    case LayerKind.Tunnel:
                        if (OnCut(u, v)) Add(u, v, Level.Top, Level.Ceiling, false, "tunnel_concrete");
                        else Add(u, v, Level.Ceiling, level, true, "tunnel_concrete");
                        break;
                }
            }
        }
        // smooth light round curves: walls that meet at a small angle share their normal
        Vector3 Facing(Wall w)
        {
            P2 d = (_plan.Vertices[w.B].ToP2() - _plan.Vertices[w.A].ToP2()).Unit();
            var f = new Vector3((float)d.Z, 0, (float)-d.X);
            return w.Inward ? -f : f;
        }
        // for every vertex the walls that start and those that end there, in order
        int n = _plan.Vertices.Count;
        int[] starts = new int[n], ends = new int[n], nextStart = new int[walls.Count], nextEnd = new int[walls.Count];
        Array.Fill(starts, -1); Array.Fill(ends, -1);
        for (int i = walls.Count - 1; i >= 0; i--)
        {
            nextStart[i] = starts[walls[i].A]; starts[walls[i].A] = i;
            nextEnd[i] = ends[walls[i].B]; ends[walls[i].B] = i;
        }
        Vector3 Soft(Wall w, int first, int[] next)
        {
            Vector3 f = Facing(w), sum = f;
            for (int i = first; i >= 0; i = next[i])
                if (walls[i].Top == w.Top && walls[i].Bottom == w.Bottom && Facing(walls[i]) is var o && Vector3.Dot(o, f) > 0.82f) sum += o;
            return Vector3.Normalize(sum);
        }
        List<int> left = [], right = [];
        foreach (var w in walls)
        {
            Vector3 na = Soft(w, ends[w.A], nextEnd), nb = Soft(w, starts[w.B], nextStart);
            P2 d = (_plan.Vertices[w.B].ToP2() - _plan.Vertices[w.A].ToP2()).Unit();
            Column(w.A, na, left); Column(w.B, nb, right);
            var into = Part(w.Material);
            // climb both sides at once, always stepping on the side that is further behind
            for (int i = 0, j = 0; i + 1 < left.Count || j + 1 < right.Count;)
            {
                bool step = j + 1 >= right.Count || (i + 1 < left.Count && (i + 1.0) / left.Count <= (j + 1.0) / right.Count);
                int p = left[i], q = right[j], r = step ? left[++i] : right[++j];
                if (w.Inward) into.Add(p, q, r); else into.Add(p, r, q);
            }

            // the levels used at a vertex between the wall's foot and its top, from below
            void Column(int v, Vector3 normal, List<int> column)
            {
                column.Clear();
                float top = _height[v * Levels + (int)w.Top], last = _height[v * Levels + (int)w.Bottom];
                void Add(Level l) => column.Add(Vertex(w.Material, v, l, normal, new Vector2((float)P2.Dot(_plan.Vertices[v].ToP2(), d), _height[v * Levels + (int)l]), false));
                Add(w.Bottom);
                if (!(top > last)) return;
                while (true)
                {
                    // the lowest one above the last
                    int next = -1;
                    for (int l = 0; l < Levels; l++)
                        if (_used[v * Levels + l] && _height[v * Levels + l] is var h && h > last && h < top && (next < 0 || h < _height[v * Levels + next])) next = l;
                    if (next < 0) break;
                    Add((Level)next);
                    last = _height[v * Levels + next];
                }
                Add(w.Top);
            }
        }
    }
}

/// <summary>Piers under a bridge: plain concrete blocks where the deck is high enough and no road is in the way.</summary>
internal static class Piers
{
    private const double Apart = 24, Lowest = 2.5;

    /// <param name="bridge">The bridge.</param>
    /// <param name="others">Every road and track that a pier must not stand on.</param>
    /// <param name="ground">Height of the ground.</param>
    public static MeshPart? Build(Layer bridge, List<Chain> others, Func<double, double, double> ground)
    {
        var part = new MeshPart("bridge_concrete", bridge.Name);
        // a track beside a road stands on the road's piers
        bool Carried(Chain t) => bridge.Pairs.Any(p => (p.A == t && bridge.Chains.Contains(p.B)) || (p.B == t && bridge.Chains.Contains(p.A)));
        foreach (var c in bridge.Chains.Concat(bridge.Tracks.Chains.Where(t => !Carried(t))))
        {
            int n = (int)Math.Floor(c.Length / Apart);
            for (int i = 1; i <= n; i++)
            {
                double at = c.Length * i / (n + 1);
                // a little to one side or the other, when a road runs where the pier would stand
                foreach (double shift in new[] { 0.0, 4, -4, 8, -8 })
                {
                    double s = at + shift;
                    if (s < 3 || s > c.Length - 3) continue;
                    P2 p = c.PointAt(s);
                    double wide = Math.Max(1, c.Half(s) * 0.7), thick = 0.6;
                    if (others.Any(o => Enumerable.Range(0, o.Points.Count - 1).Any(k => p.ToSegment(o.Points[k], o.Points[k + 1], out _) < o.Half(o.At[k]) + wide + 0.8))) continue;
                    double top = bridge.Height(p.X, p.Z) - Structures.Deck;
                    P2 d = c.DirectionAt(s), r = d.Right;
                    P2[] foot = [p + d * thick + r * wide, p - d * thick + r * wide, p - d * thick - r * wide, p + d * thick - r * wide];
                    double low = foot.Min(q => ground(q.X, q.Z));
                    if (top - low < Lowest) break;
                    Block(part, foot, low - 0.5, top + 0.05);
                    break;
                }
            }
        }
        return part.Triangles > 0 ? part : null;
    }

    private static void Block(MeshPart part, P2[] foot, double low, double high)
    {
        for (int i = 0; i < 4; i++)
        {
            P2 a = foot[i], b = foot[(i + 1) % 4], d = (b - a).Unit();
            var n = new Vector3((float)d.Z, 0, (float)-d.X);
            int k = part.Positions.Count;
            foreach (var (p, y, u) in new[] { (a, low, 0.0), (a, high, 0.0), (b, high, P2.Distance(a, b)), (b, low, P2.Distance(a, b)) })
            {
                part.Positions.Add(new((float)p.X, (float)y, (float)p.Z)); part.Normals.Add(n); part.Uv.Add(new((float)u, (float)y));
            }
            part.Indices.AddRange([k, k + 1, k + 2, k, k + 2, k + 3]);
        }
        foreach (bool top in new[] { true, false })
        {
            int k = part.Positions.Count;
            foreach (var p in foot)
            {
                part.Positions.Add(new((float)p.X, (float)(top ? high : low), (float)p.Z)); part.Normals.Add(top ? Vector3.UnitY : -Vector3.UnitY); part.Uv.Add(new((float)p.X, (float)p.Z));
            }
            part.Indices.AddRange(top ? [k, k + 2, k + 1, k, k + 3, k + 2] : [k, k + 1, k + 2, k, k + 2, k + 3]);
        }
    }
}
