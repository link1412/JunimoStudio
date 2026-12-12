"""The conductor stand and the Junimo track: assets/textures/conductor.png and track.png.

    python3 track.py

track.png is a floor-and-path sheet (Data/FloorsAndPaths, ConnectType Path): 4x4 tiles by which neighbours connect,
then a fifth row: the item's icon, the Junimo print and the flower print. The mod draws one print or the other on
alternate tiles. The Junimo itself is the game's: the mod presses it into the icon and the print cell as it loads the
sheet (ContentHooks), so those two hold no Junimo here. conductor.png is one 16x32 big craftable.
"""
from pathlib import Path

from PIL import Image

ROOT = Path(__file__).resolve().parent.parent
OUT = ROOT / 'assets' / 'textures'


def rgb(h):
    return tuple(int(h[i:i + 2], 16) for i in (0, 2, 4)) + (255,)


MOSS, MOSS_EDGE, MOSS_DARK, MOSS_LIGHT = rgb('8fae55'), rgb('5f7f3a'), rgb('80a04c'), rgb('a3c068')
PETAL, BLUSH, YOLK = rgb('fff7ee'), rgb('ffd6e4'), rgb('f5d35d')
NONE = (0, 0, 0, 0)

# Flooring.drawGuide: the neighbours (N=1, E=2, S=4, W=8) -> the tile's place in the sheet
GUIDE = {0: 0, 6: 1, 14: 2, 12: 3, 4: 16, 7: 17, 15: 18, 13: 19, 5: 32, 3: 33, 11: 34, 9: 35, 1: 48, 2: 49, 10: 50, 8: 51}
N, E, S, W = 1, 2, 4, 8


def inside(x, y, mask):
    """Whether a pixel is road: a margin of one pixel where nothing connects, and in the corners between two that do."""
    west, east, north, south = x < 1, x > 14, y < 1, y > 14
    if (west and not mask & W) or (east and not mask & E) or (north and not mask & N) or (south and not mask & S):
        return False
    if (west or east) and (north or south):
        return False
    return True


def road(mask):
    im = Image.new('RGBA', (16, 16), NONE)
    for y in range(16):
        for x in range(16):
            if not inside(x, y, mask):
                continue
            # a darker rim along every side that borders the ground; past the tile's edge the path goes on if it connects
            edge = any(not inside(x + dx, y + dy, mask) and 0 <= x + dx < 16 and 0 <= y + dy < 16
                       for dx, dy in ((1, 0), (-1, 0), (0, 1), (0, -1)))
            edge = edge or (x == 0 and not mask & W) or (x == 15 and not mask & E)
            grain = (x * 7 + y * 13) % 23
            im.putpixel((x, y), MOSS_EDGE if edge else MOSS_DARK if grain == 0 else MOSS_LIGHT if grain == 11 else MOSS)
    return im


def flower():
    im = Image.new('RGBA', (16, 16), NONE)
    for x, y, colour in ((7, 6, PETAL), (8, 7, PETAL), (7, 8, BLUSH), (6, 7, BLUSH), (7, 7, YOLK)):
        im.putpixel((x, y), colour)
    return im


def grid(rows, palette):
    im = Image.new('RGBA', (len(rows[0]), len(rows)), NONE)
    for y, row in enumerate(rows):
        assert len(row) == len(rows[0]), (y, row)
        for x, ch in enumerate(row):
            if ch != '.':
                im.putpixel((x, y), palette[ch])
    return im


def track():
    sheet = Image.new('RGBA', (64, 80), NONE)
    for mask, place in GUIDE.items():
        sheet.paste(road(mask), (place % 16 * 16, place // 16 * 16))
    sheet.paste(road(0), (0, 64))    # the item: one tile (the mod adds the Junimo)
    sheet.paste(flower(), (32, 64))
    sheet.save(OUT / 'track.png')


STAND = [
    '................',
    '................',
    '.......OO.......',
    '......OlO.......',
    '.....OOgOOO.....',
    '....OgggggggO...',
    '...OgGGGGGGggO.W',
    '...OgKGGGGKggOW.',
    '...OgKGGGGKgOW..',
    '...OggGGGGggW...',
    '....OggggggOh...',
    '.OOOOOOOOOOOOOO.',
    '.OccccccccccccO.',
    '.OciiccccciiicO.',
    '.OcicciicccicCO.',
    '.OccccicccccccO.',
    '.OciiiccciiiiCO.',
    '.OCCCCCCCCCCCCO.',
    'OdddddddddddddDO',
    'ODDDDDDDDDDDDDDO',
    '.OOOOOOOOOOOOOO.',
    '......OwwO......',
    '......OwWO......',
    '......OwWO......',
    '....OOOwWOOO....',
    '...OwwwwwwwWO...',
    '..OwddddddddWO..',
    '..OwdpppppPdWO..',
    '..OwdpPPPPPdWO..',
    '..OwddddddddWO..',
    '..OWWWWWWWWWWO..',
    '...OOOOOOOOOO...',
]


def stand():
    palette = {
        'O': rgb('3a1f14'), 'g': rgb('62bf5a'), 'G': rgb('9be36f'), 'l': rgb('c8f59a'), 'K': rgb('24301c'),
        'h': rgb('62bf5a'), 'W': rgb('8a5a34'), 'w': rgb('d39a62'), 'd': rgb('aa6d3f'), 'D': rgb('6b3a1e'),
        'c': rgb('fff7ee'), 'C': rgb('eed5c0'), 'i': rgb('6e4274'), 'p': rgb('f7a9c5'), 'P': rgb('e8789f'),
    }
    grid(STAND, palette).save(OUT / 'conductor.png')


if __name__ == '__main__':
    track()
    stand()
    print('wrote', OUT / 'track.png', 'and', OUT / 'conductor.png')
