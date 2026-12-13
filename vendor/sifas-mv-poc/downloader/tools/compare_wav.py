"""Compares 16-bit PCM wavs: header fields, length, sample diff stats. Usage: python -I compare_wav.py <ref.wav> <test.wav> [...pairs]"""
import sys
import numpy as np


def load(p):
    b = open(p, "rb").read()
    assert b[:4] == b"RIFF" and b[8:12] == b"WAVE"
    hdr = b[:44]
    ch, rate, bits = int.from_bytes(b[22:24], "little"), int.from_bytes(b[24:28], "little"), int.from_bytes(b[34:36], "little")
    n = int.from_bytes(b[40:44], "little")
    return hdr, ch, rate, bits, np.frombuffer(b[44:44 + n], dtype="<i2")


args = sys.argv[1:]
for ref, test in zip(args[::2], args[1::2]):
    h1, c1, r1, b1, s1 = load(ref); h2, c2, r2, b2, s2 = load(test)
    d = s1.astype(np.int32)[:min(len(s1), len(s2))] - s2.astype(np.int32)[:min(len(s1), len(s2))]
    print(f"{test}: header {'identical' if h1 == h2 else 'DIFFERS'}, ch {c1}/{c2}, rate {r1}/{r2}, bits {b1}/{b2}, "
          f"samples {len(s1)}/{len(s2)}, identical {np.count_nonzero(d == 0)}/{len(d)} ({100*np.count_nonzero(d == 0)/max(len(d),1):.4f}%), "
          f"max |diff| {int(np.abs(d).max()) if len(d) else 0}, mean |diff| {float(np.abs(d).mean()) if len(d) else 0:.6f}")
