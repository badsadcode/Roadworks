"""Puts NoorRoads' reference picture and Roadworks' version of the same five places side by side.
Run from the repository root after: roadworks samples out/look"""
import subprocess, sys
from PIL import Image, ImageDraw, ImageFont

exe = sys.argv[1]  # path to roadworks.dll
# frames found from the reference itself: its program drew the small shapes 90 m wide, and the roundabout's
# island (19 m across) is 124 pixels there, so its 780 pixels are 120 m
places = [  # name, title, box in the reference picture, frame in metres (x, z, width, height)
    ("roundabout", "Roundabout", (10, 30, 790, 500), (-60, 91.9, 120, 72.3)),
    ("crossroads", "Crossroads", (810, 30, 1590, 500), (-60, -34.4, 120, 72.3)),
    ("fork_25", "Fork at 25 degrees", (10, 535, 470, 995), (-45, -45, 90, 90)),
    ("boulevard_t", "Boulevard with a side street", (540, 535, 1000, 995), (-45, -45, 90, 90)),
    ("five_roads", "Five roads", (1070, 535, 1530, 995), (-45, -45, 90, 90)),
]
before = Image.open("docs/reference/noorroads_from_above.png").convert("RGB")
font, big = ImageFont.truetype("seguisb.ttf", 20), ImageFont.truetype("seguisb.ttf", 26)
W, gap = 780, 10
rows = []
for name, title, box, frame in places:
    out = f"out/look/{name}_same_view.png"
    subprocess.run(["dotnet", exe, "picture", f"out/look/{name}.recipe.json", out, "--frame", ",".join(map(str, frame)), "--pixel", str(frame[2] / W)], check=True)
    ours = Image.open(out)
    theirs = before.crop(box).resize(ours.size, Image.LANCZOS)
    rows.append((title, theirs, ours))
sheet = Image.new("RGB", (2 * W + 3 * gap, 50 + sum(r[2].height + 40 for r in rows)), (9, 14, 13))
d = ImageDraw.Draw(sheet)
d.text((gap + 6, 8), "NoorRoads (red: covered twice)", (240, 160, 140), big)
d.text((W + 2 * gap + 6, 8), "Roadworks, same view", (214, 245, 120), big)
y = 50
for title, theirs, ours in rows:
    d.text((gap + 6, y + 4), title, (200, 210, 200), font)
    sheet.paste(theirs, (gap, y + 32)); sheet.paste(ours, (W + 2 * gap, y + 32))
    y += ours.height + 40
sheet.save("docs/pictures/noorroads_and_roadworks.png", optimize=True)
