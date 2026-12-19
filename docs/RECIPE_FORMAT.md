# The recipe

JSON, `snake_case`, metres. Points are `[x, z]`: +X east, +Z south. Comments and trailing commas are allowed when reading.
Anything left out has the value shown; a misspelt name is an error.

```json
{
  "format": "roadworks-recipe",
  "version": 1,
  "name": "my_street",
  "seed": 0,
  "license": "ODbL-1.0",
  "attribution": "© OpenStreetMap contributors",
  "ground": { "height": 0, "slope": [0.02, 0], "wave_height": 2, "wave_length": 120 },
  "types": [],
  "nodes": [
    { "id": "a", "at": [0, 0], "kind": "open_end" },
    { "id": "b", "at": [80, 0], "corner_radius": 6 },
    { "id": "c", "at": [160, 10], "kind": "roundabout",
      "roundabout": { "island_radius": 9, "ring_width": 7, "flare_radius": 12 } }
  ],
  "roads": [
    { "id": "r1", "from": "a", "to": "b", "type": "urban_street" },
    { "id": "r2", "from": "b", "to": "c", "type": "boulevard", "via": [[120, 15]], "curve": "smooth" }
  ]
}
```

- **Nodes.** `auto` (the default) works itself out: one road is a dead end, two go on into each other, three or more are a
  junction. `roundabout`. `open_end`: cut straight off, because the map goes on elsewhere.
- **Roads.** `via`: points on the way. `curve`: `straight` lines with rounded bends of `bend_radius` (15), or one `smooth` curve.
- **ground** is for tools and tests; a game passes its own height function.

## Road types

`roadworks types` lists the built-in ones. Your own go in `types`:

```json
{
  "id": "my_type", "surface": "asphalt", "lane_width": 3.5,
  "median": 2.8, "median_kerb": 0.15, "median_height": 0.15, "median_surface": "grass",
  "centre_line": "dashed", "lane_lines": true,
  "right": { "lanes": 2, "bike_lane": 1.5, "kerb": 0.18, "kerb_height": 0.15, "verge": 1.5, "pavement": 2.5, "pavement_surface": "paving" },
  "left": { "lanes": 1, "shoulder": 1.5, "shoulder_surface": "gravel", "edge_line": true }
}
```

From the middle outwards: lanes, bike lane, then either a soft `shoulder` or `kerb`, `verge` and `pavement`. Without `left`, both
sides are alike. `right` is the right-hand side going from the road's first node to its last. The drawn line is the middle
of the carriageway. Surfaces: `asphalt`, `concrete`, `cobble`, `paving`, `gravel`, `dirt`, `grass`. Centre lines: `none`, `dashed`, `solid`, `double`.

## In code

```csharp
var recipe = RecipeFile.Load("my_street.recipe.json");
var near = Roadbuilder.Build(recipe, ground: (x, z) => terrain.HeightAt(x, z));
var far  = Roadbuilder.Build(recipe, BuildOptions.Distant, (x, z) => terrain.HeightAt(x, z));
foreach (var part in near.Meshes) { /* part.Material, Positions, Normals, Uv, Indices */ }
```
