using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Roadworks.Geometry;

namespace Roadworks.Recipes;

/// <summary>A recipe that cannot be used, with what is wrong in words a person (or an AI) can act on.</summary>
public sealed class RecipeException(string message) : Exception(message);

/// <summary>Reads and writes recipes: plain JSON, snake_case, documented in docs/RECIPE_FORMAT.md.</summary>
public static class RecipeFile
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, // a misspelt field is an error, never ignored
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new PointConverter(), new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false) },
    };

    public static Recipe Parse(string json)
    {
        JsonObject root;
        try
        {
            root = JsonNode.Parse(json, documentOptions: new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
                   ?? throw new RecipeException("A recipe is a JSON object.");
        }
        catch (JsonException e) { throw new RecipeException("Not readable as JSON: " + e.Message); }
        if ((string?)root["format"]?.ToString() != Recipe.FormatName) throw new RecipeException($"This is not a recipe: \"format\" must be \"{Recipe.FormatName}\".");
        if (!int.TryParse(root["version"]?.ToString(), out int version) || version < 1) throw new RecipeException("\"version\" is missing.");
        if (version > Recipe.CurrentVersion) throw new RecipeException($"The recipe has version {version}; this Roadworks knows versions up to {Recipe.CurrentVersion}.");
        try { return JsonSerializer.Deserialize<Recipe>(json, Json)!; }
        catch (JsonException e) { throw new RecipeException(e.Message); }
    }

    public static Recipe Load(string path) => Parse(File.ReadAllText(path));

    public static string Write(Recipe recipe) => JsonSerializer.Serialize(recipe, Json).Replace("\r\n", "\n") + "\n";

    private sealed class PointConverter : JsonConverter<P2>
    {
        public override P2 Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o)
        {
            if (r.TokenType != JsonTokenType.StartArray) throw new JsonException("A point is written [x, z].");
            r.Read(); double x = r.GetDouble();
            r.Read(); double z = r.GetDouble();
            r.Read();
            if (r.TokenType != JsonTokenType.EndArray) throw new JsonException("A point is written [x, z], two numbers.");
            return new P2(x, z);
        }
        public override void Write(Utf8JsonWriter w, P2 p, JsonSerializerOptions o) =>
            w.WriteRawValue(FormattableString.Invariant($"[{p.X}, {p.Z}]"));
    }
}

/// <summary>Checks a recipe before anything is built from it.</summary>
public static class RecipeCheck
{
    /// <summary>Throws <see cref="RecipeException"/> for what cannot be built; returns remarks about what looks odd.</summary>
    public static List<string> Check(Recipe r)
    {
        var remarks = new List<string>();
        static RecipeException Bad(string m) => new(m);
        static bool Between(double v, double lo, double hi) => v >= lo && v <= hi; // false for NaN as well

        var types = new Dictionary<string, RoadType>();
        foreach (var t in r.Types)
        {
            if (t.Id.Length == 0 || !types.TryAdd(t.Id, t)) throw Bad($"Road type id \"{t.Id}\" is empty or used twice.");
            CheckType(t);
        }
        foreach (var t in RoadTypes.All) types.TryAdd(t.Id, t);

        var nodes = new Dictionary<string, Node>();
        foreach (var n in r.Nodes)
        {
            if (n.Id.Length == 0 || !nodes.TryAdd(n.Id, n)) throw Bad($"Node id \"{n.Id}\" is empty or used twice.");
            if (!Near(n.At)) throw Bad($"Node \"{n.Id}\" is more than 100 km from the origin.");
            if (!Between(n.CornerRadius, 0.5, 50)) throw Bad($"Node \"{n.Id}\": corner_radius must be 0.5 to 50 m.");
            if (n.Kind == NodeKind.Roundabout)
            {
                var q = n.Roundabout ?? new Roundabout();
                if (!Between(q.IslandRadius, 1, 200) || !Between(q.RingWidth, 3, 30) || !Between(q.FlareRadius, 1, 60))
                    throw Bad($"Roundabout \"{n.Id}\": island_radius 1 to 200, ring_width 3 to 30, flare_radius 1 to 60 m.");
            }
            else if (n.Roundabout != null) remarks.Add($"Node \"{n.Id}\" has roundabout sizes but is not a roundabout.");
        }
        var ids = new HashSet<string>();
        foreach (var road in r.Roads)
        {
            if (road.Id.Length == 0 || !ids.Add(road.Id)) throw Bad($"Road id \"{road.Id}\" is empty or used twice.");
            if (!nodes.TryGetValue(road.From, out var a)) throw Bad($"Road \"{road.Id}\" starts at \"{road.From}\", which does not exist.");
            if (!nodes.TryGetValue(road.To, out var b)) throw Bad($"Road \"{road.Id}\" ends at \"{road.To}\", which does not exist.");
            if (!types.ContainsKey(road.Type)) throw Bad($"Road \"{road.Id}\" has the unknown type \"{road.Type}\".");
            if (!Between(road.BendRadius, 0, 2000)) throw Bad($"Road \"{road.Id}\": bend_radius must be 0 to 2000 m.");
            if (road.Via.Any(p => !Near(p))) throw Bad($"Road \"{road.Id}\" goes more than 100 km from the origin.");
            double length = 0;
            var last = a.At;
            foreach (var p in road.Via.Append(b.At)) { length += P2.Distance(last, p); last = p; }
            if (length < 0.5) throw Bad($"Road \"{road.Id}\" is shorter than half a metre.");
            if (road.Rise is { } rise && !Between(rise, 0, 200)) throw Bad($"Road \"{road.Id}\": rise must be 0 to 200 m (for a tunnel it counts downwards).");
            if (road.Rise != null && road.Structure == Structure.Ground) remarks.Add($"Road \"{road.Id}\" has a rise but is neither bridge nor tunnel.");
        }
        foreach (var n in r.Nodes)
        {
            int uses = r.Roads.Count(q => q.From == n.Id) + r.Roads.Count(q => q.To == n.Id);
            if (uses == 0) remarks.Add($"No road uses node \"{n.Id}\".");
            if (uses > 1 && n.Kind == NodeKind.OpenEnd) remarks.Add($"Node \"{n.Id}\" is an open end but {uses} roads meet there; it is treated as a junction.");
        }
        ids.Clear();
        foreach (var t in r.Tracks)
        {
            if (t.Id.Length == 0 || !ids.Add(t.Id)) throw Bad($"Track id \"{t.Id}\" is empty or used twice.");
            if (t.Points.Count < 2 || t.Points.Any(p => !Near(p))) throw Bad($"Track \"{t.Id}\" needs at least two points within 100 km.");
            if (t.Points.Zip(t.Points.Skip(1), P2.Distance).Sum() < 0.5) throw Bad($"Track \"{t.Id}\" is shorter than half a metre.");
            if (!Between(t.Gauge, 0.5, 2) || !Between(t.Width, t.Gauge + 0.3, 8)) throw Bad($"Track \"{t.Id}\": gauge 0.5 to 2 m, width at least 0.3 m more than that and 8 m at most.");
            if (t.Structure == Structure.Tunnel) throw Bad($"Track \"{t.Id}\": tracks cannot go through tunnels yet.");
            if (t.Rise is { } up && !Between(up, 0, 200)) throw Bad($"Track \"{t.Id}\": rise must be 0 to 200 m.");
        }
        ids.Clear();
        foreach (var a in r.Areas)
        {
            if (a.Id.Length == 0 || !ids.Add(a.Id)) throw Bad($"Area id \"{a.Id}\" is empty or used twice.");
            if (a.Outline.Count < 3 || a.Outline.Any(p => !Near(p))) throw Bad($"Area \"{a.Id}\" needs at least three corners within 100 km.");
            if (Math.Abs(P2.Area(a.Outline)) < 1) throw Bad($"Area \"{a.Id}\" is smaller than a square metre.");
            if (!Between(a.Height, 0, 1) || !Between(a.Join, 0, 10)) throw Bad($"Area \"{a.Id}\": height 0 to 1, join 0 to 10 m.");
            if (a.Kerb != 0 && !Between(a.Kerb, 0.08, 1)) throw Bad($"Area \"{a.Id}\": kerb must be 0, or 0.08 to 1 m.");
        }
        foreach (var c in r.Crossings) if (!Near(c.At) || !Between(c.Width, 1, 20)) throw Bad("A crossing needs a place within 100 km and a width of 1 to 20 m.");
        foreach (var d in r.KerbDrops) if (!Near(d.At) || !Between(d.Width, 0.5, 50) || !Between(d.Height, 0, 1)) throw Bad("A kerb drop needs a place within 100 km, a width of 0.5 to 50 m and a height of 0 to 1 m.");
        return remarks;

        static bool Near(P2 p) => Between(p.X, -99_000, 99_000) && Between(p.Z, -99_000, 99_000);
    }

    private static void CheckType(RoadType t)
    {
        void Need(double v, double lo, double hi, string what)
        {
            if (!(v >= lo && v <= hi)) throw new RecipeException($"Road type \"{t.Id}\": {what} must be {lo} to {hi}.");
        }
        Need(t.LaneWidth, 1, 8, "lane_width");
        if (t.Median != 0) Need(t.Median, 0.4, 60, "median (or 0)");
        Need(t.MedianKerb, 0.08, 1, "median_kerb");
        Need(t.MedianHeight, 0, 1, "median_height");
        foreach (var (s, name) in new[] { (t.Right, "right"), (t.Left ?? t.Right, "left") })
        {
            Need(s.Lanes, 0, 8, name + ".lanes");
            if (s.BikeLane != 0) Need(s.BikeLane, 0.5, 6, name + ".bike_lane (or 0)");
            if (s.Shoulder != 0) Need(s.Shoulder, 0.2, 10, name + ".shoulder (or 0)");
            if (s.Kerb != 0) Need(s.Kerb, 0.08, 1, name + ".kerb (or 0)");
            if (s.Verge != 0) Need(s.Verge, 0.3, 30, name + ".verge (or 0)");
            if (s.Pavement != 0) Need(s.Pavement, 0.5, 30, name + ".pavement (or 0)");
            Need(s.KerbHeight, 0, 1, name + ".kerb_height");
            if (s.Shoulder > 0 && s.Kerb + s.Verge + s.Pavement > 0)
                throw new RecipeException($"Road type \"{t.Id}\": a side has a soft shoulder or a kerb with verge and pavement, not both.");
        }
        Need(t.Half * 2, 1.5, 100, "total width of lanes");
    }
}
