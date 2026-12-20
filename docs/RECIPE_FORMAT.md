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
  ],
  "areas": [
    { "id": "square", "kind": "square", "outline": [[20, 12], [70, 12], [70, 50], [20, 50]] }
  ],
  "tracks": [
    { "id": "east", "points": [[0, 1.5], [160, 1.5]] },
    { "id": "west", "points": [[0, -1.5], [160, -1.5]], "gauge": 1.435, "width": 3, "bed": "grass" }
  ],
  "crossings": [ { "at": [40, 0] } ],
  "kerb_drops": [ { "at": [60, 6], "width": 4 } ]
}
```

- **Nodes.** `auto` (the default) works itself out: one road is a dead end, two go on into each other, three or more are a
  junction. `roundabout`. `open_end`: cut straight off, because the map goes on elsewhere.
- **Roads.** `via`: points on the way. `curve`: `straight` lines with rounded bends of `bend_radius` (15), or one `smooth` curve.
  `structure`: `ground`, `bridge` or `tunnel`, with `rise` (6.5) metres up or down at the middle. `driveway`: no junction where it meets
  a street; the pavement runs on across it. `layer`: the level of a bridge (1); only bridges of one level share a deck.
- **Tracks.** Tram tracks, one line each, in `points` (at least two). `gauge` (1.435) between the rails' inner edges, `width` (3) of the bed.
  `bed`: `gravel`, `paving` or `grass`; left out, it is gravel, and paving on squares. `structure`: `ground` or `bridge`; `rise` and `layer` as for roads.
  On carriageways only the rails show. Tracks that end on the same point go on into each other; where three end, it is a switch.
- **Areas.** `kind`: `square`, `car_park` or `green`. `surface`; `height` above the road (0.15) where no kerb decides it; `kerb` round a car
  park (0.15, or 0); `join`: gaps to the street up to this wide are closed (1.5); `over_roads`: covers roads instead of giving way;
  `open_to_road`: parking beside a street, without a kerb in front; `bays`: paints parking bays.
- **Crossings.** `at` a point on or near the road, `width` (4), `stripes` (true).
- **Kerb drops.** `at` a point near the kerb that is meant, `width` (4), `height` left (0.02).
- **place**: where on Earth it is, for recipes made from a map (docs/OSM.md).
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

## Materials
The name of a mesh part is what it is and what it is made of: `carriageway_asphalt`, `bike_lane_asphalt`, `shoulder_gravel`, `kerb`, `verge_grass`,
`pavement_paving`, `median_grass`, `median_concrete`, `island_grass`, `square_paving`, `car_park_asphalt`, `green_grass`, `track_gravel`, `track_paving`, `track_grass`, `parapet`,
`bridge_concrete`, `tunnel_concrete`; and laid on top of those, `marking_white` and `rail` (`MeshPart.Laid`). Distant versions have neither of the last two.

Texture coordinates are metres on the ground, [x, z], and along the wall and up for walls. **Except the upper side of `track_gravel`**: there they are metres to the
right of that track's middle (-1.5 to 1.5 for a 3 m bed) and metres along the track, so that a texture can draw sleepers. Where the bed fills a slit, or the
strip beside a road on a bridge, the first number goes further, up to about 4: let the texture go on as plain gravel beyond the sleepers. The
count along the track starts again at 0 at the end of a bridge and at a switch. `track_paving` and `track_grass` have ordinary coordinates.

## In code

```csharp
var recipe = RecipeFile.Load("my_street.recipe.json");
var near = Roadbuilder.Build(recipe, ground: (x, z) => terrain.HeightAt(x, z));
var far  = Roadbuilder.Build(recipe, BuildOptions.Distant, (x, z) => terrain.HeightAt(x, z));
foreach (var part in near.Meshes) { /* part.Layer, Material, Positions, Normals, Uv, Indices */ }
// a game that knows its bridges gives the height of their decks too; null where it does not
var known = Roadbuilder.Build(recipe, null, (x, z) => terrain.HeightAt(x, z), (x, z) => bridges.DeckAt(x, z));
// part.Layer is "ground", "bridge_1", "cutting_1_1", "tunnel_1_1": a view from above can hide the bridge over the player
foreach (var ring in near.Openings) { /* take the terrain away inside these outlines */ }
```
