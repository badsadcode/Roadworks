# Roadworks: roadmap

The order was agreed with Tom (December 2026).

## Step 1: roads, bends, junctions, roundabouts, pavements (built)
Recipe, plan, meshes, markings, files, command line, random tests. Known to be missing or rough:
- **Crossings without a junction** (two roads that cross with no node) become one level junction with sharp corners. Bridges come in step 5.
- **Roundabouts** have no splitter islands at their mouths and no lane lines in the ring.
- **Turn lanes, arrows, stop lines, give-way lines** are not there; only lines along the road.
- **Textures across junctions**: texture coordinates are metres on the ground, so a texture does not turn with the road.
- **No lane graph** for traffic yet (NoorRoads has one worth taking over).
- Where a verge ends at a corner it is cut off square. Where the road type changes inside a tight bend, the pavement's outer edge has a small jag (both seen in `docs/pictures/small_town.png`).
- **Speed**: 338 roads take 5 s, mostly growing and shrinking whole-network outlines; time rises a little faster than size. Building in pieces would fix both.

## Step 2: a small editor
Place points, pull them, pick road types, see the result at once. Needs: rebuilding only what changed (today a change
rebuilds everything, fine for a neighbourhood), and undo, for which recipes are small enough to keep whole.

## Step 3: squares, car parks, crossings, lowered kerbs
- Areas are claims like any other (`Planning/Planner.cs`): they get a rank and share their edges with the road.
- A crossing is a place on a road; it lowers the kerb's height there (D9), keeps the median open and paints the stripes.
- Real data has crossings mapped twice and roads running over paved squares: decide per area whether the road or the square wins.

## Step 4: one Warsaw neighbourhood in MIST
Compare with the twelve "before" pictures (`docs/reference/places_wide.png`, `places_close.png`). The games' map file holds
roads already cut at junctions; Roadworks wants the uncut lines from OpenStreetMap (importer:
`BalticDrive/tools/osm_import`). Missing widths need sensible guesses per road class.

## Step 5: bridges and tunnels, then all of Poland
Roads on different levels are separate plans that share their end points. Poland is built in pieces: `open_end` nodes are
where pieces meet, and both pieces must get the same points there.
