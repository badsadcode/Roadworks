using System.Globalization;
using System.Text.Json;
using Roadworks.Geometry;
using Roadworks.Recipes;

namespace Roadworks.Osm;

/// <summary>
/// Makes a recipe from OpenStreetMap data, in the JSON form the Overpass service gives (tools/cut_map.py cuts the same from
/// a big .osm.pbf file). What the map does not say is guessed from the kind of road (D16, docs/OSM.md).
/// </summary>
public sealed class OsmImport
{
    private sealed record Way(long Id, List<long> Nodes, Dictionary<string, string> Tags)
    {
        public string this[string key] => Tags.GetValueOrDefault(key, "");
        public string Class => this["highway"].Replace("_link", "");
    }

    private readonly Dictionary<long, P2> _at = [];
    private readonly Dictionary<long, Dictionary<string, string>> _nodeTags = [];
    private readonly List<Way> _ways = [];
    private readonly Recipe _recipe = new() { License = "ODbL-1.0", Attribution = "© OpenStreetMap contributors" };
    private readonly Dictionary<string, RoadType> _types = [];

    /// <param name="json">The data.</param>
    /// <param name="name">Name of the recipe.</param>
    /// <param name="projection">Null: true to scale around the middle of the data.</param>
    /// <param name="centre">What becomes [0, 0]; null: the middle of the data.</param>
    public static Recipe Read(string json, string name, Projection? projection = null, (double Lat, double Lon)? centre = null) => new OsmImport().Run(json, name, projection, centre);

    private static readonly HashSet<string> Kept = ["motorway", "trunk", "primary", "secondary", "tertiary", "unclassified", "residential", "living_street", "service", "pedestrian", "track"];

    private Recipe Run(string json, string name, Projection? projection, (double Lat, double Lon)? centre)
    {
        JsonElement[] elements;
        try { elements = JsonDocument.Parse(json).RootElement.GetProperty("elements").EnumerateArray().ToArray(); }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { throw new RecipeException("This is not OpenStreetMap data in Overpass' JSON form: " + e.Message); }
        static Dictionary<string, string> Tags(JsonElement e) => e.TryGetProperty("tags", out var t) ? t.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString() ?? "") : [];
        var places = new List<(long Id, double Lat, double Lon, Dictionary<string, string> Tags)>();
        foreach (var e in elements)
            switch (e.GetProperty("type").GetString())
            {
                case "node" when e.TryGetProperty("lat", out var lat): places.Add((e.GetProperty("id").GetInt64(), lat.GetDouble(), e.GetProperty("lon").GetDouble(), Tags(e))); break;
                case "way" when e.TryGetProperty("nodes", out var nodes): _ways.Add(new(e.GetProperty("id").GetInt64(), nodes.EnumerateArray().Select(n => n.GetInt64()).ToList(), Tags(e))); break;
            }
        if (places.Count == 0) throw new RecipeException("There is no OpenStreetMap node in this file.");
        var mid = centre ?? ((places.Min(p => p.Lat) + places.Max(p => p.Lat)) / 2, (places.Min(p => p.Lon) + places.Max(p => p.Lon)) / 2);
        projection ??= Projection.Around(mid.Item1, mid.Item2);
        var origin = projection.ToMetres(mid.Item1, mid.Item2);
        origin = new(Math.Round(origin.X), Math.Round(origin.Z));
        _recipe.Name = name;
        _recipe.Place = new() { Projection = projection.Name, East = origin.X, North = -origin.Z };
        foreach (var (id, lat, lon, tags) in places)
        {
            var p = projection.ToMetres(lat, lon) - origin;
            _at[id] = new(Math.Round(p.X, 2), Math.Round(p.Z, 2));
            if (tags.Count > 0) _nodeTags[id] = tags;
        }
        _ways.Sort((a, b) => a.Id.CompareTo(b.Id));
        Areas();
        Roads();
        Tracks();
        foreach (var (id, tags) in _nodeTags.OrderBy(t => t.Key))
            if (tags.GetValueOrDefault("highway") == "crossing" && _onRoad.Contains(id))
                _recipe.Crossings.Add(new() { At = _at[id], Stripes = tags.GetValueOrDefault("crossing") != "unmarked" && tags.GetValueOrDefault("crossing:markings") != "no" });
        _recipe.Types = _types.Values.ToList();
        return _recipe;
    }

    // ---- areas

    private readonly List<(Area Area, List<P2> Ring)> _parking = [];

    private void Areas()
    {
        foreach (var w in _ways)
        {
            if (w.Nodes.Count < 4 || w.Nodes[0] != w.Nodes[^1] || w.Nodes.Any(n => !_at.ContainsKey(n))) continue;
            AreaKind kind;
            string parking = w["parking"];
            if (w["amenity"] == "parking" && parking is not ("underground" or "multi-storey" or "rooftop" or "carports" or "sheds")) kind = AreaKind.CarPark;
            else if (w["place"] == "square" || (w["highway"] is "pedestrian" or "footway" && w["area"] == "yes")) kind = AreaKind.Square;
            else continue;
            if (w["layer"].StartsWith('-') || w["tunnel"] is not ("" or "no")) continue;
            var ring = w.Nodes.Take(w.Nodes.Count - 1).Select(n => _at[n]).ToList();
            double size = Math.Abs(P2.Area(ring));
            if (size < 4) continue;
            bool beside = kind == AreaKind.CarPark && parking is "street_side" or "lane" or "on_kerb" or "half_on_kerb";
            var area = new Area
            {
                Id = "w" + w.Id, Kind = kind, Outline = ring, OpenToRoad = beside, Bays = kind == AreaKind.CarPark && !beside && size > 250,
                Surface = kind == AreaKind.Square || w["surface"] != "" ? SurfaceOf(w["surface"], kind == AreaKind.Square ? Surface.Paving : Surface.Asphalt) : null,
                Join = beside ? 2.5 : 2, Height = 0.12,
            };
            _recipe.Areas.Add(area);
            if (kind == AreaKind.CarPark) _parking.Add((area, ring));
        }
    }

    private static Surface SurfaceOf(string tag, Surface guess) => tag switch
    {
        "asphalt" => Surface.Asphalt,
        "concrete" or "concrete:plates" or "concrete:lanes" => Surface.Concrete,
        "sett" or "cobblestone" or "unhewn_cobblestone" or "cobblestone:flattened" => Surface.Cobble,
        "paving_stones" or "paving_stones:lanes" or "bricks" or "grass_paver" or "tiles" => Surface.Paving,
        "gravel" or "fine_gravel" or "compacted" or "pebblestone" or "unpaved" => Surface.Gravel,
        "dirt" or "earth" or "ground" or "mud" or "sand" => Surface.Dirt,
        "grass" => Surface.Grass,
        _ => guess,
    };

    // ---- roads

    private readonly HashSet<long> _onRoad = [];

    private void Roads()
    {
        var roads = _ways.Where(w => Kept.Contains(w.Class) && w["area"] != "yes" && w["access"] != "no" && !(w["layer"].StartsWith('-') && w["tunnel"] is "" or "no" && w["bridge"] == "")).ToList();
        // aisles inside a mapped car park are part of it
        roads.RemoveAll(w => w["service"] == "parking_aisle" && w.Nodes.Where(_at.ContainsKey).Select(n => _at[n]).ToList() is { Count: > 0 } p && p.Count(q => _parking.Any(a => Inside(a.Ring, q))) * 2 > p.Count);

        // round rings become roundabouts; every road that touched the ring leads to its middle instead
        var middle = new Dictionary<long, (string Id, P2 At, double Radius)>();
        foreach (var ring in Rings(roads.Where(w => w["junction"] is "roundabout" or "circular" && w.Class != "service").ToList()))
        {
            if (ring.Nodes.Any(n => !_at.ContainsKey(n))) continue; // half of it lies beyond our piece of the map
            var p = ring.Nodes.Select(n => _at[n]).ToList();
            P2 c = p.Aggregate((a, b) => a + b) * (1.0 / p.Count);
            double r = p.Average(q => P2.Distance(q, c));
            if (p.Count < 6 || r is < 5 or > 45 || p.Any(q => Math.Abs(P2.Distance(q, c) - r) > 0.18 * r)) continue;
            double width = Math.Clamp(Lanes(ring.Ways[0]).Right * 4.5, 5, 12);
            // roads that run straight through the middle make it a junction with a name, not a roundabout
            var own = ring.Ways.ToHashSet();
            if (roads.Any(w => !own.Contains(w) && w.Class != "service" && w.Nodes.Any(n => _at.TryGetValue(n, out var q) && P2.Distance(q, c) < 0.75 * r))) continue;
            string id = "o" + ring.Ways[0].Id;
            if (r - width / 2 < 1.2) continue;
            _recipe.Nodes.Add(new() { Id = id, At = new(Math.Round(c.X, 2), Math.Round(c.Z, 2)), Kind = NodeKind.Roundabout, Roundabout = new() { IslandRadius = Math.Round(r - width / 2, 1), RingWidth = width, FlareRadius = 10 } });
            foreach (long n in ring.Nodes) middle[n] = (id, c, r);
            foreach (var w in ring.Ways) roads.Remove(w);
        }

        // where roads share a node, or one ends, there is a node of the network
        var uses = new Dictionary<long, int>();
        foreach (var w in roads) foreach (long n in w.Nodes.Distinct()) uses[n] = uses.GetValueOrDefault(n) + 1;
        var made = new Dictionary<long, Node>();
        Node NodeAt(long n, bool cutOff)
        {
            if (!made.TryGetValue(n, out var node)) { made[n] = node = new() { Id = "n" + n, At = _at[n], Kind = cutOff ? NodeKind.OpenEnd : NodeKind.Auto }; _recipe.Nodes.Add(node); }
            return node;
        }
        var oneWays = roads.Where(w => OneWay(w) != 0).Select(w => (Way: w, Line: w.Nodes.Where(_at.ContainsKey).Select(n => _at[n]).ToList())).Where(w => w.Line.Count > 1).ToList();
        foreach (var w in roads)
        {
            string type = TypeOf(w, oneWays);
            // the parts of the way that are on our piece of the map
            for (int i = 0; i < w.Nodes.Count;)
            {
                if (!_at.ContainsKey(w.Nodes[i])) { i++; continue; }
                int end = i;
                while (end + 1 < w.Nodes.Count && _at.ContainsKey(w.Nodes[end + 1])) end++;
                int from = i;
                for (int k = i + 1; k <= end; k++)
                {
                    if (k < end && uses[w.Nodes[k]] < 2 && !middle.ContainsKey(w.Nodes[k])) continue;
                    AddRoad(w, type, from, k, from == i && i > 0, k == end && end < w.Nodes.Count - 1);
                    from = k;
                }
                i = end + 1;
            }
        }
        Shorten();
        // a driveway that leads nowhere near a road needs no node of its own; nodes nobody uses go
        var used = _recipe.Roads.SelectMany(r => new[] { r.From, r.To }).ToHashSet();
        _recipe.Nodes.RemoveAll(n => !used.Contains(n.Id));

        void AddRoad(Way w, string type, int a, int b, bool cutA, bool cutB)
        {
            long na = w.Nodes[a], nb = w.Nodes[b];
            var via = w.Nodes.Skip(a + 1).Take(b - a - 1).Select(n => _at[n]).ToList();
            string from, to;
            if (middle.TryGetValue(na, out var ma)) { from = ma.Id; via.Insert(0, _at[na]); } else from = NodeAt(na, cutA).Id;
            if (middle.TryGetValue(nb, out var mb)) { to = mb.Id; via.Add(_at[nb]); } else to = NodeAt(nb, cutB).Id;
            if (from == to && via.Count < 2) return;
            foreach (long n in w.Nodes.Skip(a).Take(b - a + 1)) _onRoad.Add(n);
            bool bridge = w["bridge"] is not ("" or "no"), tunnel = w["tunnel"] is "yes";
            _recipe.Roads.Add(new()
            {
                Id = $"w{w.Id}_{a}", From = from, To = to, Type = type, Via = via, BendRadius = 12,
                Structure = bridge ? Structure.Bridge : tunnel ? Structure.Tunnel : Structure.Ground, Layer = bridge ? Level(w) : null,
                Driveway = !bridge && !tunnel && (w["service"] is "driveway" or "parking_aisle" || w["highway"] is "track" || w["tunnel"] == "building_passage"),
            });
        }
    }

    private void Tracks()
    {
        foreach (var w in _ways.Where(w => w["railway"] == "tram"))
        {
            bool bridge = w["bridge"] is not ("" or "no");
            if (w["tunnel"] is not ("" or "no") || (w["layer"].StartsWith('-') && !bridge)) continue;
            double gauge = Number(w["gauge"]) is { } mm and >= 600 and <= 1700 ? mm / 1000 : 1.435;
            TrackBed? bed = w["surface"] == "" ? null : SurfaceOf(w["surface"], Surface.Gravel) switch { Surface.Gravel or Surface.Dirt => TrackBed.Gravel, Surface.Grass => TrackBed.Grass, _ => TrackBed.Paving };
            // the parts of the line that are on our piece of the map
            for (int i = 0; i < w.Nodes.Count; i++)
            {
                int from = i;
                while (i < w.Nodes.Count && _at.ContainsKey(w.Nodes[i])) i++;
                var p = w.Nodes.Skip(from).Take(i - from).Select(n => _at[n]).ToList();
                if (p.Count < 2 || p.Zip(p.Skip(1), P2.Distance).Sum() < 0.5) continue;
                _recipe.Tracks.Add(new() { Id = $"w{w.Id}_{from}", Points = p, Gauge = gauge, Bed = bed, Structure = bridge ? Structure.Bridge : Structure.Ground, Layer = bridge ? Level(w) : null });
            }
        }
    }

    private static int? Level(Way w) => int.TryParse(w["layer"], out int l) && l != 1 ? l : null;

    /// <summary>Roads shorter than a metre are slips of the mapper's hand: their two ends become one.</summary>
    private void Shorten()
    {
        var nodes = _recipe.Nodes.ToDictionary(n => n.Id);
        double Length(Road r) { double l = 0; var p = nodes[r.From].At; foreach (var q in r.Via.Append(nodes[r.To].At)) { l += P2.Distance(p, q); p = q; } return l; }
        while (_recipe.Roads.Find(r => Length(r) < 1) is { } tiny)
        {
            _recipe.Roads.Remove(tiny);
            if (tiny.From == tiny.To) continue;
            var (keep, go) = nodes[tiny.To].Kind == NodeKind.Roundabout ? (tiny.To, tiny.From) : (tiny.From, tiny.To);
            foreach (var r in _recipe.Roads) { if (r.From == go) r.From = keep; if (r.To == go) r.To = keep; }
        }
    }

    private static IEnumerable<(List<long> Nodes, List<Way> Ways)> Rings(List<Way> pieces)
    {
        var left = pieces.ToList();
        while (left.Count > 0)
        {
            var ways = new List<Way> { left[0] };
            var nodes = left[0].Nodes.ToList();
            left.RemoveAt(0);
            while (nodes[0] != nodes[^1] && left.Find(w => w.Nodes[0] == nodes[^1]) is { } next) { left.Remove(next); ways.Add(next); nodes.AddRange(next.Nodes.Skip(1)); }
            if (nodes[0] == nodes[^1]) { nodes.RemoveAt(nodes.Count - 1); yield return (nodes, ways); }
        }
    }

    // ---- what a road looks like

    private static double? Number(string s) => double.TryParse(s.Split(' ', ';')[0].Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v > 0 ? v : null;

    private static int OneWay(Way w) => w["oneway"] is "yes" or "true" or "1" || w["junction"] is "roundabout" or "circular" || w["highway"] is "motorway" ? 1 : w["oneway"] == "-1" ? -1 : 0;

    private static (int Left, int Right) Lanes(Way w)
    {
        int direction = OneWay(w);
        int n = (int)(Number(w["lanes"]) ?? (w.Class, direction != 0) switch
        {
            ("motorway" or "trunk" or "primary", true) => 2,
            ("primary", false) => 4,
            ("service" or "track" or "pedestrian", _) => 1,
            (_, true) => 1,
            _ => 2,
        });
        n = Math.Clamp(n, 1, 12);
        if (direction > 0) return (0, n);
        if (direction < 0) return (n, 0);
        if (n == 1) return (0, 1); // one lane for both directions: no line down the middle
        int forward = (int)(Number(w["lanes:forward"]) ?? (Number(w["lanes:backward"]) is { } back ? n - back : (n + 1) / 2));
        forward = Math.Clamp(forward, 1, n - 1);
        return (n - forward, forward);
    }

    private string TypeOf(Way w, List<(Way Way, List<P2> Line)> oneWays)
    {
        string kind = w.Class;
        bool big = kind is "motorway" or "trunk" or "primary" or "secondary" or "tertiary";
        var (left, right) = Lanes(w);
        double lane = kind switch { "motorway" or "trunk" => 3.75, "primary" => 3.5, "secondary" => 3.25, "tertiary" => 3.1, "residential" or "unclassified" => 2.9, "living_street" => 2.75, "pedestrian" => 5, "track" => 2.8, _ => w["service"] == "driveway" ? 3 : 3.5 };
        if (right + left == 1 && kind is "residential" or "unclassified" or "living_street") lane = 4; // room to pass a parked car
        if ((Number(w["width:carriageway"]) ?? Number(w["width"])) is { } width && width is >= 2 and <= 40) lane = Math.Clamp(width / (left + right), 2.2, 6);
        var surface = SurfaceOf(w["surface"], kind == "track" ? Surface.Dirt : kind == "pedestrian" ? Surface.Paving : Surface.Asphalt);
        bool hard = surface is Surface.Asphalt or Surface.Concrete or Surface.Cobble or Surface.Paving;
        bool rural = kind is "motorway" or "trunk" || w["maxspeed"] is "70" or "90" or "100" or "120" or "140" || w["source:maxspeed"].Contains("rural") || w["zone:traffic"].Contains("rural");

        RoadSide Side(bool isRight)
        {
            string name = isRight ? "right" : "left";
            string walk = w["sidewalk:" + name] is { Length: > 0 } s ? s : w["sidewalk:both"] is { Length: > 0 } b ? b : w["sidewalk"] switch { "both" or "separate" or "yes" => "yes", "no" or "none" => "no", var q when q == name => "yes", "left" or "right" => "no", _ => "" };
            string bike = w["cycleway:" + name] is { Length: > 0 } c ? c : w["cycleway:both"] is { Length: > 0 } d ? d : w["cycleway"];
            var side = new RoadSide { Lanes = isRight ? right : left, BikeLane = hard && kind != "service" && bike == "lane" ? 1.5 : 0 };
            if (!hard || kind == "track") { side.Shoulder = kind == "track" ? 0 : 0.6; side.ShoulderSurface = Surface.Grass; return side; }
            if (rural && walk is not ("yes" or "separate")) { side.Shoulder = big ? 1.5 : 1; side.EdgeLine = big; return side; }
            side.Kerb = 0.15;
            side.KerbHeight = kind is "service" or "living_street" ? 0.08 : 0.12;
            bool between = !isRight && OneWay(w) > 0 && big && HasTwin(w, oneWays); // the side towards the other carriageway
            bool pavement = walk is "yes" or "separate" || (walk == "" && kind is not ("service" or "motorway" or "trunk" or "pedestrian"));
            if (pavement && !between) side.Pavement = big ? 3 : 2;
            return side;
        }
        var type = new RoadType
        {
            Surface = surface, LaneWidth = Math.Round(lane, 2), Right = Side(true), Left = Side(false), Name = kind.Replace('_', ' '),
            CentreLine = kind is "service" or "living_street" or "pedestrian" or "track" or "residential" || w["lane_markings"] == "no" ? CentreLine.None : left + right > 2 ? CentreLine.Double : CentreLine.Dashed,
            LaneLines = w["lane_markings"] != "no",
        };
        // equal roads share a type
        string key = JsonSerializer.Serialize(new { type.Surface, type.LaneWidth, type.Right, type.Left, type.CentreLine, type.LaneLines, type.Name });
        if (!_types.TryGetValue(key, out var known))
        {
            string id = kind + (left + right > 0 ? $"_{left + right}" : "") + (OneWay(w) != 0 ? "_oneway" : "");
            int n = _types.Values.Count(t => t.Id == id || t.Id.StartsWith(id + "_v"));
            type.Id = n == 0 ? id : $"{id}_v{n + 1}";
            _types[key] = known = type;
        }
        return known.Id;
    }

    /// <summary>Whether the other half of a divided road runs on the left, the other way, within 35 metres.</summary>
    private bool HasTwin(Way w, List<(Way Way, List<P2> Line)> oneWays)
    {
        var line = w.Nodes.Where(_at.ContainsKey).Select(n => _at[n]).ToList();
        if (line.Count < 2) return false;
        int i = (line.Count - 1) / 2;
        P2 p = P2.Lerp(line[i], line[i + 1], 0.5), d = (line[i + 1] - line[i]).Unit();
        foreach (var (other, o) in oneWays)
        {
            if (other.Id == w.Id || other.Class != w.Class) continue;
            for (int k = 0; k + 1 < o.Count; k++)
            {
                P2 e = (o[k + 1] - o[k]).Unit();
                if (P2.Dot(d, e) > -0.85) continue;
                double far = p.ToSegment(o[k], o[k + 1], out double t);
                if (far is > 4 and < 35 && P2.Cross(d, P2.Lerp(o[k], o[k + 1], t) - p) < 0) return true;
            }
        }
        return false;
    }

    private static bool Inside(List<P2> ring, P2 p)
    {
        bool inside = false;
        for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
            if (ring[i].Z > p.Z != ring[j].Z > p.Z && p.X < (ring[j].X - ring[i].X) * (p.Z - ring[i].Z) / (ring[j].Z - ring[i].Z) + ring[i].X) inside = !inside;
        return inside;
    }
}
