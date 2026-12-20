using Roadworks.Cli;
using Roadworks.Geometry;
using Roadworks.Geometry.Reused;
using Roadworks.Recipes;

namespace Roadworks.Tests;

/// <summary>Our own sums of shapes against those of NetTopologySuite: not nearly the same, the same.</summary>
public class ReusedTests
{
    /// <summary>The same numbers every time, without the system's own dice.</summary>
    private sealed class Dice(ulong seed)
    {
        private ulong _s = seed * 0x9E3779B97F4A7C15UL + 1;
        public double Next(double from, double to)
        {
            _s ^= _s << 13; _s ^= _s >> 7; _s ^= _s << 17;
            return from + (to - from) * ((_s >> 11) / (double)(1UL << 53));
        }
    }

    /// <summary>Strips, discs and blocks on top of each other, some sharing edges and corners exactly, as roads do.</summary>
    private static List<P2[]> Heap(ulong seed)
    {
        var dice = new Dice(seed);
        var to = new List<P2[]>();
        double far = seed % 3 == 0 ? 5000 : 0; // far from the origin numbers are coarser
        int n = 3 + (int)dice.Next(0, 25);
        for (int i = 0; i < n; i++)
        {
            P2 p = new(far + dice.Next(-40, 40), dice.Next(-40, 40));
            double turn = seed % 4 == 0 ? Math.PI / 2 * (int)dice.Next(0, 4) : dice.Next(0, 6.28);
            if (seed % 4 == 0) p = new(Math.Round(p.X), Math.Round(p.Z));
            switch ((int)dice.Next(0, 4))
            {
                case 0: to.Add(Shapes.Disc(p, dice.Next(0.5, 12))); break;
                case 1: Shapes.AddFan(to, p, Shapes.Turn(new(1, 0), turn), dice.Next(-5, 5), dice.Next(1, 15)); break;
                default:
                {
                    // a crooked strip, and the one beside it along the same edge
                    P2 d = Shapes.Turn(new(1, 0), turn);
                    double w = Math.Round(dice.Next(1, 8));
                    var (one, two) = (new Shapes.Ribbon(to), new Shapes.Ribbon(to));
                    for (int k = 0; k < 8; k++)
                    {
                        P2 q = p + d * 5, e = Shapes.Turn(d, dice.Next(-0.4, 0.4));
                        one.Add(p - d.Right * w, p + d.Right * w, q - e.Right * w, q + e.Right * w);
                        if (seed % 2 == 0) two.Add(p + d.Right * w, p + d.Right * (w + 2), q + e.Right * w, q + e.Right * (w + 2));
                        (p, d) = (q, e);
                    }
                    one.Flush(); two.Flush();
                    break;
                }
            }
        }
        return to;
    }

    private static void Same(Region library, Region? ours, string what)
    {
        Assert.True(ours != null, what + ": gave up");
        Assert.True(library.Rings.Count == ours!.Rings.Count, $"{what}: {library.Rings.Count} and {ours.Rings.Count} rings");
        for (int i = 0; i < library.Rings.Count; i++) Assert.True(library.Rings[i].SequenceEqual(ours.Rings[i]), $"{what}: ring {i} differs");
    }

    [Fact]
    public void Our_sums_of_shapes_are_the_librarys_to_the_last_bit()
    {
        Parallel.For(1, 600, new ParallelOptions { MaxDegreeOfParallelism = 8 }, n =>
        {
            List<P2[]> a = Heap((ulong)n), b = Heap((ulong)n + 100_000);
            Region p = Shapes.UnionByLibrary(a), q = Shapes.UnionByLibrary(b);
            Same(p, Workshop.Union(a), $"{n} union");
            Same(Shapes.WithoutByLibrary(p, q), Workshop.Combine(p, q, Sum.FirstOnly), $"{n} without");
            Same(Shapes.CommonByLibrary(p, q), Workshop.Combine(p, q, Sum.Both), $"{n} common");
            foreach (double by in new[] { 6, 0.75, 0.008, -0.004, -0.75, -3 })
            {
                var grown = Shapes.GrowByLibrary(p, by, 8, 0.002);
                Same(grown, Workshop.Grow(p, by, 8, 0.002), $"{n} grown by {by}");
                // what the pockets are made of: there and back, and the difference, which is all slivers
                if (by != 0.75) continue;
                var filled = Shapes.GrowByLibrary(grown, -by, 11, 0.002);
                Same(filled, Workshop.Grow(grown, -by, 11, 0.002), $"{n} back");
                Same(Shapes.WithoutByLibrary(filled, p), Workshop.Combine(filled, p, Sum.FirstOnly), $"{n} pockets");
            }
        });
    }
}

/// <summary>Runs on its own: other tests would count too.</summary>
[CollectionDefinition("Alone", DisableParallelization = true)]
public class Alone;

[Collection("Alone")]
public class GarbageTests
{
    /// <summary>
    /// A game stops while memory is cleared up, so building must not throw much away (D23). These two places in Warsaw took
    /// 2190 and 3158 MB before that was looked after, and 111 and 150 MB after it. How long it takes is not tested: that depends on the computer.
    /// </summary>
    [Theory]
    [InlineData("plac_konstytucji", 170)]
    [InlineData("rondo_dmowskiego", 230)]
    public void A_piece_of_a_city_makes_little_garbage(string place, double megabytes)
    {
        var recipe = RecipeFile.Load(Path.Combine(RandomTests.Root(), "samples", "places", place + ".recipe.json"));
        Roadbuilder.Build(recipe); Roadbuilder.Build(recipe); // the first ones make the memory that is kept
        var run = Pieces.Measure([recipe, recipe, recipe, recipe], 1);
        Assert.True(run.MegabytesEach < megabytes, $"{run.MegabytesEach:0} MB");
    }
}
