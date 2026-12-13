"""Side-by-side sheets from renders/raw: SIFAS | arcade unlit | arcade + shadow-colour map | swap (arcade body, SIFAS head)."""
from PIL import Image, ImageDraw, ImageFont
R = "/o/renders"
cols = [("sifas", "SIFAS ch0001 co0005 (unlit + outline)"), ("arcade", "Arcade d004, SIFAS style (unlit + outline)"),
        ("arcade_toon", "Arcade + its _sdw shadow map (cel)"), ("swap", "Swap: arcade body/outfit + SIFAS head")]
try:
    font = ImageFont.truetype("/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf", 22)
except OSError:
    font = ImageFont.load_default()
for view in ("front", "threequarter", "face", "neck"):
    ims = [Image.open(f"{R}/raw/{v}_{view}.png").convert("RGB") for v, _ in cols]
    w, h = ims[0].size
    if view in ("front", "threequarter"):  # crop empty margins
        box = (60, 80, w - 60, h - 100)
        ims = [i.crop(box) for i in ims]
        w, h = ims[0].size
    sheet = Image.new("RGB", (w * 4, h + 40), (24, 24, 28))
    d = ImageDraw.Draw(sheet)
    for k, (im, (_, label)) in enumerate(zip(ims, cols)):
        sheet.paste(im, (k * w, 40))
        d.text((k * w + 10, 8), label, fill=(240, 240, 240), font=font)
    sheet.save(f"{R}/cmp_{view}.png")
    print("wrote", f"cmp_{view}.png", sheet.size)
