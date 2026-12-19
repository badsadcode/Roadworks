using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Roadworks.Cli;
using Roadworks.Export;
using Roadworks.Recipes;

namespace Roadworks.Tests;

public class FileTests
{
    private const string Small = """{"format":"roadworks-recipe","version":1,"nodes":[{"id":"a","at":[0,0]},{"id":"b","at":[50,0]}],"roads":[{"id":"r","from":"a","to":"b"}]}""";

    [Fact]
    public void A_recipe_survives_writing_and_reading()
    {
        foreach (var s in Samples.All())
        {
            string text = RecipeFile.Write(s.Recipe);
            Assert.Equal(text, RecipeFile.Write(RecipeFile.Parse(text)));
        }
        Assert.Equal(ulong.MaxValue, RecipeFile.Parse(RecipeFile.Write(new Recipe { Seed = ulong.MaxValue })).Seed);
    }

    [Theory]
    [InlineData("\"to\":\"b\"", "\"to\":\"b\",\"tpye\":\"boulevard\"", "tpye")]
    [InlineData("\"to\":\"b\"", "\"to\":\"x\"", "does not exist")]
    [InlineData("\"to\":\"b\"", "\"to\":\"b\",\"type\":\"canal\"", "canal")]
    [InlineData("[50,0]", "[0,0]", "shorter")]
    [InlineData("\"version\":1", "\"version\":2", "version")]
    [InlineData("\"version\":1", "\"version\":1,\"areas\":[{\"id\":\"q\",\"outline\":[[0,0],[9,0]]}]", "three corners")]
    [InlineData("\"to\":\"b\"", "\"to\":\"b\",\"structure\":\"bridge\",\"rise\":-3", "rise")]
    [InlineData("roadworks-recipe", "something", "format")]
    [InlineData("\"id\":\"b\"", "\"id\":\"a\"", "twice")]
    public void A_bad_recipe_is_refused_in_plain_words(string old, string put, string says)
    {
        Roadbuilder.Build(RecipeFile.Parse(Small));
        var e = Assert.Throws<RecipeException>(() => Roadbuilder.Build(RecipeFile.Parse(Small.Replace(old, put))));
        Assert.Contains(says, e.Message);
    }

    [Fact]
    public void The_files_follow_the_exchange_format()
    {
        string folder = Directory.CreateTempSubdirectory("roadworks").FullName;
        try
        {
            var recipe = Samples.All().First(s => s.Name == "short_link").Recipe;
            recipe.License = "ODbL-1.0"; recipe.Attribution = "© OpenStreetMap contributors";
            RoadFiles.Write(recipe, folder, DateTimeOffset.UnixEpoch);
            var m = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "short_link.noor.json"))).RootElement;
            var schema = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "noor.asset.schema.json"))).RootElement;
            foreach (var need in schema.GetProperty("required").EnumerateArray()) Assert.True(m.TryGetProperty(need.GetString()!, out _), need.GetString());
            // not checked against the schema's own pattern: that allows only Noor... and Bad... so far (D11)
            Assert.Equal("Roadworks", m.GetProperty("generator").GetProperty("tool").GetString());
            Assert.Equal("© OpenStreetMap contributors", m.GetProperty("license").GetProperty("attribution").GetString());
            foreach (var f in m.GetProperty("files").EnumerateArray())
            {
                var data = File.ReadAllBytes(Path.Combine(folder, f.GetProperty("path").GetString()!));
                Assert.Equal(f.GetProperty("sha256").GetString(), Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)).ToLowerInvariant());
            }
            // the GLB: its own sizes add up, its root says what it is, and collision is marked as such
            var glb = File.ReadAllBytes(Path.Combine(folder, "short_link.glb"));
            Assert.Equal((uint)glb.Length, BitConverter.ToUInt32(glb, 8));
            var json = JsonDocument.Parse(Encoding.UTF8.GetString(glb, 20, (int)BitConverter.ToUInt32(glb, 12))).RootElement;
            var nodes = json.GetProperty("nodes").EnumerateArray().ToList();
            Assert.Equal(m.GetProperty("id").GetString(), nodes[0].GetProperty("extras").GetProperty("noor").GetProperty("id").GetString());
            Assert.Equal("mesh", nodes.Single(n => n.GetProperty("name").GetString()!.EndsWith("-colonly")).GetProperty("extras").GetProperty("noor").GetProperty("collision").GetString());
            // the same recipe again: the same bytes
            RoadFiles.Write(recipe, Path.Combine(folder, "again"), DateTimeOffset.UnixEpoch);
            foreach (string f in Directory.GetFiles(folder)) Assert.Equal(File.ReadAllBytes(f), File.ReadAllBytes(Path.Combine(folder, "again", Path.GetFileName(f))));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void The_command_line_says_when_something_is_wrong()
    {
        string file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            File.WriteAllText(file, Small);
            Assert.Equal(0, Program.Main(["check", file]));
            File.WriteAllText(file, Small.Replace("\"b\"}", "\"zz\"}"));
            Assert.Equal(1, Program.Main(["check", file]));
            Assert.Equal(2, Program.Main(["dance"]));
        }
        finally { File.Delete(file); }
    }
}
