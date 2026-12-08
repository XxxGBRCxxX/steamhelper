import os
from PIL import Image, ImageDraw, ImageFilter

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, "Assets")
os.makedirs(OUT, exist_ok=True)


def rounded(size, radius_ratio=0.22):
    s = size * 4
    img = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)

    # 对角渐变（蓝）
    for y in range(s):
        t = y / (s - 1)
        r = int(0x4F + (0x2A - 0x4F) * t)
        g = int(0x8D + (0x63 - 0x8D) * t)
        b = int(0xF7 + (0xDC - 0xF7) * t)
        d.line([(0, y), (s, y)], fill=(r, g, b, 255))

    # 叠加一层柔光，避免纯色太平
    glow = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    gd = ImageDraw.Draw(glow)
    gd.ellipse([-s * 0.3, -s * 0.45, s * 0.8, s * 0.55], fill=(255, 255, 255, 46))
    img = Image.alpha_composite(img, glow)

    # 圆角遮罩
    mask = Image.new("L", (s, s), 0)
    ImageDraw.Draw(mask).rounded_rectangle([0, 0, s - 1, s - 1], radius=int(s * radius_ratio), fill=255)
    img.putalpha(mask)

    # 白色 S
    d = ImageDraw.Draw(img)
    try:
        from PIL import ImageFont
        f = ImageFont.truetype(r"C:\Windows\Fonts\segoeuib.ttf", int(s * 0.62))
    except Exception:
        f = None
    text = "S"
    if f:
        box = d.textbbox((0, 0), text, font=f)
        w, h = box[2] - box[0], box[3] - box[1]
        d.text(((s - w) / 2 - box[0], (s - h) / 2 - box[1] - s * 0.02), text, font=f, fill=(255, 255, 255, 255))
    else:
        d.text((s * 0.36, s * 0.28), text, fill=(255, 255, 255, 255))

    return img.resize((size, size), Image.LANCZOS)


def main():
    base = rounded(1024)
    base.save(os.path.join(OUT, "app-icon.png"))
    print("saved", os.path.join(OUT, "app-icon.png"))

    ico_path = os.path.join(HERE, "app.ico")
    sizes = [16, 24, 32, 48, 64, 128, 256]
    base.save(ico_path, format="ICO", sizes=[(s, s) for s in sizes])
    print("saved", ico_path)


if __name__ == "__main__":
    main()
