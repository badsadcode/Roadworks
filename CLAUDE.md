# Roadworks, for whoever works on it next

A C# library: points, lines and road types in; game-ready roads without gaps out. Read `docs/CONCEPT.md` first (one page),
then `docs/DECISIONS.md`. What comes next is in `docs/ROADMAP.md`. Tom decides; write to Tom in plain words.

## The one rule
**Nothing may make a surface of its own.** Every new thing (square, car park, crossing) is a *claim* in
`Planning/Planner.cs` that goes through `Planning/Divider.cs` with all others. If you find yourself fitting two meshes
together, stop: that is the mistake this project exists to undo.

## Where things are
| | |
|---|---|
| `src/Roadworks.Core/Recipes` | the recipe, road types, reading, checking |
| `.../Geometry` | points, exact arithmetic, the triangulation; `Shapes.cs` is the only file that knows NetTopologySuite |
| `.../Planning` | `ChainBuilder` (roads joined, curves) → `Structures` (bridges and tunnels onto sheets of their own; seams) → `Approach` (the ground's roads come to a known deck) → `Carriageway` (one shape) → `Rim` (what lies beside the edge) → `Tracks` (tram beds) → `Planner` (claims, heights) → `Divider` + `Arrangement` + `Outlines` (one drawing, one owner per triangle) |
| `.../Meshing` | 3D surface, kerb faces, painted lines, rails |
| `.../Export` | GLB, manifest, pictures |
| `ResultCheck.cs` | finds faults in a finished network, without trusting how it was made |
| `.../Osm` | recipes from OpenStreetMap; all guesses are in one file |
| `src/Roadworks.Editing` | the editor's document: every operation, undo. No windows |
| `src/Roadworks.App` | the editor's window (Avalonia) |
| `src/Roadworks.Cli` | the command, samples, random networks, benchmark |

## Habits
- Build and test: `dotnet build Roadworks.slnx -c Release`, `dotnet test Roadworks.slnx -c Release` (about 15 minutes; `ROADWORKS_SEEDS=200` for a quick look).
- After any change in `Planning` or `Geometry`: run the tests, and **look** at `roadworks samples out/look`. Clean is not the same as right.
- A failing seed is a bug in the planning, not in the test. Seeds from 10,000,000 on have tram tracks and deck heights as well. Do not loosen a limit to make it pass. Recipe and picture are in `out/torture`.
- `roadworks check samples/places/most_poniatowskiego.recipe.json` is a good second opinion: real maps are odd in ways dice are not.
- Window tests must report that they reached their end; and they use a headless screen, never the real one.
- Same recipe, same bytes: no clocks, no `Random`, no results that depend on the order of threads or dictionaries.
- Seen from above, +X is right and +Z is down. Rings and plan triangles turn right; a road's right side is `direction.Right`.
- Never change `BalticDrive`, `Mgla`, `Tecton` or `E:\AntiGrav` from here. `docs/reference/places_before` stays out of git.
- Exporters follow [Noor Interchange](https://github.com/badsadcode/NoorEngine/blob/main/docs/interchange/NOOR_INTERCHANGE.md); propose changes there, never drift.
- Decisions go into `docs/DECISIONS.md` with their reason.
