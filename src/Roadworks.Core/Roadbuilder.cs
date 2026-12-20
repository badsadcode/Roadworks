using Roadworks.Geometry;
using Roadworks.Meshing;
using Roadworks.Planning;
using Roadworks.Recipes;

namespace Roadworks;

/// <summary>How fine the result is. The defaults are for close-up views; <see cref="Distant"/> is a coarser version.</summary>
public sealed record BuildOptions
{
    /// <summary>How far an outline may stray from the true curve, metres. With <see cref="Kerbs"/> on, 0.1 at most: a kerb is hardly wider.</summary>
    public double Deviation { get; init; } = 0.02;
    /// <summary>How far the surface may stray from the ground's height, metres.</summary>
    public double HeightDeviation { get; init; } = 0.03;
    /// <summary>Whether kerbs are strips of their own. Without them the step stays, and the pavement reaches to it.</summary>
    public bool Kerbs { get; init; } = true;
    public bool Markings { get; init; } = true;
    /// <summary>How far the outer edge goes down below the ground, to hide where road and terrain meet; 0 for none.</summary>
    public double Skirt { get; init; } = 0.3;

    public static BuildOptions Distant { get; } = new() { Deviation = 0.2, HeightDeviation = 0.2, Kerbs = false, Markings = false };
}

/// <summary>One sheet of a network: the ground, a bridge, a cutting or a tunnel.</summary>
public sealed record BuiltLayer(string Name, Plan Plan, IReadOnlyList<MeshPart> Meshes)
{
    /// <summary>Lines where this layer meets another one; only there may its surface be open.</summary>
    internal IReadOnlyList<(P2 A, P2 B)> Seams { get; init; } = [];
    internal LayerKind Kind { get; init; }
}

/// <summary>A built network: flat plans, the meshes made from them and the painted lines.</summary>
public sealed record RoadworksResult(IReadOnlyList<BuiltLayer> Layers, IReadOnlyList<Marking> Markings, IReadOnlyList<string> Remarks)
{
    /// <summary>The plan of everything on the ground.</summary>
    public Plan Plan => Layers[0].Plan;
    public IReadOnlyList<MeshPart> Meshes { get; } = Layers.SelectMany(l => l.Meshes).ToList();
    public int Triangles => Meshes.Sum(m => m.Triangles);
    /// <summary>Length of all roads along their middle lines, metres.</summary>
    public double RoadLength { get; init; }
    /// <summary>Outlines of open cuttings, [x, z]: a game has to take its terrain away there.</summary>
    public IReadOnlyList<IReadOnlyList<P2>> Openings { get; init; } = [];
}

/// <summary>The front door: a recipe in, a road network out.</summary>
public static class Roadbuilder
{
    /// <summary>Goes into manifests; kept equal to the project's version.</summary>
    public const string Version = "0.4.0";

    /// <summary>
    /// Building keeps its working memory, to be used again: that is what makes it quick and lets a game run on meanwhile.
    /// Call this when nothing will be built for a while. The next builds make it anew.
    /// </summary>
    public static void ForgetMemory()
    {
        Geometry.Reused.Workshop.Forget();
        Arrangement.Forget();
        Triangulation.Forget();
    }

    /// <param name="recipe">What to build.</param>
    /// <param name="options">How fine; null for close-up quality.</param>
    /// <param name="ground">Height of the ground at (x, z) in metres. Null: the recipe's own simple ground, or flat.</param>
    /// <param name="deck">
    /// Height of a bridge's surface near (x, z), asked along the middle of its roads and tracks; null where it is not known. Then
    /// no <see cref="Road.Rise"/> is added, and the roads on the ground come to the deck's height where they meet it. Without it, or where it knows nothing of a
    /// bridge, the height is worked out from the ends and the rise.
    /// </param>
    public static RoadworksResult Build(Recipe recipe, BuildOptions? options = null, Func<double, double, double>? ground = null, Func<double, double, double?>? deck = null)
    {
        var remarks = RecipeCheck.Check(recipe);
        var o = options ?? new BuildOptions();
        if (o.Kerbs && o.Deviation > 0.1) o = o with { Deviation = 0.1 };
        if (ground == null && recipe.Ground is { } g) ground = g.At;
        bool flat = ground == null;
        ground ??= (_, _) => 0;
        var chains = ChainBuilder.Build(recipe);
        var tracks = Tracks.Read(recipe);
        var named = recipe.Tracks.ToDictionary(t => t.Id);
        var (layers, cuts) = Structures.Split(recipe, chains, tracks, ground, deck, flat, remarks);
        // layers do not depend on each other until their seams are made one
        var planners = Shapes.Each(layers, l => new Planner(l, named, o));
        remarks.AddRange(planners.SelectMany(p => p.Remarks));
        Structures.Weld(cuts, planners.Select(p => p.Plan).ToList());

        var built = new List<BuiltLayer>();
        var markings = new List<Marking>();
        var openings = new List<IReadOnlyList<P2>>();
        for (int i = 0; i < layers.Count; i++)
        {
            var (layer, plan) = (layers[i], planners[i].Plan);
            var meshes = new SurfaceMesher(plan, o, layer.Kind, layer.Name, cuts, ground, layer.Tracks).Build();
            if (layer.Kind == LayerKind.Bridge && Piers.Build(layer, layers.Where(l => l != layer && l.Kind != LayerKind.Tunnel).SelectMany(l => l.Chains.Concat(l.Tracks.Chains)).ToList(), ground) is { } piers) meshes.Add(piers);
            if (o.Markings)
            {
                var lines = MarkingPlanner.Plan(planners[i]);
                markings.AddRange(lines);
                meshes.AddRange(new MarkingMesher(plan).Build(lines, layer.Name));
                if (layer.Tracks.Chains.Count > 0 && new MarkingMesher(plan, true).Rails(layer.Tracks, named, layer.Name) is { } rails) meshes.Add(rails);
            }
            if (layer.Kind == LayerKind.Trench)
                openings.AddRange(Shapes.Union(plan.Triangles.Select(t => new[] { plan.Vertices[t.A].ToP2(), plan.Vertices[t.B].ToP2(), plan.Vertices[t.C].ToP2() })).Rings.Where(r => P2.Area(r) > 0));
            built.Add(new(layer.Name, plan, meshes) { Seams = cuts.Select(c => (c.A, c.B)).ToList(), Kind = layer.Kind });
        }
        return new(built, markings, remarks) { RoadLength = chains.Sum(c => c.Length), Openings = openings };
    }
}
