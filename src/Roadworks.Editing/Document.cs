using Roadworks.Geometry;
using Roadworks.Planning;
using Roadworks.Recipes;

namespace Roadworks.Editing;

public enum ItemKind { Node, Road, Via, Area, Corner, Crossing, KerbDrop }

/// <summary>Something in a recipe that can be picked: a node, road, area, crossing or kerb drop, or one point of a road or area.</summary>
public readonly record struct Item(ItemKind Kind, string Id, int Index = 0);

/// <summary>
/// A recipe being edited: what can be done to it, with undo. It knows nothing of windows or mice, so everything the
/// editor does can be tested, and another program could do the same.
/// </summary>
public sealed class Document
{
    private readonly List<string> _past = [];
    private readonly List<string> _future = [];
    private string _now;
    private bool _inGesture;

    public Recipe Recipe { get; private set; }
    public string? Path { get; set; }
    public HashSet<Item> Selection { get; } = [];
    /// <summary>Counts every change, also while something is dragged.</summary>
    public int Version { get; private set; }
    public bool CanUndo => _past.Count > 0;
    public bool CanRedo => _future.Count > 0;
    private string _saved;
    public bool Unsaved => _now != _saved;
    public event Action? Changed;

    public Document(Recipe? recipe = null)
    {
        Recipe = recipe ?? new Recipe { Name = "new_roads" };
        _now = _saved = RecipeFile.Write(Recipe);
    }

    // ---- undo

    /// <summary>Makes one change that can be undone. When it throws, nothing has changed.</summary>
    public void Do(Action change)
    {
        if (_inGesture) { change(); Touch(); return; }
        try { change(); }
        catch { Recipe = RecipeFile.Parse(_now); throw; }
        Commit();
    }

    /// <summary>Between Begin and End, changes add up to one step (dragging a point).</summary>
    public void Begin() => _inGesture = true;

    public void End()
    {
        if (!_inGesture) return;
        _inGesture = false;
        Commit();
    }

    /// <summary>Gives up what was done since <see cref="Begin"/>.</summary>
    public void Cancel()
    {
        if (!_inGesture) return;
        _inGesture = false;
        Recipe = RecipeFile.Parse(_now);
        Touch();
    }

    private void Commit()
    {
        string text = RecipeFile.Write(Recipe);
        if (text != _now)
        {
            _past.Add(_now);
            if (_past.Count > 200) _past.RemoveAt(0);
            _future.Clear();
            _now = text;
        }
        Touch();
    }

    public void Undo() => Step(_past, _future);
    public void Redo() => Step(_future, _past);

    private void Step(List<string> from, List<string> to)
    {
        if (from.Count == 0 || _inGesture) return;
        to.Add(_now);
        _now = from[^1];
        from.RemoveAt(from.Count - 1);
        Recipe = RecipeFile.Parse(_now);
        Touch();
    }

    private void Touch()
    {
        Selection.RemoveWhere(i => !Exists(i));
        Version++;
        Changed?.Invoke();
    }

    public void Save(string path)
    {
        // through a second file, so that a crash never leaves half a recipe
        string part = path + ".part";
        File.WriteAllText(part, _now);
        File.Move(part, path, true);
        Path = path;
        _saved = _now;
        Changed?.Invoke();
    }

    public static Document Open(string path) => new(RecipeFile.Load(path)) { Path = path };

    /// <summary>A copy of the recipe for another thread to build from.</summary>
    public Recipe Snapshot() => RecipeFile.Parse(RecipeFile.Write(Recipe));

    // ---- finding things

    public Node? Node(string id) => Recipe.Nodes.Find(n => n.Id == id);
    public Road? Road(string id) => Recipe.Roads.Find(r => r.Id == id);
    public Area? Area(string id) => Recipe.Areas.Find(a => a.Id == id);
    public RoadType TypeOf(Road r) => Recipe.Types.Find(t => t.Id == r.Type) ?? RoadTypes.All.FirstOrDefault(t => t.Id == r.Type) ?? RoadTypes.All[0];

    private bool Exists(Item i) => i.Kind switch
    {
        ItemKind.Node => Node(i.Id) != null,
        ItemKind.Road => Road(i.Id) != null,
        ItemKind.Via => Road(i.Id) is { } r && i.Index < r.Via.Count,
        ItemKind.Area => Area(i.Id) != null,
        ItemKind.Corner => Area(i.Id) is { } a && i.Index < a.Outline.Count,
        ItemKind.Crossing => i.Index < Recipe.Crossings.Count,
        _ => i.Index < Recipe.KerbDrops.Count,
    };

    /// <summary>The points of a road from node to node.</summary>
    public List<P2> Line(Road r) => [Node(r.From)!.At, .. r.Via, Node(r.To)!.At];

    public P2? PlaceOf(Item i) => i.Kind switch
    {
        ItemKind.Node => Node(i.Id)?.At,
        ItemKind.Via => Road(i.Id)?.Via.ElementAtOrDefault(i.Index),
        ItemKind.Corner => Area(i.Id)?.Outline.ElementAtOrDefault(i.Index),
        ItemKind.Crossing => Recipe.Crossings.ElementAtOrDefault(i.Index)?.At,
        ItemKind.KerbDrop => Recipe.KerbDrops.ElementAtOrDefault(i.Index)?.At,
        _ => null,
    };

    /// <summary>
    /// What is at a spot, points before lines before areas. <paramref name="reach"/> is how far off a pointer may be, in
    /// metres; points of roads and areas only count when that road or area is selected.
    /// </summary>
    public Item? At(P2 p, double reach)
    {
        Item? best = null;
        double least = reach;
        void Try(Item i, P2 at) { double d = P2.Distance(at, p); if (d < least) { least = d; best = i; } }
        foreach (var n in Recipe.Nodes) Try(new(ItemKind.Node, n.Id), n.At);
        for (int i = 0; i < Recipe.Crossings.Count; i++) Try(new(ItemKind.Crossing, "", i), Recipe.Crossings[i].At);
        for (int i = 0; i < Recipe.KerbDrops.Count; i++) Try(new(ItemKind.KerbDrop, "", i), Recipe.KerbDrops[i].At);
        foreach (var r in Recipe.Roads)
            if (Shown(r.Id, ItemKind.Road, ItemKind.Via)) for (int i = 0; i < r.Via.Count; i++) Try(new(ItemKind.Via, r.Id, i), r.Via[i]);
        foreach (var a in Recipe.Areas)
            if (Shown(a.Id, ItemKind.Area, ItemKind.Corner)) for (int i = 0; i < a.Outline.Count; i++) Try(new(ItemKind.Corner, a.Id, i), a.Outline[i]);
        if (best != null) return best;

        Road? road = null;
        double near = double.MaxValue;
        foreach (var r in Recipe.Roads)
        {
            double d = Nearest(Line(r), p, out _, out _), half = TypeOf(r).Width / 2;
            if (d < Math.Max(reach, half) && d < near) { near = d; road = r; }
        }
        if (road != null) return new(ItemKind.Road, road.Id);
        var area = Recipe.Areas.Where(a => Inside(a.Outline, p)).OrderBy(a => Math.Abs(P2.Area(a.Outline))).FirstOrDefault();
        return area == null ? null : new(ItemKind.Area, area.Id);

        bool Shown(string id, ItemKind whole, ItemKind part) => Selection.Any(s => s.Id == id && (s.Kind == whole || s.Kind == part));
    }

    private static double Nearest(List<P2> line, P2 p, out int segment, out double t)
    {
        double best = double.MaxValue;
        segment = 0; t = 0;
        for (int i = 0; i + 1 < line.Count; i++)
        {
            double d = p.ToSegment(line[i], line[i + 1], out double u);
            if (d < best) { best = d; segment = i; t = u; }
        }
        return best;
    }

    private static bool Inside(List<P2> ring, P2 p)
    {
        bool inside = false;
        for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
            if (ring[i].Z > p.Z != ring[j].Z > p.Z && p.X < (ring[j].X - ring[i].X) * (p.Z - ring[i].Z) / (ring[j].Z - ring[i].Z) + ring[i].X) inside = !inside;
        return inside;
    }

    // ---- changing things

    private static P2 Round(P2 p) => new(Math.Round(p.X, 2), Math.Round(p.Z, 2));

    private string NewId(string letter, IEnumerable<string> taken)
    {
        var used = taken.ToHashSet();
        for (int i = used.Count + 1; ; i++) if (!used.Contains(letter + i)) return letter + i;
    }

    /// <summary>
    /// The node a road drawn to this spot should end at: the one that is there, a new one in the middle of the road that
    /// is there (which is cut in two), or a new one on open ground.
    /// </summary>
    private Node Anchor(P2 p, double reach)
    {
        var near = Recipe.Nodes.Where(n => P2.Distance(n.At, p) < Math.Max(reach, n.Kind == NodeKind.Roundabout ? (n.Roundabout ?? new()).OuterRadius : 0)).OrderBy(n => P2.Distance(n.At, p)).FirstOrDefault();
        if (near != null) return near;
        var on = Recipe.Roads.Select(r => (Road: r, Far: Nearest(Line(r), p, out _, out _))).Where(r => r.Far < Math.Max(reach, TypeOf(r.Road).Width / 2)).OrderBy(r => r.Far).FirstOrDefault();
        if (on.Road != null) return Cut(on.Road, p);
        var made = new Node { Id = NewId("n", Recipe.Nodes.Select(n => n.Id)), At = Round(p) };
        Recipe.Nodes.Add(made);
        return made;
    }

    /// <summary>Cuts a road in two at the spot nearest to p and returns the node between.</summary>
    private Node Cut(Road r, P2 p)
    {
        var line = Line(r);
        Nearest(line, p, out int i, out double t);
        var node = new Node { Id = NewId("n", Recipe.Nodes.Select(n => n.Id)), At = Round(P2.Lerp(line[i], line[i + 1], t)) };
        Recipe.Nodes.Add(node);
        var rest = new Road { Id = NewId("r", Recipe.Roads.Select(q => q.Id)), From = node.Id, To = r.To, Type = r.Type, Via = r.Via.Skip(i).ToList(), Curve = r.Curve, BendRadius = r.BendRadius, Structure = r.Structure, Rise = r.Rise, Layer = r.Layer, Driveway = r.Driveway };
        r.Via = r.Via.Take(i).ToList();
        r.To = node.Id;
        // a cut right on a bend would leave a piece of no length
        r.Via.RemoveAll(v => P2.Distance(v, node.At) < 0.5);
        rest.Via.RemoveAll(v => P2.Distance(v, node.At) < 0.5);
        Recipe.Roads.Add(rest);
        return node;
    }

    /// <summary>Draws a road through these points. Its ends join what is there; so does any point on an existing node.</summary>
    public void AddRoad(IReadOnlyList<P2> points, string type, double reach, CurveKind curve = CurveKind.Straight, Structure structure = Structure.Ground, bool driveway = false) => Do(() =>
    {
        if (points.Count < 2) throw new RecipeException("A road needs two points.");
        var from = Anchor(points[0], reach);
        var via = new List<P2>();
        var made = new List<string>();
        for (int i = 1; i < points.Count; i++)
        {
            bool last = i == points.Count - 1;
            var here = last ? Anchor(points[i], reach) : Recipe.Nodes.Find(n => n != from && P2.Distance(n.At, points[i]) < reach);
            if (here == null) { via.Add(Round(points[i])); continue; }
            if (here == from && via.Count < 2) { if (last && made.Count == 0) throw new RecipeException("The road would end where it begins."); continue; }
            var road = new Road { Id = NewId("r", Recipe.Roads.Select(r => r.Id)), From = from.Id, To = here.Id, Type = type, Via = via, Curve = curve, Structure = structure, Driveway = driveway };
            Recipe.Roads.Add(road);
            made.Add(road.Id);
            (from, via) = (here, []);
        }
        RecipeCheck.Check(Recipe);
        Selection.Clear();
        foreach (string id in made) Selection.Add(new(ItemKind.Road, id));
    });

    public void AddArea(IReadOnlyList<P2> corners, AreaKind kind) => Do(() =>
    {
        var a = new Area { Id = NewId("a", Recipe.Areas.Select(q => q.Id)), Kind = kind, Outline = corners.Select(Round).ToList(), Bays = kind == AreaKind.CarPark };
        Recipe.Areas.Add(a);
        RecipeCheck.Check(Recipe);
        Selection.Clear();
        Selection.Add(new(ItemKind.Area, a.Id));
    });

    public void AddCrossing(P2 p) => Do(() => { Recipe.Crossings.Add(new() { At = Round(p) }); Selection.Clear(); Selection.Add(new(ItemKind.Crossing, "", Recipe.Crossings.Count - 1)); });
    public void AddKerbDrop(P2 p) => Do(() => { Recipe.KerbDrops.Add(new() { At = Round(p) }); Selection.Clear(); Selection.Add(new(ItemKind.KerbDrop, "", Recipe.KerbDrops.Count - 1)); });

    /// <summary>Adds a bend to a road, or a corner to an area, where the pointer is, and returns it.</summary>
    public Item? AddPoint(Item item, P2 p)
    {
        Item? made = null;
        Do(() =>
        {
            if (item.Kind is ItemKind.Road or ItemKind.Via && Road(item.Id) is { } r)
            {
                Nearest(Line(r), p, out int i, out _);
                r.Via.Insert(i, Round(p));
                made = new(ItemKind.Via, r.Id, i);
            }
            else if (item.Kind is ItemKind.Area or ItemKind.Corner && Area(item.Id) is { } a)
            {
                Nearest([.. a.Outline, a.Outline[0]], p, out int i, out _);
                a.Outline.Insert(i + 1, Round(p));
                made = new(ItemKind.Corner, a.Id, i + 1);
            }
        });
        return made;
    }

    /// <summary>Moves everything selected. Whole roads and areas take their points along.</summary>
    public void MoveSelection(P2 by) => Do(() =>
    {
        var nodes = new HashSet<string>(); var vias = new HashSet<(string, int)>(); var corners = new HashSet<(string, int)>();
        foreach (var i in Selection)
            switch (i.Kind)
            {
                case ItemKind.Node: nodes.Add(i.Id); break;
                case ItemKind.Via: vias.Add((i.Id, i.Index)); break;
                case ItemKind.Corner: corners.Add((i.Id, i.Index)); break;
                case ItemKind.Road when Road(i.Id) is { } r: nodes.Add(r.From); nodes.Add(r.To); for (int k = 0; k < r.Via.Count; k++) vias.Add((r.Id, k)); break;
                case ItemKind.Area when Area(i.Id) is { } a: for (int k = 0; k < a.Outline.Count; k++) corners.Add((a.Id, k)); break;
                case ItemKind.Crossing: Recipe.Crossings[i.Index].At = Round(Recipe.Crossings[i.Index].At + by); break;
                case ItemKind.KerbDrop: Recipe.KerbDrops[i.Index].At = Round(Recipe.KerbDrops[i.Index].At + by); break;
            }
        foreach (string id in nodes) if (Node(id) is { } n) n.At = Round(n.At + by);
        foreach (var (id, k) in vias) if (Road(id) is { } r) r.Via[k] = Round(r.Via[k] + by);
        foreach (var (id, k) in corners) if (Area(id) is { } a) a.Outline[k] = Round(a.Outline[k] + by);
    });

    /// <summary>After dragging: a node dropped on another node joins it, one dropped on a road cuts that road and joins it.</summary>
    public void JoinDropped(double reach)
    {
        if (Selection.Count != 1 || Selection.First() is not { Kind: ItemKind.Node } item || Node(item.Id) is not { } n) return;
        var other = Recipe.Nodes.Find(q => q != n && P2.Distance(q.At, n.At) < reach);
        var road = other != null ? null : Recipe.Roads.Find(r => r.From != n.Id && r.To != n.Id && Nearest(Line(r), n.At, out _, out _) < reach);
        if (other == null && road == null) return;
        Do(() =>
        {
            other ??= Cut(road!, n.At);
            foreach (var r in Recipe.Roads) { if (r.From == n.Id) r.From = other.Id; if (r.To == n.Id) r.To = other.Id; }
            if (other.Kind == NodeKind.Auto && n.Kind != NodeKind.Auto) { other.Kind = n.Kind; other.Roundabout = n.Roundabout; }
            Recipe.Nodes.Remove(n);
            Recipe.Roads.RemoveAll(r => r.From == r.To && r.Via.Count < 2);
            Selection.Clear();
            Selection.Add(new(ItemKind.Node, other.Id));
        });
    }

    /// <summary>
    /// Deletes what is selected. Taking away a node with two like roads joins them into one; other nodes take their roads along.
    /// Nodes left without roads go too.
    /// </summary>
    public void DeleteSelection() => Do(() =>
    {
        foreach (var g in Selection.Where(i => i.Kind == ItemKind.Via).GroupBy(i => i.Id)) foreach (var i in g.OrderByDescending(i => i.Index)) Road(i.Id)!.Via.RemoveAt(i.Index);
        foreach (var g in Selection.Where(i => i.Kind == ItemKind.Corner).GroupBy(i => i.Id))
            foreach (var i in g.OrderByDescending(i => i.Index)) if (Area(i.Id)!.Outline.Count > 3) Area(i.Id)!.Outline.RemoveAt(i.Index);
        foreach (var i in Selection.Where(i => i.Kind == ItemKind.Crossing).OrderByDescending(i => i.Index)) Recipe.Crossings.RemoveAt(i.Index);
        foreach (var i in Selection.Where(i => i.Kind == ItemKind.KerbDrop).OrderByDescending(i => i.Index)) Recipe.KerbDrops.RemoveAt(i.Index);
        foreach (var i in Selection.Where(i => i.Kind == ItemKind.Road)) Recipe.Roads.RemoveAll(r => r.Id == i.Id);
        foreach (var i in Selection.Where(i => i.Kind == ItemKind.Area)) Recipe.Areas.RemoveAll(a => a.Id == i.Id);
        foreach (var i in Selection.Where(i => i.Kind == ItemKind.Node))
        {
            var here = Recipe.Roads.Where(r => r.From == i.Id || r.To == i.Id).ToList();
            if (here is [var a, var b] && a != b && a.Type == b.Type && a.Structure == b.Structure && a.Driveway == b.Driveway && a.From != a.To && b.From != b.To)
            {
                // a → node → b, turning b round when it points the other way
                if (a.From == i.Id && b.To == i.Id) (a, b) = (b, a);
                if (a.From == i.Id) Turn(a);
                if (b.To == i.Id) Turn(b);
                a.Via = [.. a.Via, .. b.Via];
                a.To = b.To;
                Recipe.Roads.Remove(b);
                if (a.From == a.To && a.Via.Count < 2) Recipe.Roads.Remove(a);
            }
            else Recipe.Roads.RemoveAll(here.Contains);
            Recipe.Nodes.RemoveAll(n => n.Id == i.Id);
        }
        var used = Recipe.Roads.SelectMany(r => new[] { r.From, r.To }).ToHashSet();
        Recipe.Nodes.RemoveAll(n => !used.Contains(n.Id));
        Selection.Clear();
    });

    private static void Turn(Road r) { (r.From, r.To) = (r.To, r.From); r.Via.Reverse(); }

    /// <summary>Turns the selected roads round: their left side becomes the right one.</summary>
    public void TurnSelection() => Do(() => { foreach (var i in Selection) if (i.Kind == ItemKind.Road && Road(i.Id) is { } r) Turn(r); });
}
