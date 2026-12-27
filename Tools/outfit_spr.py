# Builds Sprites/outfit.spr: a "Clothes" label made from the letters of P3P PC's own equip labels
# (c_main_01.spr, texture 0) and P4G's costume icon (c_main01x2.spr sprite 81).
# P3P PC textures are 4x the sprite rects, P4G x2 textures are 2x. Needs Pillow.
# Usage: outfit_spr.py <p4g c_main01x2.spr> <p3p c_main_01.spr> <out.spr>
import struct
import sys
from collections import deque

from PIL import Image, ImageChops, ImageFilter


def tables(d):
    ntex, nspr, toff, soff = struct.unpack_from('<HHII', d, 0x14)
    texs = [struct.unpack_from('<I', d, toff + i * 8 + 4)[0] for i in range(ntex)]
    sprs = [struct.unpack_from('<I', d, soff + i * 8 + 4)[0] for i in range(nspr)]
    return texs, sprs


def texture(d, tex):
    width, height = struct.unpack_from('<HH', d, tex + 0x12)
    return Image.frombytes('RGBA', (width, height), d[tex + 0x40:tex + 0x40 + width * height * 4])


def crop(d, texs, sprs, index, scale):
    entry = sprs[index]
    tex = texture(d, texs[struct.unpack_from('<I', d, entry + 0x14)[0]])
    x1, y1, x2, y2 = [v * scale for v in struct.unpack_from('<4i', d, entry + 0x54)]
    return tex.crop((x1, y1, x2, y2))


def letter(alpha, x0, x1, baseline):
    # The labels are tightly kerned, so a letter is its solid core plus the soft edge pixels nearest to it
    a = alpha.load()
    left, right, top, bottom = x0 - 8, x1 + 8, baseline - 50, baseline + 16
    owner = {}
    queue = deque()
    for y in range(top, bottom):
        for x in range(left, right):
            if a[x, y] < 80 or (x, y) in owner:
                continue
            owner[(x, y)] = (x, y)
            stack = [(x, y)]
            while stack:
                p = stack.pop()
                queue.append(p)
                for dx in (-1, 0, 1):
                    for dy in (-1, 0, 1):
                        q = (p[0] + dx, p[1] + dy)
                        if left <= q[0] < right and top <= q[1] < bottom and a[q] >= 80 and q not in owner:
                            owner[q] = (x, y)
                            stack.append(q)
    while queue:
        p = queue.popleft()
        for q in ((p[0] + 1, p[1]), (p[0] - 1, p[1]), (p[0], p[1] + 1), (p[0], p[1] - 1)):
            if left <= q[0] < right and top <= q[1] < bottom and a[q] > 0 and q not in owner:
                owner[q] = owner[p]
                queue.append(q)
    middle = (x0 + x1) // 2
    cores = {owner[(middle, y)] for y in range(top, bottom) if (middle, y) in owner and a[middle, y] >= 80}
    points = [p for p, core in owner.items() if core in cores]
    gx, gy = min(p[0] for p in points), min(p[1] for p in points)
    g = Image.new('L', (max(p[0] for p in points) - gx + 1, max(p[1] for p in points) - gy + 1), 0)
    for p in points:
        g.putpixel((p[0] - gx, p[1] - gy), a[p])
    return g, gy - baseline


def clothes(alpha):
    # Sources in texture 0: "Attack Defense ... Body" (baseline 641) and "Weapon" (baseline 1008)
    k, k_top = letter(alpha, 237, 264, 641)
    c, _ = letter(alpha, 209, 233, 641)
    t, t_top = letter(alpha, 137, 156, 641)
    s, s_top = letter(alpha, 414, 438, 641)
    e, e_top = letter(alpha, 439, 466, 641)
    o, o_top = letter(alpha, 714, 742, 641)
    n, n_top = letter(alpha, 482, 507, 1008)

    # l is the stem of k, h is n with its left stem raised to the same height
    l = k.crop((0, 0, 7, k.height))
    la = l.load()
    for y in range(2, l.height - 1):
        la[6, y] = min(la[6, y], 64)
    rise = n_top - k_top
    h = Image.new('L', (n.width, n.height + rise), 0)
    h.paste(n, (0, rise))
    na, ha = n.load(), h.load()
    for y in range(rise + 4):
        for x in range(7):
            ha[x, y] = max(ha[x, y], na[x, 15] // (4 if y == 0 else 1))

    # P3P has no capital C in this font: scale c to the cap height and thin it back to the same stroke
    scale = (1 - k_top) / c.height
    C = c.resize((round(c.width * scale * 4), round(c.height * scale * 4)), Image.LANCZOS)
    C = C.filter(ImageFilter.MinFilter(5)).resize((round(c.width * scale), round(c.height * scale)), Image.LANCZOS)
    C = C.point(lambda v: min(v, 128))

    letters = [(C, k_top + 1, 0), (l, k_top, 3), (o, o_top, 2), (t, t_top, 2), (h, k_top, 0), (e, e_top, 2), (s, s_top, 3)]
    baseline = 49
    out = Image.new('L', (256, 60), 0)
    x = 4
    for g, top, gap in letters:
        x += gap
        layer = Image.new('L', out.size, 0)
        layer.paste(g, (x, baseline + top))
        out = ImageChops.lighter(out, layer)
        x += g.width
    return out.crop((0, 0, (x + 4 + 3) & ~3, 60))


p4g = open(sys.argv[1], 'rb').read()
p3p = open(sys.argv[2], 'rb').read()
p4g_texs, p4g_sprs = tables(p4g)
p3p_texs, p3p_sprs = tables(p3p)

label_alpha = clothes(texture(p3p, p3p_texs[0]).split()[3])
label = Image.new('RGBA', label_alpha.size, (255, 255, 255, 0))
label.putalpha(label_alpha)
icon = crop(p4g, p4g_texs, p4g_sprs, 81, 2)

W, H = 256, 128
sheet = Image.new('RGBA', (W, H), (0, 0, 0, 0))
sheet.paste(label, (0, 0))
sheet.paste(icon, (0, 64))
pixels = sheet.tobytes()


def sprite(template, comment, rect, offset):
    e = bytearray(p3p[p3p_sprs[template]:p3p_sprs[template] + 0x80])
    e[4:0x14] = comment.encode('ascii').ljust(16, b'\0')
    struct.pack_into('<I', e, 0x14, 0)
    struct.pack_into('<2i', e, 0x44, *offset)
    struct.pack_into('<4i', e, 0x54, *rect)
    return bytes(e)


# The vanilla labels have their letters centred around x 31.5
label_w = label.width // 4
ink = label_alpha.getbbox()
centre = round(31.5 - (ink[0] + ink[2]) / 8)
sprites = [
    sprite(175, 'outfit label', (0, 0, label_w, label.height // 4), (centre, 0)),
    sprite(120, 'outfit icon', (0, 16, icon.width // 4, 16 + icon.height // 4), (0, 0)),
    sprite(120, 'blank', (60, 16, 64, 20), (0, 0)),
]

tmx = bytearray(p3p[p3p_texs[0]:p3p_texs[0] + 0x40])
struct.pack_into('<I', tmx, 4, 0x40 + len(pixels))
struct.pack_into('<HH', tmx, 0x12, W, H)
tmx[0x24:0x40] = b'outfit'.ljust(28, b'\0')
tmx += pixels

sprite_table = 0x20 + 8
sprite_data = sprite_table + 8 * len(sprites)
tex_data = (sprite_data + 0x80 * len(sprites) + 0x3F) & ~0x3F
out = bytearray(tex_data)
out[0:0x20] = p3p[0:0x20]
struct.pack_into('<HHII', out, 0x14, 1, len(sprites), 0x20, sprite_table)
struct.pack_into('<II', out, 0x20, 0, tex_data)
for i, e in enumerate(sprites):
    struct.pack_into('<II', out, sprite_table + i * 8, 0, sprite_data + i * 0x80)
    out[sprite_data + i * 0x80:sprite_data + (i + 1) * 0x80] = e
out += tmx
struct.pack_into('<I', out, 0x10, len(out))
open(sys.argv[3], 'wb').write(out)
print('wrote', len(out), 'bytes; label', label.size, 'offset', centre, 'icon', icon.size)
