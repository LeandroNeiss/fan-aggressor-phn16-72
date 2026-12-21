"""Gera fan.ico: ventilador com cara de bravo, em vários tamanhos.
Tamanhos pequenos usam traços mais grossos e menos detalhes para continuarem legíveis."""
import math, struct, io, sys
import cairocffi as cairo
from PIL import Image

def draw(size):
    s = cairo.ImageSurface(cairo.FORMAT_ARGB32, size, size)
    c = cairo.Context(s)
    c.scale(size / 256.0, size / 256.0)
    small = size <= 24
    tiny = size <= 16
    cx = cy = 128

    # Carcaça
    c.arc(cx, cy, 124, 0, 2 * math.pi)
    g = cairo.RadialGradient(cx, cy - 30, 20, cx, cy, 128)
    g.add_color_stop_rgb(0, 0.20, 0.24, 0.30)
    g.add_color_stop_rgb(1, 0.08, 0.10, 0.14)
    c.set_source(g); c.fill()
    c.arc(cx, cy, 116, 0, 2 * math.pi)
    c.set_source_rgb(0.95, 0.30, 0.15); c.set_line_width(14 if small else 9); c.stroke()

    # Pás (5, curvas, vermelho/laranja)
    blades = 5
    for i in range(blades):
        a = i * 2 * math.pi / blades - math.pi / 2
        c.save(); c.translate(cx, cy); c.rotate(a)
        c.move_to(30, -16)
        c.curve_to(70, -60, 118, -40, 108, 10)
        c.curve_to(88, 0, 60, 4, 34, 18)
        c.close_path()
        bg = cairo.LinearGradient(30, 0, 110, 0)
        bg.add_color_stop_rgb(0, 1.0, 0.55, 0.15)
        bg.add_color_stop_rgb(1, 0.90, 0.12, 0.10)
        c.set_source(bg); c.fill_preserve()
        c.set_source_rgba(0.35, 0.03, 0.02, 0.9); c.set_line_width(4 if not small else 6); c.stroke()
        c.restore()

    # Cubo central = rosto
    hub = 62 if small else 54
    c.arc(cx, cy, hub, 0, 2 * math.pi)
    hg = cairo.RadialGradient(cx - 15, cy - 20, 5, cx, cy, hub)
    hg.add_color_stop_rgb(0, 1.0, 0.85, 0.35)
    hg.add_color_stop_rgb(1, 0.98, 0.60, 0.10)
    c.set_source(hg); c.fill_preserve()
    c.set_source_rgb(0.30, 0.05, 0.02); c.set_line_width(7 if small else 5); c.stroke()

    ink = (0.12, 0.03, 0.02)
    c.set_source_rgb(*ink); c.set_line_cap(cairo.LINE_CAP_ROUND)
    # Sobrancelhas inclinadas para dentro (bravo)
    bw = 16 if tiny else (14 if small else 10)
    c.set_line_width(bw)
    ex = 26 if small else 22
    c.move_to(cx - ex - 20, cy - 30); c.line_to(cx - 6, cy - 14); c.stroke()
    c.move_to(cx + ex + 20, cy - 30); c.line_to(cx + 6, cy - 14); c.stroke()
    # Olhos
    er = 11 if small else 8
    c.arc(cx - ex, cy - 2, er, 0, 2 * math.pi); c.fill()
    c.arc(cx + ex, cy - 2, er, 0, 2 * math.pi); c.fill()
    if not tiny:
        # Boca: careta (arco para baixo)
        c.set_line_width(12 if small else 8)
        c.arc_negative(cx, cy + 46, 22, -0.25 * math.pi, -0.75 * math.pi)
        c.stroke()
    s.flush()
    # cairo ARGB32 premultiplicado (BGRA) -> PIL RGBA
    img = Image.frombuffer("RGBA", (size, size), bytes(s.get_data()), "raw", "BGRa", 0, 1)
    return img.copy()

def bmp_entry(img):
    """Entrada ICO em DIB 32 bits com alfa + máscara AND (compatível com System.Drawing.Icon)."""
    w, h = img.size
    px = img.convert("RGBA").load()
    header = struct.pack("<IiiHHIIiiII", 40, w, h * 2, 1, 32, 0, 0, 0, 0, 0, 0)
    xor = bytearray()
    for y in range(h - 1, -1, -1):
        for x in range(w):
            r, g, b, a = px[x, y]
            xor += bytes((b, g, r, a))
    row = ((w + 31) // 32) * 4
    andmask = bytearray()
    for y in range(h - 1, -1, -1):
        bits = bytearray(row)
        for x in range(w):
            if px[x, y][3] < 128:
                bits[x // 8] |= 0x80 >> (x % 8)
        andmask += bits
    return header + bytes(xor) + bytes(andmask)

def main(out_ico, preview_png):
    sizes = [16, 20, 24, 32, 40, 48, 64, 256]
    imgs = {n: draw(n) for n in sizes}
    entries = []
    for n in sizes:
        if n == 256:
            buf = io.BytesIO(); imgs[n].save(buf, "PNG"); data = buf.getvalue()
        else:
            data = bmp_entry(imgs[n])
        entries.append((n, data))
    out = bytearray(struct.pack("<HHH", 0, 1, len(entries)))
    offset = 6 + 16 * len(entries)
    for n, data in entries:
        out += struct.pack("<BBBBHHII", 0 if n == 256 else n, 0 if n == 256 else n, 0, 0, 1, 32, len(data), offset)
        offset += len(data)
    for _, data in entries:
        out += data
    open(out_ico, "wb").write(out)
    # Prévia: todos os tamanhos lado a lado sobre fundo claro e escuro
    W = sum(sizes) + 20 * len(sizes) + 20
    prev = Image.new("RGBA", (W, 2 * 276), (240, 240, 240, 255))
    dark = Image.new("RGBA", (W, 276), (32, 32, 32, 255)); prev.paste(dark, (0, 276))
    x = 20
    for n in sizes:
        for yb in (0, 276):
            prev.alpha_composite(imgs[n], (x, yb + 10))
        x += n + 20
    prev.save(preview_png)

if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2])
