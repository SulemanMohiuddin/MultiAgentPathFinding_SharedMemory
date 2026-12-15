"""Renders the base maps (Assets/MAPFv2/Resources/MapfLegacyMaps/MapN.txt) as top-down PNGs.

Red: the original wall boxes (and their rasterised cells). Light grey: floor. Darker grey: the robot-width margin used for planning.
Orange: the moving block's track (Map1). Output: <out>/mapN_recreated.png
    venv\\Scripts\\python.exe mapf_tools\\render_maps.py experiments\\C1\\maps
"""
import math, os, sys
from PIL import Image, ImageDraw

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SRC = os.path.join(ROOT, "Assets", "MAPFv2", "Resources", "MapfLegacyMaps")
PX = 3  # pixels per 0.175 m cell


def load(path):
    lines = open(path, encoding="utf-8").read().splitlines()
    cell = float(lines[0].split("=")[1])
    boxes = [list(map(float, l[4:].split(","))) for l in lines if l.startswith("box=")]
    movers = [list(map(float, l[6:].split(","))) for l in lines if l.startswith("mover=")]
    rows = [l for l in lines[1:] if l and not l.startswith(("box=", "mover="))]
    return cell, boxes, movers, rows


def inflate(rows, k):
    H, W = len(rows), len(rows[0])
    out = [[False] * W for _ in range(H)]
    for r in range(H):
        for x in range(W):
            if rows[r][x] == "#":
                for dr in range(-k, k + 1):
                    for dx in range(-k, k + 1):
                        if 0 <= r + dr < H and 0 <= x + dx < W:
                            out[r + dr][x + dx] = True
    return out


def render(n, out_dir):
    cell, boxes, movers, rows = load(os.path.join(SRC, f"Map{n}.txt"))
    H, W = len(rows), len(rows[0])
    k = math.ceil((0.35 - cell / 2) / cell - 1e-4) if 0.35 > cell / 2 else 0
    margin = inflate(rows, k)
    img = Image.new("RGB", (W * PX, H * PX), (232, 232, 232))
    d = ImageDraw.Draw(img)
    for r in range(H):
        for x in range(W):
            if rows[r][x] == "#":
                d.rectangle([x * PX, r * PX, x * PX + PX - 1, r * PX + PX - 1], fill=(214, 40, 57))
            elif margin[r][x]:
                d.rectangle([x * PX, r * PX, x * PX + PX - 1, r * PX + PX - 1], fill=(200, 200, 205))

    def to_px(lx, lz):  # arena-local metres -> image pixels (grid centred, +z up)
        return ((lx / cell + (W - 1) / 2 + 0.5) * PX, ((H - 1) / 2 - lz / cell + 0.5) * PX)

    def box(cx, cz, sx, sz, yaw, colour):
        a = math.radians(yaw)
        pts = []
        for ux, uz in ((-1, -1), (1, -1), (1, 1), (-1, 1)):
            lx, lz = ux * sx / 2, uz * sz / 2  # Unity yaw rotates clockwise seen from above
            pts.append(to_px(cx + lx * math.cos(a) + lz * math.sin(a), cz - lx * math.sin(a) + lz * math.cos(a)))
        d.polygon(pts, fill=colour)

    for cx, cz, sx, sz, yaw in boxes:
        box(cx, cz, sx, sz, yaw, (214, 40, 57))
    for ax, az, bx, bz, sx, sz, yaw, _ in movers:
        d.line([to_px(ax, az), to_px(bx, bz)], fill=(245, 150, 40), width=PX * 2)
        box((ax + bx) / 2, (az + bz) / 2, sx, sz, yaw, (245, 150, 40))
    path = os.path.join(out_dir, f"map{n}_recreated.png")
    img.save(path)
    return path


if __name__ == "__main__":
    out = sys.argv[1] if len(sys.argv) > 1 else os.path.join(ROOT, "experiments", "C1", "maps")
    os.makedirs(out, exist_ok=True)
    n = 1
    while os.path.exists(os.path.join(SRC, f"Map{n}.txt")):
        print(render(n, out))
        n += 1
