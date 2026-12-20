# Roads from OpenStreetMap

```bash
# cut a piece out of a big file (needs Python with pyosmium): south,west,north,east
python tools/cut_map.py mazowieckie.osm.pbf out/osm centre=52.2180,21.0060,52.2325,21.0280
# or save an Overpass answer ("out body; >; out skel qt;" in JSON) and use that

roadworks osm out/osm/centre.osm.json centre.recipe.json
roadworks osm out/osm/centre.osm.json centre.recipe.json --baltic --centre 52.2300,21.0117
```

The editor does the same under File, Import OpenStreetMap data. `--baltic` uses Baltic Drive's and MIST's projection; the
recipe's `place` says where its [0, 0] lies: east = `east` + x, north = `north` - z. Without it, the projection is true to scale around
the piece. The recipe carries the credit line *© OpenStreetMap contributors*, which must reach the game's credits.

## What is read, and what is guessed

| | From the map | Guessed when missing |
|---|---|---|
| Lanes | `lanes`, `lanes:forward`, `oneway` | by class: one way 1 (main roads 2), both ways 2 (primary 4), service roads 1 |
| Width | `width`, `width:carriageway` | lane widths by class, 2.75 to 3.75 m |
| Pavements | `sidewalk` in all its forms; `separate` counts as yes | yes in towns, 3 m on main roads, 2 m on others; none on service roads |
| Divided roads | a one-way road of the same class running the other way within 35 m on the left | no pavement on the side between them |
| Surface | `surface` | asphalt; paving for pedestrian streets, dirt for tracks |
| Country roads | speed limit 70 and more, `rural` tags | soft shoulder and edge line instead of kerb and pavement |
| Bike lanes | `cycleway` = `lane` | none |
| Roundabouts | a ring of 5 to 45 m radius that is round and has no road through its middle | other rings stay ordinary roads |
| Parking | `amenity=parking`; `street_side`, `lane` and `on_kerb` open to the street | bays are painted from 250 m2 |
| Squares | `place=square`, pedestrian areas | paving |
| Crossings | `highway=crossing` on a kept road | striped unless `unmarked` |
| Tram tracks | `railway=tram`, with `gauge` and `surface`; `bridge` and `layer`. Not in tunnels or below ground | 3 m wide, gravel, paving on squares |
| Bridges, tunnels | `bridge`, `tunnel=yes` | 6.5 m up or down at the middle. Passages through buildings stay on the ground |

Left out: footways, cycleways, paths, steps, private service roads closed to everyone, and anything below ground without a tunnel.
Roads shorter than a metre are taken for slips of the hand and closed up.

## How it held up
Central Warsaw (Śródmieście, 1661 roads, 36 km, 630 areas, 429 crossings) and the surroundings of MIST's other Mazovian places build
with no fault found by the checker. Three of them are part of the tests (`samples/places`).
