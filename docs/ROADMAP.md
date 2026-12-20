# Roadworks: roadmap

The order was agreed with Tom (December 2026). Steps 1 to 6 are built in this repository; what remains is inside the games.

| Step | |
|---|---|
| 1. Roads, bends, junctions, roundabouts, pavements | built |
| 2. A small editor | built (`src/Roadworks.App`) |
| 3. Squares, car parks, crossings, lowered kerbs | built |
| 4. A real Warsaw neighbourhood | built, and in MIST as a test in two parts of Warsaw |
| 5. Bridges and tunnels | built |
| 6. Tram tracks, shared decks, deck heights from the game | built (0.3); MIST's own session puts it into the game |
| 7. Small pieces quickly and with little garbage | built (0.4), so that MIST can make all of Poland while it is played |
| Then: all of Poland | **in the games**, not here: see below |

## Putting it into the games
Their own sessions do this; nothing here touches them.
- Give Roadworks the **uncut** lines from the `.osm.pbf`, not the map file's pieces (`tools/cut_map.py`, `roadworks osm --baltic`).
- Pass the heights of the game's bridges as `deck`, if it knows them, also for the last 10 m of the roads that lead onto them: where the ground has
  a hole at a bridge's start, the road follows the deck (D21, D22). `roadworks seams` measures how well that went.
- Pass the game's terrain as the height function. It should be smooth along roads; Roadworks follows it to 3 cm.
- Take the terrain away at `openings`, and let the skirt hide the rest of the seam.
- Build in pieces of up to a few hundred roads, in the background or beforehand, several at once. MIST's way needs no cuts: give every square the
  whole roads that come within 60 m of it, and trim the triangles to the square. Neighbours fit, if `deck` is given for every bridge; what reaches farther than 60 m is listed in D24.
- Or cut: roads that leave a piece end in `open_end` nodes. **Pieces of a whole country need one more thing**: both pieces must cut a road at the same point *and direction*,
  so cut in the middle of a straight stretch, away from junctions.

## Known to be missing or rough
- **Two random networks still fail the checker**, both where a bridge or cutting begins right across another road's corner:
  4001799 and 10001645 (a point a few millimetres off on one seam). That is about one in five thousand made-up networks. No real
  place has shown it.
- **Crossings without a junction** (two ground roads that cross with no node) become one level junction with sharp corners.
- **No turn lanes, arrows, stop or give-way lines**, no traffic islands at roundabout mouths.
- **Tram tracks**: not in tunnels; rails have no groove and no switch blades; they can be loaded and kept in the editor but not drawn there yet;
  no platforms. Where a track on the map runs half on a kerb, a strip of kerb a few centimetres wide can be left over.
- **A pavement below that touches the corner of a road going onto a bridge** shares points with it, so a few of its triangles there
  are as steep as a wall (a metre or two across, beside the abutment).
- **Bridges one exactly above the other** (trams below, cars above) need `layer` and a deck height from the game, or both get the same height.
- No separate foot and cycle paths from the map.
- **Multipolygon areas** (squares or car parks with holes) are not read from the map.
- **Textures**: coordinates are metres on the ground, so a texture does not turn with the road (gravel track beds are the exception).
- **No lane graph** for traffic yet (NoorRoads has one worth taking over).
- Where a verge ends at a corner it is cut off square; where the road type changes inside a tight bend, the pavement's outer
  edge has a small jag.
- The editor rebuilds everything after each change: at once for a neighbourhood, seconds for a city centre.
- The Windows look of the editor's file dialogs has not been tried by a person yet; everything else in it is tested.
