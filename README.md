# Roadworks

Points, lines and road types in; **game-ready roads without gaps** out. Roads, bends, junctions of any shape, roundabouts,
kerbs, verges, pavements, bike lanes, medians and painted lines. A [Bad Ideas Works](https://github.com/badsadcode) library in
C#, made for Baltic Drive and MIST, tied to neither.

![NoorRoads and Roadworks, the same five places](docs/pictures/noorroads_and_roadworks.png)

Other road tools make a surface per road and then try to fit them together. Roadworks first divides the ground on one
sheet of paper, so that every spot belongs to exactly one thing, and only then builds it. There is nothing to fit. One page
about the idea: [docs/CONCEPT.md](docs/CONCEPT.md).

**Status: step 1 of 5.** Roads, junctions, roundabouts and pavements work. No editor, squares, car parks, crossings or
bridges yet: [docs/ROADMAP.md](docs/ROADMAP.md).

## Try it

Needs the .NET SDK (9 or 10) and the .NET 8 runtime.

```bash
dotnet build Roadworks.slnx -c Release
dotnet run -c Release --project src/Roadworks.Cli -- samples out/look
dotnet run -c Release --project src/Roadworks.Cli -- build samples/small_town.recipe.json --out out/town
dotnet run -c Release --project src/Roadworks.Cli -- picture samples/small_town.recipe.json out/town.png --wires
```

`build` writes [Noor Interchange](https://github.com/badsadcode/NoorEngine/blob/main/docs/interchange/NOOR_INTERCHANGE.md) files:
a GLB (surfaces by material, collision), a coarser GLB for the distance, the recipe, the painted lines as data, a picture
and a manifest. `roadworks help` lists the rest. Recipes are plain JSON: [docs/RECIPE_FORMAT.md](docs/RECIPE_FORMAT.md).

In a game: reference `src/Roadworks.Core` and call `Roadbuilder.Build(recipe, options, (x, z) => height)`.

![A small piece of town](docs/pictures/small_town.png)

## Numbers

Ryzen 9 5950X, nothing else running, 19 December 2026 (`roadworks bench`):

| Straight 100 m, flat | Surface | Kerb faces, outer skirt | Painted lines |
|---|---|---|---|
| Residential street | 10 | 32 | 0 |
| Urban street with bike lanes | 14 | 40 | 26 |
| Boulevard with median | 22 | 64 | 72 |
| Country road | 6 | 16 | 26 |

NoorRoads takes about 1000 per 100 m for the surface alone. Longer straight streets cost nothing extra, except dashes.

| Whole town, junctions included | Triangles per 100 m | Distant version | Time to build |
|---|---|---|---|
| 104 roads, 8.2 km, flat | 377 + 35 paint | 114 | 1.2 s |
| 104 roads, 8.2 km, hills | 462 + 111 paint | 127 | 1.3 s |
| 338 roads, 27 km, flat | 345 + 21 paint | 104 | 5.1 s |
| 338 roads, 27 km, hills | 435 + 73 paint | 119 | 5.2 s |

Building is something for loading time or a background thread, not for a single frame.

## Is it really without gaps?

The tests make thousands of random networks, nastier than real ones, and check every triangle: none flipped, none thinner than
3 mm, no edge used wrongly, nothing covered twice, no crack, the same recipe the same bytes. A failing seed is printed and
drawn. `roadworks torture <first seed> <count>` runs as many as you like.

Uses [NetTopologySuite](https://github.com/NetTopologySuite/NetTopologySuite) (BSD-3). Why things are the way they are:
[docs/DECISIONS.md](docs/DECISIONS.md).
