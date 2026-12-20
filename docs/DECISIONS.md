# Roadworks: decisions

Newest last. Each one says what was decided and why. If code and this file disagree, one of them is a bug.

## D1: A library for .NET 8, no engine, no Windows
`Roadworks.Core` targets `net8.0` like Tecton's generator library: the games (Godot 4.8, .NET 10) can reference it, and it
runs anywhere. The command line is a thin program on top. The games will use a fixed version.

## D2: The recipe is strict, readable JSON
Nodes, roads, road types; documented in [RECIPE_FORMAT.md](RECIPE_FORMAT.md). Versioned. A misspelt field is an error, not
ignored (Tecton T3). A road's drawn line is the **middle of its carriageway**,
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
  4 cm line sent it back and forth for ever (found by the first samples). Cut in several places at once, *every* piece must
  be shorter (seed 233).
- After the first round only new lines are checked for crossings. A line counts as checked only if it was not cut: a piece
  of one line can equal another that just was (found by the Poniatowski bridge).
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
- Since 0.4 its steps are done by our own code, with the library as judge and as fallback (D23).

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

## D13: Areas are claims too, and give way to the streets
Squares, car parks and lawns are drawn outlines. In the ranking they come after carriageways and kerbs, so sloppy drawing
(and maps are sloppy) never damages a street. A square takes the place of verges and pavements on it; a lawn and a car
park give way to them as well. `over_roads` turns it round for pedestrian zones. Gaps up to `join` (1.5 m) between an area
and the streets beside it are closed, because nobody draws to the centimetre.
A road that *ends inside* a car park opens into it: there the car park replaces that road's kerb and pavement.
`open_to_road` is for parking beside a street: no kerb in front, kerb and pavement run round behind.

## D14: Driveways are not junctions
On Polish streets the pavement runs on across a driveway, with the kerb lowered. As junctions, the 546 driveways of central
Warsaw would have chopped every pavement to pieces. So a `driveway` ranks below the streets and their pavements, has no
kerbs of its own, and lowers each kerb it crosses to 3 cm.
Crossings lower both kerbs to 2 cm over their width, coming back up over a metre; the median opens for them. A crossing
mapped on a junction moves to the nearest free stretch, and two on one spot become one.

## D15: A bridge or a tunnel is a sheet of its own
A flat plan cannot hold two roads above each other. So the network is cut where a road leaves the ground, and each bridge,
cutting and covered tunnel gets its own sheet, its own meshes and a name (`bridge_1`), by which a game seen from above can
hide it. What makes the pieces fit:
- **Both sides of a cut are planned from the same line**, and the points of the road's cross section there are laid on both
  sheets before anything else. First points never move (D3). What other roads add near the cut is matched afterwards, point
  for point; a point only one side has is put into the other side's edge, merged into its neighbour, or the notch beside it
  filled, and the seam is gone over until nothing is left. `PlanRepair` then thickens triangles that got thin, by swapping
  diagonals inside one owner's ground, moving unshared points a few millimetres, or adding a point on the surface that is there.
- The first attempt matched everything afterwards and produced flipped triangles: exactly the "repair later" this project
  is against. Random networks with bridges everywhere found it.
- **Height**: the straight line between the ground at the ends plus a `rise` (6.5 m unless given) that grows smoothly to the
  middle. At a junction with ground roads the first metres stay on the ground. A bridge shorter than 12 m after that stays
  on the ground, with a remark.
- **Tunnels** start as open cuttings with retaining walls and get their ceiling, 5 m up, once they are 5.8 m deep. `openings` in
  the manifest says where a game must take its terrain away.
- Piers stand every 24 m where the deck is high enough, and step aside for roads below.

## D16: What OpenStreetMap does not say is guessed, in one place
`Osm/OsmImport.cs`, explained in [OSM.md](OSM.md). It works from whole lines, not from the games' map file, where roads are
already cut at junctions. Foot and cycle paths of their own are left out: each would make a junction with the street it
crosses. Sidewalks mapped separately are read as "this street has a pavement".

## D17: The editor is a thin window on a tested document
`Roadworks.Editing` holds the recipe, undo and every operation, and knows no window; `Roadworks.App` (Avalonia, like Tecton)
shows it. Undo keeps whole recipes as text: they are small, and going back is then exact by construction. Building runs in
the background and always catches up with the latest change. The window is tested with real mouse and key events on a
screen that does not exist, so tests never disturb whoever is using the computer. (The first version of that test passed
without finishing, because nobody waited for it. It now has to say that it got to the end.)

## D18: Big networks are worked on in tiles
Growing, shrinking and uniting whole-town outlines was most of the time. Those steps now look at 120 to 150 m tiles, several at
once; a tile sees everything that reaches into it, so there are no seams, and the order of the results is fixed. Layers are
planned side by side too. With kerbs on, `deviation` stops at 10 cm: a 15 cm strip cannot survive a 20 cm error.

## D19: Tram tracks are chains with a claim that wins from everything not driven on (Tom: "trams and bridges", 20 Dec 2026)
A track is one line in a list of its own (`tracks`), because tracks and roads cross without making junctions with each other.
Inside, it becomes a chain like a road, so bends, cuts and bridges came for nothing. What is new:
- **The bed has a rule instead of a rank.** On carriageways, bike lanes, driveways and car parks only the rails show;
  everywhere else the bed wins. No place in a list says that (islands lie above the carriageway, pavements below it), so the
  divider asks: is what would be here driven on? If not, it is bed. Nothing is cut out of anything, so nothing can fit badly.
- **Beds lie at road height, and raised ground comes down to them**: every point a bed touches has a lift of 0. A metre to the side
  extra points give kerbs and lawns their full height back, or a long straight kerb would sink over its whole length.
  There is therefore no step beside or across the rails, and the rails follow the ground's own line.
- **Every bit of bed knows its track.** Texture coordinates of gravel count from the track's middle, so a triangle may not
  belong to two tracks. Tracks whose beds touch get different numbers, and different numbers are different ground.
- Slits between beds up to 1.5 m become bed. On a square the bed is paved over its whole width, decided by the track's middle: deciding
  spot by spot would have made stripes along a square's edge.
- Rails are strips laid on the surface, like painted lines, 6 mm up and 7 cm wide. They have no groove and no height of their own.
- The limit of 41 kinds of claim on one sheet is now 82.

## D20: Bridges side by side are one bridge
Maps draw most Poniatowskiego as two roads and two tracks with no point in common, which gave four decks with four pairs of
parapets. Bridges of one `layer` that run alongside with at most 2.2 m between what lies beside them now share a sheet. The deck
between them goes from the middle of one to the middle of the next, under everything else; it becomes part of the track's bed, or
pavement, or a concrete strip between two kerbs. Parapets rank below it, so they are left only outside.
Maps also begin such bridges a few metres apart. Within 15 m of each other they are cut along one line, the widest road's, at a slant
where needed. A track beside a road stands on the road's piers. Piers keep off every road and track that is not in a tunnel.

## D21: A game may say how high its decks are
`Build(..., deck)` asks for the height along the middle of every bridge road and track, once a metre. What is known is followed and no `rise` is added.
What happens where deck and ground meet is in D22. Places the game does not
know are bridged in a straight line; a road it knows nothing about follows a neighbour on the same deck, and a bridge nobody knows gets
the old profile. Where only the map ends, a bridge of known height stays up instead of coming down to the ground.

## D22: At a seam a known deck decides, and the ground's roads come to it (0.3.1)
Version 0.3 brought the deck to the ground at each cut. In MIST that crumpled most Poniatowskiego: a game's ground drops 7 m to the
road below within two metres of a bridge's start, along a line of its own, and the deck followed it down. Now, where the deck
is known at a seam, it keeps its height, and `Planning/Approach.cs` gives the roads *on the ground* their height near it:
- **A road follows the known deck across a hole** to where deck and ground meet again (at one place in Warsaw 35 m on), and then fades into the
  ground over 12 m or more, at 4 cm a metre. Broken ground means: over a metre below the deck after a sudden drop, or steeper than any road. A
  road that merely runs downhill beside its bridge is left alone.
- **Only roads and tracks that go onto a bridge**, found by walking from the seam through junctions. A spot belongs to the road whose strip it lies in;
  a road underneath keeps its own ground. Across, the road is level at the seam and takes on the ground's own slope again farther on.
- **Near a junction the bridge begins earlier** when the ground there is already gone (at half the usual distance at the nearest), because what runs
  below may run under that very stretch.
- The deck's height is the mean over 3 m around: games keep it in a grid, and where two bridges meet there are small jumps.
- Where the deck is not known at a seam, or no `deck` is given, nothing has changed, to the byte.

`roadworks seams <recipe> <heights>` measures it from the finished surface, with a game's real heights: the steepest metre and the step at every
seam, on the middle and both edges. With MIST's: from 482 % and 8 cm before to nothing over 12 % that is not in the data itself, and 4 mm.

## D23: Memory is used again instead of thrown away (0.4)
A game that builds all of Poland live makes a piece of 256 m whenever somebody walks on. One piece threw away 1070 MB, and the whole game
stops while that is cleared up; several pieces at once were no quicker than one after the other. Measured, not guessed: 850 MB
were NetTopologySuite's little objects for points and edges, 74 the sheet of outlines, 42 the search for the nearest kerb. Now:
- **`Geometry/Reused` does the library's sums itself**, in its steps, its order and its arithmetic, on arrays that are kept. The
  results are the same to the last bit, so nothing that was tested before had to be judged anew. Another, simpler method would have
  been shorter, and every road in every game would have moved a little. Where our version meets something odd it asks the library.
- About 360 times a piece the library's first method fails by a rounding error, throws an exception and starts again with a sturdier one. Ours
  does the same without the exceptions.
- Sheets, triangulations and workshops are lent out and given back (`Pool`). A few large ones, and many that stay small; the one given back last goes out first. What
  is kept came to 235 MB after 16 pieces at once; `Roadbuilder.ForgetMemory()` lets go of it.
- Search grids answer without making lists.
- **Not done:** leaving out meshes outside a wanted rectangle. Meshes are 16 of the 200 ms, so it would gain little for one more way to be wrong.

`roadworks pieces <map>` measures it, `GarbageTests` holds the limit, `ReusedTests` compares with the library, and `roadworks prints` gives a fingerprint of
everything that comes out, to compare two versions of the program.

## D24: A ramp to a bridge ends after 40 m, so that pieces fit together (0.4)
MIST builds every square of 256 m on its own, with the whole roads that come within 60 m. At Rondo Mogilskie in Krakow a street had a step of 3 m
between two squares: one knew a bridge 110 m away and was still on its way up to it, the other did not. The ramp was as long as 4 cm a metre made it,
112 m for 3 m. Now it is at most 40 m (`Approach.LongestRamp`), on the ground and on the deck, however steep that gets; it only matters where a map's heights
disagree by more than a metre. A hole that is followed and the ramp behind it stay within 55 m together, if the ramp keeps its 12 m.

**What still reaches farther than 60 m**, found by comparing whole maps with their squares:
- **A bridge or tunnel whose height is not given** (`deck`): its height comes from the ends of everything it hangs together with. At the viaduct of most
  Poniatowskiego squares differ from the whole by up to 4.35 m. So: pass `deck`, all along the bridge. A gap in `deck` is bridged in a straight line from the nearest known places, however far.
  Tunnels take no `deck`, so for them there is no way round it yet.
- **A hole longer than 48 m** at a bridge's start: the road follows the known deck as far as the hole goes, and 12 m more.
- **Piers** stand at even distances over the whole bridge; layers are numbered (`bridge_2`) over the whole piece.
- **Dashes** are centred on their stretch of road, so their rhythm can jump where the far end of that road has a junction one square does not know.
- **`track_gravel`'s second coordinate** counts from the track's first point, so sleepers can jump at a border.
