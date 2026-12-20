"""Real places: MIST as it was (docs/reference/places_before) beside Roadworks' version of the same spot.
compare_places.py <roadworks.dll> <out.png> name=recipe.json:lat,lon ..."""
import json, subprocess, sys
import pyproj
from PIL import Image, ImageDraw, ImageFont

exe, out = sys.argv[1:3]
font, big = ImageFont.truetype("seguisb.ttf", 20), ImageFont.truetype("seguisb.ttf", 26)
W, gap, rows = 860, 10, []
for item in sys.argv[3:]:
    name, rest = item.split("=", 1)
    title, rest = name, rest
    path, where = rest.rsplit(":", 1)
    lat, lon = map(float, where.split(","))
    place = json.load(open(path, encoding="utf8"))["place"]
    e, n = pyproj.Transformer.from_crs(4326, place["projection"], always_xy=True).transform(lon, lat)
    x, z = e - place["east"], place["north"] - n
    before = Image.open(f"docs/reference/places_before/{name}_46.png").convert("RGB")
    h = round(W * before.height / before.width)
    # MIST's camera at this zoom shows about 89 m across; it looks a little from the south, so its middle lies a bit north
    wide = 89.0
    high = wide * h / W
    subprocess.run(["dotnet", exe, "picture", path, "out/places/tmp.png", "--frame", f"{x - wide / 2},{z - high / 2},{wide},{high}", "--pixel", str(wide / W)], check=True, stdout=subprocess.DEVNULL)
    rows.append((title.replace("_", " "), before.resize((W, h), Image.LANCZOS), Image.open("out/places/tmp.png").convert("RGB").resize((W, h))))
sheet = Image.new("RGB", (2 * W + 3 * gap, 50 + sum(r[1].height + 40 for r in rows)), (9, 14, 13))
d, y = ImageDraw.Draw(sheet), 50
d.text((gap + 6, 8), "MIST today", (240, 160, 140), big)
d.text((W + 2 * gap + 6, 8), "Roadworks, the same place from the same map", (214, 245, 120), big)
for title, a, b in rows:
    d.text((gap + 6, y + 4), title, (200, 210, 200), font)
    sheet.paste(a, (gap, y + 32)); sheet.paste(b, (W + 2 * gap, y + 32))
    y += a.height + 40
sheet.save(out)
