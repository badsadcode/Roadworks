using System.Numerics;
using Roadworks.Cli;
using Roadworks.Geometry;
using Roadworks.Meshing;
using Roadworks.Planning;

namespace Roadworks.Tests;

/// <summary>A checker that never complains proves nothing, so faults are planted and have to be found.</summary>
public class CheckerTests
{
    private static RoadworksResult Good() => Roadbuilder.Build(Samples.Star("t", 40, (0, "urban_street"), (90, "green_street"), (200, "boulevard")));

    private static RoadworksResult Put(RoadworksResult r, Plan? plan = null, IReadOnlyList<MeshPart>? meshes = null) =>
        new([r.Layers[0] with { Plan = plan ?? r.Plan, Meshes = meshes ?? r.Layers[0].Meshes }, .. r.Layers.Skip(1)], r.Markings, r.Remarks);

    private static Plan With(Plan p, IReadOnlyList<Mm>? vertices = null, IReadOnlyList<(int, int, int)>? triangles = null, IReadOnlyList<Ground>? owner = null, IReadOnlyList<int>? across = null) => new()
    {
        Vertices = vertices ?? p.Vertices, Triangles = triangles?.Select(t => (t.Item1, t.Item2, t.Item3)).ToList() ?? p.Triangles,
        Owner = owner ?? p.Owner, Across = across ?? p.Across, Height = p.Height, Lift = p.Lift,
    };

    [Fact]
    public void A_good_network_passes() => Assert.Empty(ResultCheck.Check(Good()));

    [Fact]
    public void A_missing_triangle_is_found()
    {
        var r = Good();
        // one with three neighbours: a hole in the middle
        int t = Enumerable.Range(0, r.Plan.Triangles.Count).First(i => r.Plan.Across[3 * i] >= 0 && r.Plan.Across[3 * i + 1] >= 0 && r.Plan.Across[3 * i + 2] >= 0);
        var tri = r.Plan.Triangles.Where((_, i) => i != t).ToList();
        Assert.NotEmpty(ResultCheck.Check(Put(r, With(r.Plan, triangles: tri, owner: r.Plan.Owner.Where((_, i) => i != t).ToList(), across: r.Plan.Across.Where((_, i) => i / 3 != t).ToList()))));
    }

    [Fact]
    public void A_vertex_out_of_place_is_found()
    {
        var r = Good();
        var v = r.Plan.Vertices.ToList();
        v[v.Count / 2] = new Mm(v[v.Count / 2].X + 15_000, v[v.Count / 2].Z);
        Assert.NotEmpty(ResultCheck.Check(Put(r, With(r.Plan, vertices: v))));
    }

    [Fact]
    public void Two_networks_on_the_same_ground_are_found()
    {
        // each clean by itself, laid over each other a little aside: only the overlap test can see this
        var r = Good();
        int n = r.Plan.Vertices.Count, m = r.Plan.Triangles.Count;
        var both = new Plan
        {
            Vertices = r.Plan.Vertices.Concat(r.Plan.Vertices.Select(v => new Mm(v.X + 1357, v.Z + 2468))).ToList(),
            Triangles = r.Plan.Triangles.Concat(r.Plan.Triangles.Select(t => (t.A + n, t.B + n, t.C + n))).ToList(),
            Owner = r.Plan.Owner.Concat(r.Plan.Owner).ToList(),
            Across = r.Plan.Across.Concat(r.Plan.Across.Select(a => a < 0 ? -1 : a + m)).ToList(),
            Height = r.Plan.Height.Concat(r.Plan.Height).ToList(), Lift = r.Plan.Lift.Concat(r.Plan.Lift).ToList(),
        };
        Assert.Contains(ResultCheck.Check(Put(r, both)), s => s.Contains("overlap"));
    }

    [Fact]
    public void A_missing_kerb_face_is_found()
    {
        var r = Good();
        var kerb = r.Meshes.First(m => m.Material == "kerb");
        var copy = new MeshPart("kerb");
        copy.Positions.AddRange(kerb.Positions); copy.Normals.AddRange(kerb.Normals); copy.Uv.AddRange(kerb.Uv);
        copy.Indices.AddRange(kerb.Indices.Take(kerb.Indices.Count - 3));
        Assert.Contains(ResultCheck.Check(Put(r, meshes: r.Meshes.Select(m => m == kerb ? copy : m).ToList())), s => s.Contains("open edges"));
    }

    [Fact]
    public void A_wrong_owner_is_found()
    {
        var recipe = Samples.Straight("urban_street", 260);
        recipe.Nodes[0].At = new P2(-130, 0); recipe.Nodes[1].At = new P2(130, 0);
        var r = Roadbuilder.Build(recipe);
        Assert.Empty(SenseCheck.Check(recipe, r));
        var owner = r.Plan.Owner.Select(g => g.Kind == Kind.Pavement ? g with { Kind = Kind.Verge } : g).ToList();
        Assert.NotEmpty(SenseCheck.Check(recipe, Put(r, With(r.Plan, owner: owner))));
    }
}
