# Roadworks: decisions

Newest last. Each one says what was decided and why. If code and this file disagree, one of them is a bug.

## D1: A library for .NET 8, no engine, no Windows
`Roadworks.Core` targets `net8.0` like Tecton's generator library: the games (Godot 4.8, .NET 10) can reference it, and it
runs anywhere. The command line is a thin program on top. The games will use a fixed version.

## D2: The recipe is strict, readable JSON
Nodes, roads, road types; documented in [RECIPE_FORMAT.md](RECIPE_FORMAT.md). Versioned. A misspelt field is an error, not
ignored (Tecton T3). Names for what comes later (`areas`, `crossings`, `kerb_drops`, `bridges`, `tunnels`) are refused with
"planned but not built yet" rather than silently dropped. A road's drawn line is the **middle of its carriageway**,
because that is what OpenStreetMap lines are; left and right sides are described separately.

## D3: One drawing in whole millimetres, triangulated once
The heart of it, explained in [CONCEPT.md](CONCEPT.md). Details that matter:
- Whole numbers, so "is this point left of that line" has an exact answer. Network up to 100 km from its origin; whole
  Poland will be built in pieces.
- The triangulation and the clean-up of the drawing are our own (about 500 lines). Ready-made C# triangulators were not
  a fit: Triangle.NET goes back to code whose licence forbids commercial use, and what we need most (lines that remember
  whose they are, one shared set of points) is exactly what general libraries do not offer.
- Each line carries a number that says which claims begin and end there. When two lines fall together the numbers add up.
  Who owns a triangle follows from the lines crossed on the way to it; nothing is measured, so nothing can be misjudged.
- A line is only cut when both pieces are shorter than it was. Without that rule, two points on the two sides of a
  4 cm line sent it back and forth for ever (found by the first samples).
- In a strip that narrows to almost nothing, the points at hand can leave no choice but a splinter. Then the line opposite
  gets one more point (seed 10235). And simplifying a line may not make a needle, two lines leaving one point at under two
  degrees (seed 504560).

## D4: NetTopologySuite prepares the shapes; Clipper2 was tried and dropped
Uniting and growing shapes is a library's job. Both candidates were built in and compared:
- **Clipper2** (Boost licence) is two to three times faster. But its author retired in October 2026 and handed over the
  C++ version only: the C# version has no maintainer. And in our very first set of samples it returned *nothing* for a
  19 m2 corner fill of an ordinary five-road junction (growing a shape by -4 mm when some rounding dust lay beside it),
  without an error. NetTopologySuite got the same corner right.
- **NetTopologySuite** (BSD-3 licence, maintained: commits this month, no known security warnings) is used in
  `Geometry/Shapes.cs` only, so it can be swapped in one file.
- Once in 5000 networks it gave up with an error (seed 2002821); `Shapes.cs` then tries again on rounded coordinates.

The promise of no gaps does not depend on it. If a library returned nonsense, the plan would be nonsense without holes.

## D5: Roads that meet end to end become one chain
OpenStreetMap cuts roads into many ways. Wherever only two roads meet, Roadworks joins them again, across changes of type.
Widths change over a ramp (5 m of length per metre of width at each side); a strip that the other road does not have ends.

## D6: The carriageway is one shape, corners come from a rolling disc
For each pair of neighbouring roads at a node, the corner is filled with what a disc of the corner's radius cannot reach.
The radius is the node's `corner_radius` for right angles, smaller for sharp forks (or the fork would be one big field of
asphalt) and larger for flat ones (or the corner would be a kink). Roundabouts are the ring plus the same disc trick at
every mouth. Last, slits narrower than 1.5 m between carriageways are closed: no kerb and pavement would fit.

## D7: Strips follow the edge, not the road
Shoulder, kerb, verge and pavement lie along the edge of the finished carriageway, counted outwards. On a corner: what
both roads have runs over from one width to the other; a kerb or pavement only one of them has goes round the corner and
ends there, rounded off beside the kerb. A soft shoulder and a kerb on the same side are refused: they contradict each other.

## D8: Medians and bike lanes only where the road is free
Both edges of a road must be edges of the carriageway for there to be a median: between junctions, in other words, but
also right where a second road cuts in without a junction. Medians end in round noses; bike lanes narrow to a point over
three times their width, and run on undisturbed on the side where no road joins.

## D9: Two heights per point, walls in between
A point can be used on the road and on the raised ground; a wall joins the two wherever they differ. The kerb's height is
a property of the point, taken from the nearest kerb, so different kerb heights blend and lowered kerbs (step 3) need
nothing new. The outer edge gets a skirt 30 cm down, so that terrain that is slightly off shows no slit; it can be turned off.
Extra points for hills are put where the ground strays more than 3 cm from the flat triangle, not at fixed distances.

## D10: Painted lines are data and a thin mesh cut to the road's own triangles
So they can never sink into a slope or float. They stop at junctions for the same reason medians do (D8). Dashes are
separate pieces, 2 triangles each; a game that wants fewer can draw the lines itself from `<name>.markings.json`.

## D11: Files follow Noor Interchange v0.4, under the name "Roadworks" (Tom, 19 Dec 2026)
GLB with collision, one distant GLB, recipe, picture, manifest; checked with Khronos' validator (no errors, no warnings)
and against the manifest's schema, with one known exception: manifests say `"tool": "Roadworks"`, Tom's name for it, while
the schema in NoorEngine only accepts tool names beginning with `Noor` or `Bad`. Tom said to leave NoorEngine alone for
now, so anything that checks manifests strictly against that schema will refuse ours until the name is allowed there
(`generator.tool` in `noor.asset.schema.json`). Determinism is declared as `same_platform`: the same recipe gives the
same bytes on the same kind of computer; other processors may round a sine differently.

## D12: The test that counts is random
Samples show what we thought of. `roadworks torture` and the test suite make up networks nastier than real ones (forks of
one degree, links shorter than the road is wide, roads crossing without a junction, roundabouts on top of each other) and
check the triangles without trusting how they were made, partly with another library. Planted faults prove the checker
itself works. A "splinter" is a triangle less than 3 mm thin.
