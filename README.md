# Roadworks

Points, lines and road types in; **game-ready roads without gaps** out. Roads, bends, junctions of any shape, roundabouts,
kerbs, pavements, bike lanes, medians, squares, car parks, crossings, tram tracks, bridges and tunnels, drawn by hand in a small editor or
read from OpenStreetMap. A [Bad Ideas Works](https://github.com/badsadcode) library in C#, made for Baltic Drive and MIST, tied to neither.

![Central Warsaw](docs/pictures/warsaw_srodmiescie.png)

*Central Warsaw, 1661 roads, straight from the map. Map data © OpenStreetMap contributors.*

Other road tools make a surface per road and then try to fit them together. Roadworks first divides the ground on one
sheet of paper, so that every spot belongs to exactly one thing, and only then builds it. There is nothing to fit. One page
about the idea: [docs/CONCEPT.md](docs/CONCEPT.md).

**Status:** the library, the editor and the map import work. MIST tries it out in two parts of Warsaw: [docs/ROADMAP.md](docs/ROADMAP.md).

## The editor

```bash
dotnet run -c Release --project src/Roadworks.App
dotnet run -c Release --project src/Roadworks.App -- samples/small_town.recipe.json
```

![The editor](docs/pictures/editor.png)

Click to place points, Enter or right click to end a road. Start or end on a road and it makes a junction. Pick a junction and
turn it into a roundabout. File › Import OpenStreetMap data brings in a real place, File › Export for games writes the files below.

## The command line

Needs the .NET SDK (9 or 10) and the .NET 8 runtime.

```bash
dotnet build Roadworks.slnx -c Release
dotnet run -c Release --project src/Roadworks.Cli -- samples out/look
dotnet run -c Release --project src/Roadworks.Cli -- build samples/small_town.recipe.json --out out/town
dotnet run -c Release --project src/Roadworks.Cli -- picture samples/places/sadyba_streets.recipe.json out/sadyba.png
```

`build` writes [Noor Interchange](https://github.com/badsadcode/NoorEngine/blob/main/docs/interchange/NOOR_INTERCHANGE.md) files:
a GLB (surfaces by material and layer, collision), a coarser GLB for the distance, the recipe, the painted lines as data, a picture
and a manifest. `roadworks help` lists the rest. Recipes are plain JSON: [docs/RECIPE_FORMAT.md](docs/RECIPE_FORMAT.md). Real places:
[docs/OSM.md](docs/OSM.md).

In a game: reference `src/Roadworks.Core` and call `Roadbuilder.Build(recipe, options, (x, z) => height)`, with the heights of
bridge decks as a fourth argument if the game knows them.

## What it makes

![Squares, car parks, driveways, bridges, tunnels](docs/pictures/areas_and_structures.png)

The same spots in MIST today and from Roadworks: [docs/pictures/mist_and_roadworks.jpg](docs/pictures/mist_and_roadworks.jpg).
Beside NoorRoads: [docs/pictures/noorroads_and_roadworks.png](docs/pictures/noorroads_and_roadworks.png).

![Rondo Dmowskiego with its tram tracks](docs/pictures/rondo_dmowskiego.png)

*Rondo Dmowskiego: rails in the asphalt, a bed of their own across the island. Map data © OpenStreetMap contributors.*

## Numbers

Ryzen 9 5950X, nothing else running, 20 December 2026 (`roadworks bench`):

| Straight 100 m, flat | Surface | Kerb faces, outer skirt | Painted lines |
|---|---|---|---|
| Residential street | 10 | 32 | 0 |
| Urban street with bike lanes | 14 | 40 | 26 |
| Boulevard with median | 22 | 64 | 72 |
| Country road | 6 | 16 | 26 |

| Whole networks, junctions included | Triangles per 100 m | Distant version | Time to build |
|---|---|---|---|
| 104 roads, 8.2 km, flat / hills | 375 + 34 paint / 460 + 106 | 114 / 128 | 1.1 s |
| 338 roads, 27 km, flat / hills | 344 + 21 paint / 434 + 70 | 104 / 119 | 3.4 / 3.6 s |
| Real: round MIST's starting place, 208 roads, 5.4 km | 556 in all, with parking and crossings | | 1.0 s |
| Real: Warsaw Śródmieście, 1661 roads, 36 km | 764 in all, with 630 areas | | 11.7 s |

The times in this table are 0.3's; 0.4 takes about a third, but the table has not been measured anew.

| A city in pieces of 256 m (`roadworks pieces`; Śródmieście, 16 pieces, .NET 10) | 0.3.1 | 0.4 |
|---|---|---|
| Memory thrown away per piece | 1073 MB | 45 to 52 MB |
| One piece at a time, each | 0.66 s | 0.20 s |
| All 16, eight at once | 11.1 s | 0.9 s |
| Everything stopped meanwhile, eight at once | 8.7 s | 0.25 s |

NoorRoads takes about 1000 per 100 m for the surface alone. Longer straight streets cost nothing extra, except dashes.
Building is something for loading time or a background thread, not for a single frame.

## Is it really without gaps?

The tests make thousands of random networks, nastier than real ones, and check every triangle, close up and in the distant
version: none flipped, none thinner than 3 mm, no edge used wrongly, nothing covered twice, no crack, seams of bridges and
tunnels on the same points, the same recipe the same bytes. Real pieces of Warsaw are checked too. A failing seed is printed
and drawn. `roadworks torture <first seed> <count>` runs as many as you like.

Uses [NetTopologySuite](https://github.com/NetTopologySuite/NetTopologySuite) (BSD-3; `Geometry/Reused` follows its code, see the
[notice there](src/Roadworks.Core/Geometry/Reused/README.md)) and, for the editor,
[Avalonia](https://avaloniaui.net) (MIT). Why things are the way they are: [docs/DECISIONS.md](docs/DECISIONS.md).

## Licence

[MIT](LICENSE), © 2026 Bad Ideas Works. The real places in `samples/places` and the pictures of Warsaw are made from
OpenStreetMap data, © OpenStreetMap contributors, under the [ODbL](https://opendatacommons.org/licenses/odbl/); anything you make from
map data yourself needs that credit line too.
