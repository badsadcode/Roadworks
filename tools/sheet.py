"""Puts pictures side by side with titles: sheet.py out.png columns cell_width title=file ..."""
import sys
from PIL import Image, ImageDraw, ImageFont

out, columns, cell = sys.argv[1], int(sys.argv[2]), int(sys.argv[3])
items = [a.split("=", 1) for a in sys.argv[4:]]
font = ImageFont.truetype("seguisb.ttf", 20)
pictures = []
for title, path in items:
    p = Image.open(path).convert("RGB")
    pictures.append((title, p.resize((cell, round(p.height * cell / p.width)), Image.LANCZOS)))
rows = [pictures[i:i + columns] for i in range(0, len(pictures), columns)]
height = sum(max(p.height for _, p in r) + 38 for r in rows)
sheet = Image.new("RGB", (columns * (cell + 10) + 10, height + 10), (9, 14, 13))
draw, y = ImageDraw.Draw(sheet), 0
for r in rows:
    for i, (title, p) in enumerate(r):
        draw.text((16 + i * (cell + 10), y + 5), title, (214, 245, 120), font)
        sheet.paste(p, (10 + i * (cell + 10), y + 34))
    y += max(p.height for _, p in r) + 38
sheet.save(out)
