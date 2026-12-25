"""Generate the small settings gear for the Select Effects list rows -> Resources/gear-<N>.png.

(Copied from StellarCooldownBarPlugin/tools/gen_gear_icon.py — same art, so both pickers share one look.)

WHITE on transparent (the UI tints it: muted at rest, text colour on hover — ImageElement.Tint). The game font has no
"⚙" glyph, so the gear is art. One pre-drawn picture per size (house rule: never scale one master down): a solid gear
body with 8 teeth and a round hole, on a 16-unit design grid scaled per size. Body / hole radii snap to whole or half
pixels so the ring keeps a constant width; tooth flanks and the circles are anti-aliased (8x supersample, box-filtered
down — no crisp edges, house rule "icon edges must stay anti-aliased"). The list draws the 16 px picture; the other sizes
are the house set (12 / 14 / 18 for UI scales, 24 / 32 for later use).

Run (conda python, from the plugin root):  python tools/gen_gear_icon.py
"""
import math
import os
from PIL import Image, ImageDraw

SIZES = [12, 14, 16, 18, 24, 32]
SS = 8
TEETH = 8
OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "Resources")


def half(v):
    """Snap to the nearest half pixel (banker-free: floor(v*2 + 0.5) / 2)."""
    return math.floor(v * 2 + 0.5) / 2


def draw(n):
    s = n / 16.0
    c = n / 2.0
    r_tip = half(7.5 * s)                # tooth tips
    r_body = half(5.6 * s)               # body (between teeth)
    r_hole = max(1.5, half(2.4 * s))     # centre hole
    tooth_w = 2.6 * s                    # tooth width at the body

    img = Image.new("L", (n * SS, n * SS), 0)
    d = ImageDraw.Draw(img)
    C = c * SS
    d.ellipse([C - r_body * SS, C - r_body * SS, C + r_body * SS, C + r_body * SS], fill=255)
    for i in range(TEETH):
        a = i * 2 * math.pi / TEETH
        ux, uy = math.cos(a), math.sin(a)
        px, py = -uy, ux
        hw = tooth_w / 2 * SS
        hw_tip = hw * 0.8
        r0 = (r_body - 1.0 * s) * SS
        r1 = r_tip * SS
        pts = [(C + ux * r0 + px * hw, C + uy * r0 + py * hw),
               (C + ux * r1 + px * hw_tip, C + uy * r1 + py * hw_tip),
               (C + ux * r1 - px * hw_tip, C + uy * r1 - py * hw_tip),
               (C + ux * r0 - px * hw, C + uy * r0 - py * hw)]
        d.polygon(pts, fill=255)
    d.ellipse([C - r_hole * SS, C - r_hole * SS, C + r_hole * SS, C + r_hole * SS], fill=0)

    alpha = img.resize((n, n), Image.BOX)
    out = Image.new("RGBA", (n, n), (255, 255, 255, 0))
    out.putalpha(alpha)
    return out


if __name__ == "__main__":
    for n in SIZES:
        path = os.path.join(OUT, f"gear-{n}.png")
        draw(n).save(path, optimize=True)
        print("wrote", os.path.normpath(path))
