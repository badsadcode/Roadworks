# Roadworks: the idea

Tom, December 2026: *"They're segments.. they don't join nicely.. there are gaps between them.. We need something like
Tecton .. but for roads.. Roadworks i would call it.. It would allow to make roads, crossroads, roundabouts, bridges
with points.. pavement included.. it would need to connect nicely to plazas, parkinglots etc"*

## What went wrong before

In Baltic Drive, MIST and NoorRoads every road makes its own strip of ground and every junction its own patch. Then the
code tries to make the patches fit. It works for simple crossings and fails for the rest: forks, roundabouts, changes of
width, squares. Each failure needs its own repair, and every repair has its own gaps.

## What Roadworks does instead

**It divides the ground before it builds anything.** Think of a big sheet of paper with a millimetre grid:

1. **Claims.** Every road says which ground it would like: carriageway here, kerb there, pavement behind it. Claims may
   overlap as much as they want.
2. **One drawing.** The outlines of all claims go on the same sheet. Where lines cross there is a point. Points closer
   than 2 cm become one point; a point that close to a line becomes part of the line.
3. **One set of triangles** over the whole drawing. A triangulation covers every spot exactly once. That is not
   something we check for or repair, it is what a triangulation is.
4. **Owners.** Every triangle gets one owner: of all claims on it, the one with the highest rank wins (an island beats the
   carriageway, the carriageway beats the kerb, the kerb beats the pavement).
5. **Rubbing out.** Lines with the same owner on both sides go, and so do points a line can do without. Both neighbours
   see every change, because there is only one line between them.
6. **Height.** Only now do points get a height, and kerbs become steps: a wall between two points that already exist.

So there are no gaps between parts, because there are no parts that were made separately. A square or a car park is one more
claim in the list, and shares its edges with the road in the same way.

A bridge cannot be on the same sheet as the road under it, so it gets its own. Where the two sheets meet, both start from the
same points.

## Why it looks like a road

- The **carriageway of the whole network is one shape.** Corners are rounded by rolling a disc along its edge, which works
  for five roads, a hair-thin fork or two junctions ten metres apart without knowing which of them it is looking at.
- **Kerb, verge and pavement are laid along the edge** of that shape, not along the roads. The edge knows which road it
  belongs to; on a corner the strips of one road run over into those of the next.
- **Roads that simply meet are one road.** Where two roads join end to end, the line goes on, so the pavement, median
  and lane lines go on as well.

## What it is not

Not a terrain tool and not a game. The library gets a recipe and a height function and gives back triangles, lines and data.
The command line, the editor and the OpenStreetMap import only make recipes.
