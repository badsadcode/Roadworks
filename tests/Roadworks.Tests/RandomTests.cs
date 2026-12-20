using Roadworks.Cli;
using Roadworks.Recipes;
using Xunit.Abstractions;

namespace Roadworks.Tests;

public class RandomTests(ITestOutputHelper output)
{
    /// <summary>
    /// The promise of the whole project: no overlap, no gap, no open edge, no splinter, whatever the network. Set
    /// ROADWORKS_SEEDS to try more (or fewer) than the usual 2000. A failing seed is named and drawn in out/torture.
    /// </summary>
    [Fact]
    public void Thousands_of_random_networks_are_clean()
    {
        int count = int.TryParse(Environment.GetEnvironmentVariable("ROADWORKS_SEEDS"), out int n) ? n : 2000;
        string pictures = Path.Combine(Root(), "out", "torture");
        var failures = Torture.Run(0, count, 8, pictures);
        foreach (var f in failures) output.WriteLine($"seed {f.Seed}: {f.What}");
        Assert.True(failures.Count == 0, $"{failures.Count} of {count} failed; recipes and pictures are in {pictures}. First: seed {failures.FirstOrDefault()?.Seed}: {failures.FirstOrDefault()?.What}");
    }

    [Fact]
    public void Seeds_that_once_failed_stay_fixed() =>
        // 2002821: the polygon library gave up on a union; 504560: a needle of verge in the distant version; 10235: a splinter in the distant version; 574 and 898: a median that ran into the outer kerb
        Assert.All(new ulong[] { 574, 898, 10235, 504560, 2002821 }, seed => Assert.Null(Torture.Try(seed, false)));

    [Fact]
    public void Seams_that_once_failed_stay_fixed() =>
        // points on the two sides of a seam that did not meet, or met so badly that a triangle flipped; 233: outlines that never settled
        Assert.All(new ulong[] { 5, 63, 105, 176, 187, 191, 225, 230, 233, 285, 332, 369, 481, 605, 1057, 1066, 1199, 1669, 10223, 12115, 4000343, 4000628, 4001754, 4001777 }, seed => Assert.Null(Torture.Try(seed)));

    [Fact]
    public void Networks_with_tracks_that_once_failed_stay_fixed() =>
        // a floating bridge without a height on a shared deck; a splinter at a seam; a bed's point merged into a raised one; 13000542: the polygon library gave up three times
        Assert.All(new ulong[] { 10000206, 10000465, 10001899, 13000542 }, seed => Assert.Null(Torture.Try(seed)));

    [Fact]
    public void Neighbouring_seeds_give_different_networks()
    {
        // they once did not: each was the last one's sequence moved by one place
        var texts = Enumerable.Range(0, 200).Select(i => RecipeFile.Write(RandomNetworks.Make((ulong)i))).ToList();
        var points = Enumerable.Range(0, 200).SelectMany(i => RandomNetworks.Make((ulong)i).Nodes.Where(p => p.At.X != 0).Select(p => p.At)).ToList();
        Assert.Equal(200, texts.Distinct().Count());
        Assert.True(points.Distinct().Count() > points.Count * 0.99);
    }

    internal static string Root()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "Roadworks.slnx"))) d = d.Parent;
        return d?.FullName ?? AppContext.BaseDirectory;
    }
}
