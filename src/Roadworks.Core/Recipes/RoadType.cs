namespace Roadworks.Recipes;

public enum Surface { Asphalt, Concrete, Cobble, Paving, Gravel, Dirt, Grass }

public enum CentreLine { None, Dashed, Solid, Double }

/// <summary>
/// What a road looks like cut across. The drawn line is the middle of the carriageway (everything between the kerbs);
/// "right" is the right-hand side going from the road's first node to its last.
/// </summary>
public sealed class RoadType
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public Surface Surface { get; set; } = Surface.Asphalt;
    public double LaneWidth { get; set; } = 3.5;
    /// <summary>Width of the strip between the two directions; 0 for none.</summary>
    public double Median { get; set; }
    public double MedianKerb { get; set; } = 0.15;
    public double MedianHeight { get; set; } = 0.15;
    public Surface MedianSurface { get; set; } = Surface.Grass;
    public RoadSide Right { get; set; } = new();
    /// <summary>Left out: the same as the right side.</summary>
    public RoadSide? Left { get; set; }
    public CentreLine CentreLine { get; set; } = CentreLine.Dashed;
    /// <summary>Dashed lines between lanes that go the same way.</summary>
    public bool LaneLines { get; set; } = true;

    /// <summary>Distance between the kerbs, or between the edges of a road without them.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public double Width => Half * 2;
    /// <summary>Half the distance between the kerbs.</summary>
    internal double Half => (Median + Inside(Right) + Inside(Left ?? Right)) / 2;
    private double Inside(RoadSide s) => s.Lanes * LaneWidth + s.BikeLane;
    internal RoadSide Side(bool right) => right ? Right : Left ?? Right;
    /// <summary>Where the two directions part, metres to the right of the drawn line (the middle of the median).</summary>
    internal double Divide => Inside(Left ?? Right) + Median / 2 - Half;
}

/// <summary>One side of a road, from the middle outwards: lanes, bike lane, then either a soft shoulder or a kerb, verge and pavement.</summary>
public sealed class RoadSide
{
    public int Lanes { get; set; } = 1;
    public double BikeLane { get; set; }
    /// <summary>Width of the strip beside a road without kerbs, level with it.</summary>
    public double Shoulder { get; set; }
    public Surface ShoulderSurface { get; set; } = Surface.Gravel;
    public double Kerb { get; set; }
    public double KerbHeight { get; set; } = 0.15;
    /// <summary>Grass between the kerb and the pavement.</summary>
    public double Verge { get; set; }
    public double Pavement { get; set; }
    public Surface PavementSurface { get; set; } = Surface.Paving;
    /// <summary>A solid line along the edge of the carriageway.</summary>
    public bool EdgeLine { get; set; }
}

/// <summary>The built-in road types, after NoorRoads' presets.</summary>
public static class RoadTypes
{
    public static IReadOnlyList<RoadType> All { get; } =
    [
        new() { Id = "dirt_road", Name = "Dirt road", Surface = Surface.Dirt, LaneWidth = 2.4, CentreLine = CentreLine.None,
            Right = new() { Shoulder = 0.6, ShoulderSurface = Surface.Grass } },
        new() { Id = "forest_track", Name = "Forest track", Surface = Surface.Dirt, LaneWidth = 3.2, CentreLine = CentreLine.None,
            Right = new() { Lanes = 1 }, Left = new() { Lanes = 0 } },
        new() { Id = "gravel_road", Name = "Gravel road", Surface = Surface.Gravel, LaneWidth = 2.75, CentreLine = CentreLine.None,
            Right = new() { Shoulder = 0.8, ShoulderSurface = Surface.Grass } },
        new() { Id = "rural_road", Name = "Country road", LaneWidth = 3.5, Right = new() { Shoulder = 1.5, EdgeLine = true } },
        new() { Id = "residential_street", Name = "Residential street", LaneWidth = 3, CentreLine = CentreLine.None,
            Right = new() { Kerb = 0.15, KerbHeight = 0.14, Pavement = 1.8 } },
        new() { Id = "urban_street", Name = "Urban street", LaneWidth = 3.5,
            Right = new() { BikeLane = 1.5, Kerb = 0.18, Pavement = 2.4 } },
        new() { Id = "green_street", Name = "Street with grass verges", LaneWidth = 3.25,
            Right = new() { Kerb = 0.15, Verge = 1.8, Pavement = 2 } },
        new() { Id = "one_sided_street", Name = "Street with a pavement on the right only", LaneWidth = 3,
            Right = new() { Kerb = 0.15, Pavement = 2 }, Left = new() { Kerb = 0.15, KerbHeight = 0.1 } },
        new() { Id = "one_way_street", Name = "One-way street", LaneWidth = 3.5, CentreLine = CentreLine.None,
            Right = new() { Lanes = 1, BikeLane = 1.5, Kerb = 0.15, Pavement = 2.5 },
            Left = new() { Lanes = 0, Kerb = 0.15, Pavement = 1.6 } },
        new() { Id = "boulevard", Name = "Boulevard", LaneWidth = 3.5, Median = 2.8, MedianKerb = 0.2,
            Right = new() { Lanes = 2, BikeLane = 1.6, Kerb = 0.2, KerbHeight = 0.16, Pavement = 3 } },
        new() { Id = "highway", Name = "Highway", LaneWidth = 3.75, Median = 1.8, MedianSurface = Surface.Concrete,
            Right = new() { Lanes = 3, Shoulder = 2.5, ShoulderSurface = Surface.Asphalt, EdgeLine = true } },
        new() { Id = "industrial_road", Name = "Industrial road", LaneWidth = 3.75, CentreLine = CentreLine.Double,
            Right = new() { Lanes = 2, Kerb = 0.22, KerbHeight = 0.18, Pavement = 1.8 } },
        new() { Id = "cobbled_street", Name = "Cobbled street", Surface = Surface.Cobble, LaneWidth = 2.75, CentreLine = CentreLine.None,
            Right = new() { Kerb = 0.2, KerbHeight = 0.1, Pavement = 1.6 } },
        new() { Id = "footpath", Name = "Footpath", Surface = Surface.Paving, LaneWidth = 1.4, CentreLine = CentreLine.None },
    ];
}
