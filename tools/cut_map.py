"""Cuts small areas out of a big OpenStreetMap file, with whole untouched lines, for `roadworks osm`.

    python tools/cut_map.py region.osm.pbf out_folder name=south,west,north,east ...

Writes out_folder/<name>.osm.json in the same form as the Overpass service (so a download from there works as well).
Needs pyosmium. Data: (c) OpenStreetMap contributors, ODbL."""
import json, os, sys
import osmium

source, folder = sys.argv[1:3]
areas = {n: tuple(map(float, b.split(","))) for n, b in (a.split("=") for a in sys.argv[3:])}
lo = (min(b[0] for b in areas.values()), min(b[1] for b in areas.values()))
hi = (max(b[2] for b in areas.values()), max(b[3] for b in areas.values()))
NODE_TAGS = {"highway", "crossing", "kerb", "traffic_calming", "crossing:markings"}


def wanted(t):
    return "highway" in t or t.get("amenity") == "parking" or t.get("place") == "square" or t.get("area:highway") is not None or t.get("railway") == "tram"


class Cut(osmium.SimpleHandler):
    def __init__(self):
        super().__init__()
        self.nodes, self.ways = {}, []

    def node(self, n):
        p = n.location
        if not p.valid():
            return
        y, x = p.lat, p.lon
        if y < lo[0] or y > hi[0] or x < lo[1] or x > hi[1]:
            return
        if any(b[0] <= y <= b[2] and b[1] <= x <= b[3] for b in areas.values()):
            self.nodes[n.id] = (round(y, 7), round(x, 7), {t.k: t.v for t in n.tags if t.k in NODE_TAGS} if len(n.tags) else {})

    def way(self, w):
        if not wanted(w.tags):
            return
        ids = [r.ref for r in w.nodes]
        if any(i in self.nodes for i in ids):
            self.ways.append((w.id, ids, {t.k: t.v for t in w.tags}))


c = Cut()
c.apply_file(source)
os.makedirs(folder, exist_ok=True)
for name, b in areas.items():
    inside = {i: n for i, n in c.nodes.items() if b[0] <= n[0] <= b[2] and b[1] <= n[1] <= b[3]}
    out, used = [], set()
    for i, ids, tags in c.ways:
        if any(n in inside for n in ids):
            out.append({"type": "way", "id": i, "nodes": ids, "tags": tags})
            used.update(n for n in ids if n in inside)
    for i in sorted(used):
        y, x, t = inside[i]
        e = {"type": "node", "id": i, "lat": y, "lon": x}
        if t:
            e["tags"] = t
        out.append(e)
    doc = {"generator": "Roadworks cut_map.py", "osm3s": {"copyright": "© OpenStreetMap contributors, ODbL"}, "bounds": dict(zip(("minlat", "minlon", "maxlat", "maxlon"), b)), "elements": out}
    with open(os.path.join(folder, name + ".osm.json"), "w", encoding="utf8") as f:
        json.dump(doc, f, ensure_ascii=False, separators=(",", ":"))
    print(name, len(out), "things", flush=True)
