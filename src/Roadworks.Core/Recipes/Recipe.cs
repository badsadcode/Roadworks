using Roadworks.Geometry;

namespace Roadworks.Recipes;

/// <summary>Everything needed to make a piece of road network again: points, roads between them, and road types (D2).</summary>
public sealed class Recipe
{
    public const string FormatName = "roadworks-recipe";
    public const int CurrentVersion = 1;

    public string Format { get; set; } = FormatName;
    public int Version { get; set; } = CurrentVersion;
    public string Name { get; set; } = "roads";
    /// <summary>For random parts (none so far); the exchange format wants every recipe to carry one.</summary>
    public ulong Seed { get; set; }
    /// <summary>The licence of the data the recipe was made from, e.g. "ODbL-1.0" for OpenStreetMap.</summary>
    public string? License { get; set; }
    /// <summary>The credit line that licence asks for, word for word.</summary>
    public string? Attribution { get; set; }
    /// <summary>Where on Earth the recipe lies, for recipes made from a map.</summary>
    public Place? Place { get; set; }
    /// <summary>A simple ground for tools and tests. Games pass their own height function instead.</summary>
    public GroundShape? Ground { get; set; }
    /// <summary>Road types of this recipe; they are found before the built-in ones with the same id.</summary>
    public List<RoadType> Types { get; set; } = [];
    public List<Node> Nodes { get; set; } = [];
    public List<Road> Roads { get; set; } = [];
    /// <summary>Tram tracks, one line per track.</summary>
    public List<Track> Tracks { get; set; } = [];
    /// <summary>Squares, car parks and lawns.</summary>
    public List<Area> Areas { get; set; } = [];
    public List<Crossing> Crossings { get; set; } = [];
    public List<KerbDrop> KerbDrops { get; set; } = [];
}

public enum AreaKind
{
    /// <summary>Paved and level with the pavements around it.</summary>
    Square,
    /// <summary>Level with the road. Roads that end in it open into it.</summary>
    CarPark,
    /// <summary>Grass at pavement height.</summary>
    Green,
}

/// <summary>A piece of ground with a drawn outline. Roads and pavements win from it unless it says otherwise (D13).</summary>
public sealed class Area
{
    public string Id { get; set; } = "";
    public AreaKind Kind { get; set; }
    /// <summary>The corners, [x, z], in either direction.</summary>
    public List<P2> Outline { get; set; } = [];
    /// <summary>Left out: paving for squares, asphalt for car parks, grass for lawns.</summary>
    public Surface? Surface { get; set; }
    /// <summary>Height above the road, where no kerb nearby decides it.</summary>
    public double Height { get; set; } = 0.15;
    /// <summary>Width of the kerb round a car park; 0 for none.</summary>
    public double Kerb { get; set; } = 0.15;
    /// <summary>Gaps up to this wide between the area and the streets beside it are closed, metres.</summary>
    public double Join { get; set; } = 1.5;
    /// <summary>The area covers roads that run across it, as paving does in a pedestrian zone.</summary>
    public bool OverRoads { get; set; }
    /// <summary>For parking beside a street: no kerb between it and the carriageway; kerb and pavement run round behind it.</summary>
    public bool OpenToRoad { get; set; }
    /// <summary>Paints parking bays in a car park.</summary>
    public bool Bays { get; set; }

    internal Surface Made => Surface ?? Kind switch { AreaKind.Square => Recipes.Surface.Paving, AreaKind.CarPark => Recipes.Surface.Asphalt, _ => Recipes.Surface.Grass };
}

/// <summary>A zebra crossing: stripes, lowered kerbs on both sides and an opening in the median.</summary>
public sealed class Crossing
{
    /// <summary>On or near the road, [x, z]. It is moved out of a junction, and two on one spot become one.</summary>
    public P2 At { get; set; }
    public double Width { get; set; } = 4;
    public bool Stripes { get; set; } = true;
}

/// <summary>A lowered kerb, for a gateway or a wheelchair.</summary>
public sealed class KerbDrop
{
    /// <summary>Near the kerb that is meant, [x, z].</summary>
    public P2 At { get; set; }
    public double Width { get; set; } = 4;
    /// <summary>What is left of the kerb's height, metres.</summary>
    public double Height { get; set; } = 0.02;
}

public enum Structure { Ground, Bridge, Tunnel }

/// <summary>The recipe's [0, 0] in a map projection: east = East + x, north = North - z.</summary>
public sealed class Place
{
    /// <summary>The projection as a PROJ string.</summary>
    public string Projection { get; set; } = "";
    public double East { get; set; }
    public double North { get; set; }
}

public enum NodeKind
{
    /// <summary>Worked out from the roads that meet here: end, bend, change of type or junction.</summary>
    Auto,
    Roundabout,
    /// <summary>The road is cut straight off here, because the map goes on in another piece.</summary>
    OpenEnd,
}

public sealed class Node
{
    public string Id { get; set; } = "";
    /// <summary>Where it is: [x, z] in metres, +X east, +Z south.</summary>
    public P2 At { get; set; }
    public NodeKind Kind { get; set; }
    /// <summary>Radius of the kerb corners at a junction, for roads that meet at a right angle. Sharper and flatter corners follow from it.</summary>
    public double CornerRadius { get; set; } = 6;
    public Roundabout? Roundabout { get; set; }
}

public sealed class Roundabout
{
    public double IslandRadius { get; set; } = 9;
    public double RingWidth { get; set; } = 7;
    /// <summary>Radius of the curves with which the roads open into the ring.</summary>
    public double FlareRadius { get; set; } = 12;
    public double OuterRadius => IslandRadius + RingWidth;
}

public enum CurveKind
{
    /// <summary>Straight lines with rounded bends.</summary>
    Straight,
    /// <summary>One smooth curve through all the points.</summary>
    Smooth,
}

public sealed class Road
{
    public string Id { get; set; } = "";
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    /// <summary>Id of a road type: one of the recipe's own or a built-in one (<see cref="RoadTypes"/>).</summary>
    public string Type { get; set; } = "urban_street";
    /// <summary>Points between the two nodes, [x, z].</summary>
    public List<P2> Via { get; set; } = [];
    public CurveKind Curve { get; set; }
    /// <summary>Radius of the bends of a straight-line road, in metres at the middle of the road; made smaller where there is no room.</summary>
    public double BendRadius { get; set; } = 15;
    /// <summary>On the ground, on a bridge or in a tunnel. Bridge roads that follow each other are one bridge.</summary>
    public Structure Structure { get; set; }
    /// <summary>
    /// A driveway: where it meets a street it makes no junction. The street's pavement runs on across it, with the kerb
    /// lowered. Only the type's width and surface count; it has no kerbs of its own.
    /// </summary>
    public bool Driveway { get; set; }
    /// <summary>How far a bridge rises above (or a tunnel goes below) the straight line between its ends, metres. Left out: 6.5.</summary>
    public double? Rise { get; set; }
    /// <summary>Which level a bridge is on, where bridges run one above the other. Only bridges of one level share a deck. Left out: 1.</summary>
    public int? Layer { get; set; }
}

/// <summary>
/// One tram track, drawn along its middle. On a carriageway only its rails show; everywhere else it has a bed of its own,
/// which wins from kerbs, pavements, islands and lawns (D19). Tracks whose ends lie on one point go on into each other.
/// </summary>
public sealed class Track
{
    public string Id { get; set; } = "";
    /// <summary>The line, [x, z], at least two points. Bends are rounded.</summary>
    public List<P2> Points { get; set; } = [];
    /// <summary>Distance between the rails' inner edges, metres.</summary>
    public double Gauge { get; set; } = 1.435;
    /// <summary>Width of the bed.</summary>
    public double Width { get; set; } = 3;
    /// <summary>What the bed is made of. Left out: gravel, and paving where the track crosses a square.</summary>
    public TrackBed? Bed { get; set; }
    /// <summary>On the ground or on a bridge. Where it runs beside a road's bridge, both share one deck.</summary>
    public Structure Structure { get; set; }
    /// <summary>As for roads.</summary>
    public double? Rise { get; set; }
    /// <summary>As for roads.</summary>
    public int? Layer { get; set; }
}

public enum TrackBed { Gravel, Paving, Grass }

/// <summary>A made-up ground: a height, a slope and waves.</summary>
public sealed class GroundShape
{
    public double Height { get; set; }
    /// <summary>Metres up per metre east and per metre south.</summary>
    public P2 Slope { get; set; }
    public double WaveHeight { get; set; }
    public double WaveLength { get; set; } = 120;

    public double At(double x, double z) =>
        Height + Slope.X * x + Slope.Z * z
        + (WaveHeight == 0 ? 0 : WaveHeight * Math.Sin(x * 2 * Math.PI / WaveLength) * Math.Cos(z * 2 * Math.PI / (WaveLength * 1.3)));
}
