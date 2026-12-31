"""Dessine le logo d'Imprelia : la lettre I faite d'une bande de papier qui entre, traverse la machine et ressort.
Produit imprelia.ico, les icones de la page web et le logo du logiciel. Demande Pillow et numpy."""
from PIL import Image, ImageDraw
import numpy as np, io, struct, os
R = os.path.dirname(os.path.dirname(os.path.abspath(__file__))); K = 4
P = lambda l: [(x * K, y * K) for x, y in l]

def fill(im, poly, a, b, p, q, mask=None):
    N = im.size[0]; m = mask or Image.new('L', (N, N), 0)
    if mask is None: ImageDraw.Draw(m).polygon(P(poly), fill=255)
    y, x = np.mgrid[0:N // 4, 0:N // 4] * 4.0 / K; dx, dy = q[0] - p[0], q[1] - p[1]
    t = np.clip(((x - p[0]) * dx + (y - p[1]) * dy) / (dx * dx + dy * dy), 0, 1)[..., None]
    im.paste(Image.fromarray((np.array(a) + (np.array(b) - np.array(a)) * t).astype('uint8')).resize((N, N), Image.BICUBIC).convert('RGBA'), (0, 0), m)

def logo(tile=True):
    N = 512 * K; im = Image.new('RGBA', (N, N), (0, 0, 0, 0)); w, g, l, d = (255, 255, 255), (214, 230, 246), (150, 214, 250), (92, 172, 226)
    if tile:
        m = Image.new('L', (N, N), 0); ImageDraw.Draw(m).rounded_rectangle((8 * K, 8 * K, N - 8 * K, N - 8 * K), 116 * K, fill=255); fill(im, None, (20, 132, 216), (10, 44, 112), (90, 0), (400, 512), m)
    fill(im, [(196, 160), (316, 160), (316, 276), (196, 276)], d, l, (0, 160), (0, 240)); fill(im, [(196, 274), (316, 274), (316, 352), (196, 352)], l, d, (0, 274), (0, 352))
    fill(im, [(142, 92), (370, 92), (316, 172), (88, 172)], w, g, (120, 0), (340, 0)); fill(im, [(196, 340), (424, 340), (370, 420), (142, 420)], g, w, (170, 0), (400, 0)); return im

if __name__ == '__main__':
    big = logo(); at = lambda n: big.resize((n, n), Image.LANCZOS)
    for n in (48, 128, 512): at(n).save(f'{R}/src/Imprelia.Core/Web/site/icone-{n}.png', optimize=True)
    logo(False).crop((72 * K, 72 * K, 440 * K, 440 * K)).resize((256, 256), Image.LANCZOS).save(f'{R}/src/Imprelia.Core/Web/site/marque.png', optimize=True)
    sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]; data = []
    for n in sizes: b = io.BytesIO(); at(n).save(b, 'PNG', optimize=True); data.append(b.getvalue())
    off = 6 + 16 * len(sizes); h = struct.pack('<HHH', 0, 1, len(sizes)); body = b''
    for n, x in zip(sizes, data): h += struct.pack('<BBBBHHII', n % 256, n % 256, 0, 0, 1, 32, len(x), off); off += len(x); body += x
    open(f'{R}/src/Shared/imprelia.ico', 'wb').write(h + body)
