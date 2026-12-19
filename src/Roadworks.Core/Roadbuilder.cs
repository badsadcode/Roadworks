using Roadworks.Geometry;
using Roadworks.Meshing;
using Roadworks.Planning;
using Roadworks.Recipes;

namespace Roadworks;

/// <summary>How fine the result is. The defaults are for close-up views; <see cref="Distant"/> is a coarser version.</summary>
public sealed record BuildOptions
{
    /// <summary>How far an outline may stray from the true curve, metres.</summary>
    public double Deviation { get; init; } = 0.02;
    /// <summary>How far the surface may stray from the ground's height, metres.</summary>
    public double HeightDeviation { get; init; } = 0.03;
    /// <summary>Whether kerbs are strips of their own. Without them the step stays, and the pavement reaches to it.</summary>
    public bool Kerbs { get; init; } = true;
    public bool Markings { get; init; } = true;
    /// <summary>How far the outer edge goes down below the ground, to hide where road and terrain meet; 0 for none.</summary>
    public double Skirt { get; init; } = 0.3;
    /// <summary>Set when no height function is given: nothing needs checking for bends then.</summary>
    internal bool FlatGround { get; init; }

    public static BuildOptions Distant { get; } = new() { Deviation = 0.2, HeightDeviation = 0.2, Kerbs = false, Markings = false };
}

/// <summary>A built network: the flat plan, the meshes made from it and the painted lines.</summary>
public sealed record RoadworksResult(Plan Plan, IReadOnlyList<MeshPart> Meshes, IReadOnlyList<Marking> Markings, IReadOnlyList<string> Remarks)
{
    public int Triangles => Meshes.Sum(m => m.Triangles);
    /// <summary>Length of all roads along their middle lines, metres.</summary>
    public double RoadLength { get; init; }
}

/// <summary>The front door: a recipe in, a road network out.</summary>
public static class Roadbuilder
{
    /// <summary>Goes into manifests; kept equal to the project's version.</summary>
    public const string Version = "0.1.0";

    /// <param name="recipe">What to build.</param>
    /// <param name="options">How fine; null for close-up quality.</param>
    /// <param name="ground">Height of the ground at (x, z) in metres. Null: the recipe's own simple ground, or flat.</param>
    public static RoadworksResult Build(Recipe recipe, BuildOptions? options = null, Func<double, double, double>? ground = null)
    {
        var remarks = RecipeCheck.Check(recipe);
        var o = options ?? new BuildOptions();
        if (ground == null && recipe.Ground is { } g) ground = g.At;
        if (ground == null) o = o with { FlatGround = true };
        ground ??= (_, _) => 0;
        if (recipe.Roads.Count == 0)
            return new(new Plan { Vertices = [], Triangles = [], Owner = [], Across = [], Height = [], Lift = [] }, [], [], remarks);
        var planner = new Planner(recipe, ground, o);
        var surface = new SurfaceMesher(planner.Plan, o);
        var markings = o.Markings ? MarkingPlanner.Plan(planner.Chains, planner.Rim) : [];
        var meshes = surface.Build();
        if (markings.Count > 0) meshes.AddRange(new MarkingMesher(planner.Plan).Build(markings));
        return new(planner.Plan, meshes, markings, remarks) { RoadLength = planner.Chains.Sum(c => c.Length) };
    }
}
