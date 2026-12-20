#!/usr/bin/env python3
"""Build the bundled Space emoji pictures from Noto Color Emoji (font not bundled)."""
import hashlib
import io
import json
from pathlib import Path
import sys
from zipfile import ZIP_STORED, ZipFile, ZipInfo

from PIL import Image, ImageDraw, ImageFont
from fontTools.ttLib import TTFont

root = Path(__file__).resolve().parent.parent
assets = root / "src/Lino.Windows/Assets"
font_path = Path(sys.argv[1])
digest = hashlib.sha256(font_path.read_bytes()).hexdigest()
if digest != "dac5c27651082d6c53dab5081f50d2022ddf6877d730fa919cf6a4fc2af22de0":
    raise SystemExit("Expected the pinned Noto Color Emoji v2.051 font")
cmap = TTFont(font_path).getBestCmap()
font = ImageFont.truetype(str(font_path), 109, layout_engine=ImageFont.Layout.RAQM)
sample_advance = font.getlength("😀")
symbols = {x[0] for _, entries in json.loads((assets / "emoji-set.json").read_text()) for x in entries}
symbols |= {"😀", "🐾", "🍴", "☀️", "🎁", "♥", "🏁"}
encoded = {}
for text in sorted(symbols):
    if not any(ord(c) in cmap for c in text) or not .7 * sample_advance <= font.getlength(text) <= 1.2 * sample_advance:
        continue
    image = Image.new("RGBA", (168, 160))
    ImageDraw.Draw(image).text((0, 0), text, font=font, embedded_color=True)
    box = image.getbbox()
    if not box:
        continue
    glyph = image.crop(box)
    glyph.thumbnail((38, 38), Image.Resampling.LANCZOS)
    sprite = Image.new("RGBA", (40, 40))
    sprite.alpha_composite(glyph, ((40 - glyph.width) // 2, (40 - glyph.height) // 2))
    png = io.BytesIO()
    sprite.save(png, "PNG", optimize=True)
    encoded["-".join(f"{ord(c):x}" for c in text) + ".png"] = png.getvalue()
with ZipFile(assets / "space-emoji.zip", "w", compression=ZIP_STORED) as archive:
    for name, data in sorted(encoded.items()):
        entry = ZipInfo(name, (1980, 1, 1, 0, 0, 0))
        entry.external_attr = 0o644 << 16
        archive.writestr(entry, data)
assert all(x in encoded for x in ("1f600.png", "1f602.png", "1f480.png"))
print(f"Built {len(encoded)}/{len(symbols)} supported emoji assets")
