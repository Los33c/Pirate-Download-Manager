"""Turns ship.png and ship-small.png (made by render_ship.mjs) into app.ico and the extension PNGs."""
import pathlib
from PIL import Image, ImageDraw, ImageEnhance, ImageFilter

TOOLS = pathlib.Path(__file__).resolve().parent
ROOT = TOOLS.parent
large, small = (Image.open(TOOLS / f).convert("RGB") for f in ("ship.png", "ship-small.png"))

def icon(n, off=False):
    """Up to 32 pixels the simplified picture is used, above that the detailed one."""
    img = (small if n <= 32 else large).resize((n, n), Image.LANCZOS)
    if n <= 64:
        img = img.filter(ImageFilter.UnsharpMask(0.6, 70, 0))
    if off:
        img = ImageEnhance.Contrast(img.convert("L").convert("RGB")).enhance(0.75)
    s = n * 8
    mask = Image.new("L", (s, s), 0)
    ImageDraw.Draw(mask).rounded_rectangle([s // 64, s // 64, s - 1 - s // 64, s - 1 - s // 64], s // 5, fill=255)
    img.putalpha(mask.resize((n, n), Image.LANCZOS))
    return img

if __name__ == "__main__":
    sizes = [icon(n) for n in (256, 128, 64, 48, 32, 24, 20, 16)]
    sizes[0].save(ROOT / "src/PDM.App/app.ico", sizes=[i.size for i in sizes], append_images=sizes[1:],
                  bitmap_format="bmp")  # .NET reads small PNG frames as noise
    out = ROOT / "extension/icons"
    for n in (16, 32, 48, 128):
        icon(n).save(out / f"icon{n}.png")
    for n in (16, 32):
        icon(n, off=True).save(out / f"off{n}.png")
