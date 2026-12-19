"""OfflineAP ikonunu çizer: app.ico (16-256 px) + önizleme PNG.

Zemin: lacivert → turkuaz geçişli yuvarlatılmış kare. Ortada beyaz Wi-Fi simgesi,
sağ altta kırmızı rozet içinde üstü çizili dünya: "ağ var, internet yok".
Küçük boyutlar (≤32 px) kalın çizgili sade sürümden küçültülür.
Kullanım: python ikon_ciz.py <çıktı_klasörü>
"""
import math
import sys
from pathlib import Path

from PIL import Image, ImageDraw

S = 1024
NAVY, TEAL = (23, 42, 110), (14, 165, 164)
CORAL, WHITE = (234, 67, 67), (255, 255, 255)


def gradient_bg():
    bg = Image.new("RGB", (S, S))
    px = bg.load()
    for y in range(S):
        for x in range(S):
            t = (x + y) / (2 * S - 2)
            px[x, y] = tuple(round(NAVY[i] + (TEAL[i] - NAVY[i]) * t) for i in range(3))
    mask = Image.new("L", (S, S), 0)
    ImageDraw.Draw(mask).rounded_rectangle((40, 40, S - 40, S - 40), radius=230, fill=255)
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    img.paste(bg, (0, 0), mask)
    return img


def arc_round(d, cx, cy, r, w, a0, a1, color):
    """Yuvarlak uçlu yay (PIL yay uçlarını düz keser)."""
    d.arc((cx - r, cy - r, cx + r, cy + r), a0, a1, fill=color, width=w)
    rm = r - w / 2
    for a in (a0, a1):
        ex, ey = cx + rm * math.cos(math.radians(a)), cy + rm * math.sin(math.radians(a))
        d.ellipse((ex - w / 2, ey - w / 2, ex + w / 2, ey + w / 2), fill=color)


def draw(simple: bool):
    img = gradient_bg()
    d = ImageDraw.Draw(img)

    # Wi-Fi: nokta + yaylar (yukarı bakan 90°)
    cx, cy = 455, 640
    if simple:
        radii, w, dot = (215, 390), 110, 78
    else:
        radii, w, dot = (175, 315, 455), 80, 62
    for r in radii:
        arc_round(d, cx, cy, r + w / 2, w, 225, 315, WHITE)
    d.ellipse((cx - dot, cy - dot, cx + dot, cy + dot), fill=WHITE)

    # Rozet: beyaz halka + kırmızı daire
    bx, by = 742, 742
    br = 230 if simple else 215
    ring = 30 if simple else 26
    d.ellipse((bx - br - ring, by - br - ring, bx + br + ring, by + br + ring), fill=WHITE)
    d.ellipse((bx - br, by - br, bx + br, by + br), fill=CORAL)

    gr = 112 if simple else 118
    if not simple:
        # Dünya: çember + meridyen + ekvator + iki enlem
        gw = 20
        d.ellipse((bx - gr, by - gr, bx + gr, by + gr), outline=WHITE, width=gw)
        d.ellipse((bx - gr * 0.45, by - gr, bx + gr * 0.45, by + gr), outline=WHITE, width=gw - 4)
        d.line((bx - gr, by, bx + gr, by), fill=WHITE, width=gw - 4)
        for k in (-0.5, 0.5):
            yy = by + gr * k
            half = math.sqrt(gr * gr - (gr * k) ** 2)
            d.line((bx - half + 6, yy, bx + half - 6, yy), fill=WHITE, width=gw - 8)
    else:
        d.ellipse((bx - gr, by - gr, bx + gr, by + gr), outline=WHITE, width=34)

    # Çapraz çizgi: kırmızı kenarlı beyaz şerit
    o = gr + 38
    d.line((bx - o, by - o, bx + o, by + o), fill=CORAL, width=78 if simple else 64)
    d.line((bx - o, by - o, bx + o, by + o), fill=WHITE, width=40 if simple else 30)
    return img


def main(out: Path):
    out.mkdir(parents=True, exist_ok=True)
    full, simple = draw(False), draw(True)
    sizes = [256, 128, 64, 48, 32, 24, 16]
    imgs = [(simple if s <= 32 else full).resize((s, s), Image.LANCZOS) for s in sizes]
    imgs[0].save(out / "app.ico", format="ICO", sizes=[(s, s) for s in sizes], append_images=imgs[1:])

    # Önizleme: büyük + küçük boyutlar yan yana
    prev = Image.new("RGBA", (256 + 40 + 128 + 20 + 64 + 20 + 48 + 20 + 32 + 20 + 24 + 20 + 16 + 20, 296), (245, 245, 245, 255))
    x = 20
    for im in imgs:
        prev.alpha_composite(im, (x, (296 - im.height) // 2))
        x += im.width + 20
    prev.save(out / "app_onizleme.png")
    full.save(out / "app_1024.png")
    print("yazıldı:", out / "app.ico")


if __name__ == "__main__":
    main(Path(sys.argv[1] if len(sys.argv) > 1 else "."))
