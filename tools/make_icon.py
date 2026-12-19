from PIL import Image, ImageDraw
import math, os, sys

SIZE = 1024

def rounded_rect_mask(size, radius):
    mask = Image.new('L', (size, size), 0)
    d = ImageDraw.Draw(mask)
    d.rounded_rectangle([0, 0, size - 1, size - 1], radius=radius, fill=255)
    return mask

# background with vertical gradient
bg = Image.new('RGB', (SIZE, SIZE), '#0d1117')
px = bg.load()
for y in range(SIZE):
    t = y / (SIZE - 1)
    r = int(13 + (22 - 13) * t)
    g = int(17 + (27 - 17) * t)
    b = int(23 + (34 - 23) * t)
    for x in range(SIZE):
        px[x, y] = (r, g, b)

img = bg.convert('RGBA')

# glow circle
glow = Image.new('RGBA', (SIZE, SIZE), (0, 0, 0, 0))
gd = ImageDraw.Draw(glow)
for i in range(60):
    rad = 430 - i * 5
    a = int(2 + i * 0.8)
    gd.ellipse([SIZE/2 - rad, SIZE/2 - rad, SIZE/2 + rad, SIZE/2 + rad], fill=(47, 129, 247, min(a, 60)))
img = Image.alpha_composite(img, glow)

d = ImageDraw.Draw(img)

# circle gradient (blue -> teal)
cx, cy, R = SIZE / 2, SIZE / 2, 380
circ = Image.new('RGBA', (SIZE, SIZE), (0, 0, 0, 0))
cd = ImageDraw.Draw(circ)
for y in range(int(cy - R), int(cy + R)):
    t = (y - (cy - R)) / (2 * R)
    r = int(47 + (46 - 47) * t)
    g = int(129 + (186 - 129) * t)
    b = int(247 + (154 - 247) * t)
    dy = y - cy
    dx = math.sqrt(max(R * R - dy * dy, 0))
    cd.line([(cx - dx, y), (cx + dx, y)], fill=(r, g, b, 255))
img = Image.alpha_composite(img, circ)
d = ImageDraw.Draw(img)

# white lightning bolt
pts = [
    (560, 235), (330, 560), (490, 560), (430, 790),
    (700, 440), (530, 440), (610, 235)
]
d.polygon(pts, fill=(255, 255, 255, 255))

# small orbit/arc accent (speed lines) to the left
for k, (y, ln, alpha) in enumerate([(300, 150, 130), (360, 110, 100), (720, 160, 120), (780, 100, 90)]):
    d.line([(80, y), (80 + ln, y)], fill=(56, 189, 248, alpha), width=22)

mask = rounded_rect_mask(SIZE, 215)
out = Image.new('RGBA', (SIZE, SIZE), (0, 0, 0, 0))
out.paste(img, (0, 0), mask)
out.save(sys.argv[1], 'PNG')

# ICO
sizes = [16, 24, 32, 48, 64, 128, 256]
frames = []
for s in sizes:
    frames.append(out.resize((s, s), Image.LANCZOS))
ico_path = sys.argv[2]
frames[-1].save(ico_path, format='ICO', sizes=[(s, s) for s in sizes], append_images=frames[:-1])
print('ok', os.path.getsize(ico_path))
