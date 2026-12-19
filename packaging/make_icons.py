# Makes the app icon: icon.png (1024 px) and sinew-studio.icns for macOS with a margin, and sinew-studio.ico for
# Windows edge to edge. Needs Pillow and the Inter font.
#   python3 make_icons.py <folder> [margin]   (margin 100 for icon.png and .icns, 16 for .ico)
import sys
from PIL import Image, ImageDraw, ImageFont
out = sys.argv[1]
S = 1024
img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
d = ImageDraw.Draw(img)
# macOS-style squircle-ish rounded square with margin (Apple grid: 824 px body in a 1024 canvas)
m = int(sys.argv[2]) if len(sys.argv) > 2 else 100
top = (0x5B, 0x68, 0xE8); bottom = (0x3B, 0x47, 0xC4)
grad = Image.new("RGBA", (S, S))
gd = ImageDraw.Draw(grad)
for y in range(S):
    t = y / (S - 1)
    c = tuple(int(top[i] * (1 - t) + bottom[i] * t) for i in range(3)) + (255,)
    gd.line([(0, y), (S, y)], fill=c)
mask = Image.new("L", (S, S), 0)
ImageDraw.Draw(mask).rounded_rectangle([m, m, S - m, S - m], radius=185, fill=255)
img.paste(grad, (0, 0), mask)
font = ImageFont.truetype("/usr/share/fonts/opentype/inter/Inter-Bold.otf", 600)
text = "S"
box = d.textbbox((0, 0), text, font=font)
w, h = box[2] - box[0], box[3] - box[1]
d.text(((S - w) / 2 - box[0], (S - h) / 2 - box[1]), text, font=font, fill=(255, 255, 255, 255))
img.save(out + "/icon.png")
img.save(out + "/sinew-studio.ico", sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)])
img.save(out + "/sinew-studio.icns")
