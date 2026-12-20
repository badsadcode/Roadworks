using Roadworks.Geometry;
using Roadworks.Recipes;

namespace Roadworks.Planning;

public enum Kind
{
    Outside, Carriageway, BikeLane, Shoulder, Kerb, Verge, Pavement, Median, Island, Square, CarPark, Green,
    /// <summary>The low wall along the edge of a bridge.</summary>
    Parapet,
    /// <summary>The bed of a tram track, level with the road.</summary>
    Track,
}

/// <summary>What a spot on the ground is. Every triangle of a plan has exactly one.</summary>
/// <param name="Track">
/// Only for beds: a number that keeps tracks which touch apart, so that every bit of bed belongs to one track. Tracks far
/// from each other can have the same one.
/// </param>
public readonly record struct Ground(Kind Kind, Surface Surface, int Track = 0)
{
    /// <summary>Whether it stands a kerb's height above the road.</summary>
    public bool Raised => Kind is Kind.Kerb or Kind.Verge or Kind.Pavement or Kind.Median or Kind.Island or Kind.Square or Kind.Green;
    /// <summary>Whether vehicles drive on it.</summary>
    public bool Driven => Kind is Kind.Carriageway or Kind.BikeLane or Kind.CarPark;
    /// <summary>The material's name: the kind and what it is made of, e.g. "carriageway_asphalt".</summary>
    public string Name => Names[(int)Kind, (int)Surface];
    private static readonly string[,] Names = AllNames();
    private static string[,] AllNames()
    {
        var names = new string[Enum.GetValues<Kind>().Length, Enum.GetValues<Surface>().Length];
        foreach (var k in Enum.GetValues<Kind>()) foreach (var s in Enum.GetValues<Surface>()) names[(int)k, (int)s] = NameOf(k, s);
        return names;
    }
    private static string NameOf(Kind kind, Surface surface) => kind switch
    {
        Kind.Outside => "outside",
        Kind.Kerb => "kerb",
        Kind.Parapet => "parapet",
        Kind.CarPark => "car_park_" + surface.ToString().ToLowerInvariant(),
        Kind.BikeLane => "bike_lane_" + surface.ToString().ToLowerInvariant(),
        _ => kind.ToString().ToLowerInvariant() + "_" + surface.ToString().ToLowerInvariant(),
    };
}

/// <summary>
/// The ground divided up: one set of vertices, triangles that use them, and for each triangle what it is. Neighbours
/// share their edge because there is only one edge; there is no second copy to disagree with.
/// </summary>
public sealed class Plan
{
    public required IReadOnlyList<Mm> Vertices { get; init; }
    /// <summary>Ground height at each vertex, metres.</summary>
    public required IReadOnlyList<double> Height { get; init; }
    /// <summary>How far the raised ground stands above the road at each vertex, metres.</summary>
    public required IReadOnlyList<double> Lift { get; init; }
    /// <summary>Corners, turning right seen from above.</summary>
    public required IReadOnlyList<(int A, int B, int C)> Triangles { get; init; }
    public required IReadOnlyList<Ground> Owner { get; init; }
    /// <summary>The triangle across the edge opposite each corner (three per triangle), -1 outside.</summary>
    public required IReadOnlyList<int> Across { get; init; }

    public double AreaOf(int triangle)
    {
        var (a, b, c) = Triangles[triangle];
        var o = Vertices[a].ToP2();
        return P2.Cross(Vertices[b].ToP2() - o, Vertices[c].ToP2() - o) / 2;
    }

    /// <summary>What is at a spot (slow: looks at every triangle; meant for tests and tools).</summary>
    public Ground At(P2 p)
    {
        var m = Mm.From(p);
        for (int t = 0; t < Triangles.Count; t++)
        {
            var (a, b, c) = Triangles[t];
            if (Exact.Orient(Vertices[a], Vertices[b], m) >= 0 && Exact.Orient(Vertices[b], Vertices[c], m) >= 0 && Exact.Orient(Vertices[c], Vertices[a], m) >= 0) return Owner[t];
        }
        return default;
    }
}
