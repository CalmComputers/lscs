"""Writes Puzzle Set's three sounds as 16-bit mono WAV files beside this script.

Placeholders, synthesized: a soft click for moving and two short tones.
They are short on purpose. The program pitches a one-shot by resampling,
which shortens it as it raises it, so nothing important may sit in the
tail, and each tone has one clear pitch so that steps are heard as steps.

    python make-sounds.py
"""

import math
import os
import random
import struct
import wave

RATE = 44100

# Every level below is multiplied by this: 6 dB down from the first
# version, which was too loud beside speech.
TRIM = 10 ** (-6 / 20)


def write(name, samples, level=0.8):
    level *= TRIM
    peak = max(abs(s) for s in samples) or 1.0
    path = os.path.join(os.path.dirname(os.path.abspath(__file__)), name)
    with wave.open(path, "wb") as out:
        out.setnchannels(1)
        out.setsampwidth(2)
        out.setframerate(RATE)
        out.writeframes(b"".join(
            struct.pack("<h", int(32767 * level * s / peak)) for s in samples))


def tone(frequency, seconds, harmonics, decay, attack=0.004):
    """A sum of harmonics (number, level) under a quick linear attack
    and an exponential decay with the given time constant."""
    samples = []
    for i in range(int(RATE * seconds)):
        t = i / RATE
        envelope = min(t / attack, 1.0) * math.exp(-t / decay)
        # A short linear fade at the very end, so the cut is not a click.
        envelope *= min((seconds - t) / 0.01, 1.0)
        samples.append(envelope * sum(
            level * math.sin(2 * math.pi * frequency * number * t)
            for number, level in harmonics))
    return samples


def click():
    """Low-passed noise, a few milliseconds of it: soft, with no pitch
    of its own to clash with the tones."""
    noise = random.Random(1)
    samples, state = [], 0.0
    for i in range(int(RATE * 0.03)):
        t = i / RATE
        state += 0.25 * (noise.uniform(-1, 1) - state)
        samples.append(state * math.exp(-t / 0.004))
    return samples


# E5, mostly fundamental: bright and round.
write("success.wav", tone(659.26, 0.22, [(1, 1.0), (2, 0.3), (3, 0.1)], 0.07))
# A3 with odd harmonics: hollow and low, unmistakably the other one.
write("fail.wav", tone(220.0, 0.28, [(1, 1.0), (3, 0.5), (5, 0.3), (7, 0.15)], 0.10))
write("move.wav", click(), level=0.35)
