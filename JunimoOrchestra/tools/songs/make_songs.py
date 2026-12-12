"""The songs the mod ships for its conductor stand: assets/midi/*.mid, all public-domain music.

    python3 make_songs.py

    Fur Elise, bars 1-8 (Beethoven)                piano, a hand a track
    Arabesque No. 1, bars 1-5 (Debussy)            harp and piano
    Eine kleine Nachtmusik, bars 1-8 (Mozart)      two violins, viola, cello, bass
    Twinkle Twinkle Little Star                    music box, piano, bass and drums (our own arrangement)

The Debussy and Mozart notes are the showcase farm's (../showcase: Mutopia Project public-domain editions).
"""
import re
from fractions import Fraction
from pathlib import Path

import mido

HERE = Path(__file__).resolve().parent
OUT = HERE.parent.parent / 'assets' / 'midi'
SHOWCASE = HERE.parent / 'showcase'
PPQ = 480


def save(name, bpm, parts, signature=(4, 4)):
    """parts: (track name, channel, program, volume, pan, [(start, length, key, velocity)] in quarter notes)."""
    mid = mido.MidiFile(type=1, ticks_per_beat=PPQ)
    conductor = mido.MidiTrack()
    conductor.append(mido.MetaMessage('set_tempo', tempo=mido.bpm2tempo(bpm)))
    conductor.append(mido.MetaMessage('time_signature', numerator=signature[0], denominator=signature[1]))
    mid.tracks.append(conductor)
    for title, channel, program, volume, pan, notes in parts:
        events = [(0, 0, mido.Message('program_change', channel=channel, program=program)),
                  (0, 0, mido.Message('control_change', channel=channel, control=7, value=volume)),
                  (0, 0, mido.Message('control_change', channel=channel, control=10, value=pan))]
        for start, length, key, velocity in notes:
            on, off = round(start * PPQ), round((start + length) * PPQ)
            events.append((on, 2, mido.Message('note_on', channel=channel, note=key, velocity=velocity)))
            events.append((max(off, on + 30), 1, mido.Message('note_off', channel=channel, note=key, velocity=0)))
        track = mido.MidiTrack([mido.MetaMessage('track_name', name=title)])
        at = 0
        for tick, _, message in sorted(events, key=lambda e: (e[0], e[1])):
            track.append(message.copy(time=tick - at))
            at = tick
        mid.tracks.append(track)
    mid.save(OUT / f'{name}.mid')


def elise():
    s = Fraction(1, 4)       # a sixteenth
    right, left = [], []

    def run(at, pitches):
        right.extend(((at + i) * s, s, p, 74) for i, p in enumerate(pitches))

    def arpeggio(at, top, bass, lh, rh):
        right.append((at * s, 2 * s, top, 80))
        left.append((at * s, 6 * s, bass, 62))
        left.extend(((at + i) * s, (6 - i) * s, p, 56) for i, p in enumerate(lh, 1))
        right.extend(((at + i) * s, (6 - i) * s, p, 70) for i, p in enumerate(rh, 3))

    E2, E3, GS3, A2, A3, C4, E4, GS4, A4, B4, C5, D5, DS5, E5 = 40, 52, 56, 45, 57, 60, 64, 68, 69, 71, 72, 74, 75, 76
    run(0, [E5, DS5])
    run(2, [E5, DS5, E5, B4, D5, C5])
    arpeggio(8, A4, A2, [E3, A3], [C4, E4, A4])
    arpeggio(14, B4, E2, [E3, GS3], [E4, GS4, B4])
    arpeggio(20, C5, A2, [E3, A3], [E4, E5, DS5])
    run(26, [E5, DS5, E5, B4, D5, C5])
    arpeggio(32, A4, A2, [E3, A3], [C4, E4, A4])
    arpeggio(38, B4, E2, [E3, GS3], [E4, C5, B4])
    right.append((44 * s, 12 * s, A4, 76))
    left.extend([(44 * s, 12 * s, A2, 60), (45 * s, 11 * s, E3, 54), (46 * s, 10 * s, A3, 54)])
    save('Fur Elise', 70, [('Melody', 0, 0, 108, 74, right), ('Left hand', 1, 0, 100, 54, left)], (3, 8))


def arabesque():
    hands = {'R': [], 'L': []}
    for line in open(SHOWCASE / 'arabesque.txt'):
        if line.startswith('#') or not line.strip():
            continue
        hand, pitch, start, length = line.split()
        start, length = Fraction(start), Fraction(length)
        velocity = [66, 66, 70, 78, 82][int(start) // 4] + (6 if hand == 'R' else -4)
        hands[hand].append((start, length, int(pitch), velocity))
    hands['R'].extend((20 + Fraction(i * 50, PPQ), 4, p, 70) for i, p in enumerate([64, 68, 71, 76, 80]))
    hands['L'].extend((20, 4, p, v) for p, v in ((40, 62), (47, 56), (52, 54)))
    save('Arabesque No.1', 76, [('Melody', 0, 46, 118, 74, hands['R']), ('Piano', 1, 0, 100, 54, hands['L'])])


def nachtmusik():
    parts, current = {}, None
    for line in open(SHOWCASE / 'nachtmusik.txt', encoding='utf-8'):
        m = re.match(r'=== (.+?)\s+\(MIDI track', line)
        if m:
            current = parts.setdefault(m.group(1), [])
            continue
        m = re.match(r'\s+(\d+)\s+([\d/]+)\s+(\S+)\s+(\S+)\s+([\d/]+)\s*(.*)', line)
        if current is None or not m or m.group(3) == '-':
            continue
        bar, beat, midi, _, dur, note = m.groups()
        start, length = (int(bar) - 1) * 4 + Fraction(beat), Fraction(dur)
        pitches = [int(p) for p in midi.split('+')]
        if ':16' in note:
            current.extend((start + Fraction(i, 4), pitches, Fraction(1, 4)) for i in range(int(length * 4)))
        else:
            current.append((start, pitches, length))
    cello = next(v for k, v in parts.items() if k.startswith('Violoncello'))

    def line_of(notes, transpose, loud, final):
        out = []
        for start, pitches, length in notes:
            if start >= 32:
                continue
            held = length * (Fraction(7, 10) if length <= 1 else Fraction(9, 10))
            out.extend((start, held, p + transpose, loud - (14 if length <= Fraction(1, 4) else 0)) for p in pitches)
        out.extend((32, 3, p, loud) for p in final)
        return out

    save('Eine kleine Nachtmusik', 140, [
        ('Melody', 0, 40, 112, 40, line_of(parts['Violin I'], 0, 100, (79,))),
        ('Violin II', 1, 40, 100, 54, line_of(parts['Violin II'], 0, 92, (71, 74))),
        ('Viola', 2, 41, 104, 76, line_of(parts['Viola'], 0, 92, (67,))),
        ('Cello', 3, 42, 108, 86, line_of(cello, 0, 96, (55,))),
        ('Bass', 4, 43, 112, 70, line_of(cello, -12, 96, (43,))),
    ])


def twinkle():
    tune = [('C C G G A A G', 'C C F C'), ('F F E E D D C', 'F C G C'), ('G G F F E E D', 'C F C G'),
            ('G G F F E E D', 'C F C G'), ('C C G G A A G', 'C C F C'), ('F F E E D D C', 'F C G C')]
    keys = {'C': 0, 'D': 2, 'E': 4, 'F': 5, 'G': 7, 'A': 9}
    chords = {'C': (60, 64, 67), 'F': (60, 65, 69), 'G': (59, 62, 67)}
    melody, piano, bass, drums = [], [], [], []
    for i, (notes, harmony) in enumerate(tune):
        start = i * 8
        names = notes.split()
        for j, n in enumerate(names):
            melody.append((start + j, 2 if j == 6 else 1, 72 + keys[n], 92))
        for j, chord in enumerate(harmony.split()):
            at = start + j * 2
            piano.extend((at + 1, Fraction(3, 4), p, 56) for p in chords[chord])
            root = 36 + keys[chord]
            bass.extend([(at, 1, root, 84), (at + 1, Fraction(3, 4), root + 7, 70)])
        for beat in range(8):
            drums.append((start + beat, Fraction(1, 4), 36 if beat % 2 == 0 else 38, 78 if beat % 2 == 0 else 62))
            drums.extend((start + beat + Fraction(half, 2), Fraction(1, 4), 42, 46) for half in range(2))
    for part in (melody, piano, bass):
        part.extend((48, 3, p, 80) for p in {id(melody): (84,), id(piano): (60, 64, 67), id(bass): (36,)}[id(part)])
    drums.extend([(48, 1, 36, 88), (48, 2, 49, 70)])
    save('Twinkle Twinkle', 108, [('Melody', 0, 10, 110, 64, melody), ('Piano', 1, 0, 88, 48, piano),
                                  ('Bass', 2, 33, 100, 64, bass), ('Drums', 9, 0, 92, 64, drums)])


if __name__ == '__main__':
    OUT.mkdir(parents=True, exist_ok=True)
    elise()
    arabesque()
    nachtmusik()
    twinkle()
    for f in sorted(OUT.glob('*.mid')):
        print(f.name, f'{mido.MidiFile(f).length:.1f}s', f.stat().st_size, 'bytes')
