"""Shadow-lift check: does Dark Boost ever darken the shadows?

Mirrors GammaRampService.BuildRamp so the numbers match the shipped code.
"""
import math

LUM = (0.2126, 0.7152, 0.0722)


def lum(c):
    return sum(w * v for w, v in zip(LUM, c))


def build(gamma, boost, black, tint=(1.0, 1.0, 1.0)):
    exponent = 1.0 / max(0.1, min(10.0, gamma))
    out = []
    for i in range(256):
        v = i / 255.0
        shaped = math.pow(v, exponent) * boost
        shaped = black + shaped * (1.0 - black)
        out.append([min(1.0, max(0.0, shaped * t)) for t in tint])
    return out


def row(label, black):
    ramp = build(2.25, 1.10, black)
    print(f"{label:>14}  dunkel 2% = {lum(ramp[5]):.3f}   dunkel 5% = {lum(ramp[13]):.3f}"
          f"   mittel 50% = {lum(ramp[128]):.3f}")


original = build(1.0, 1.0, 0.0)
print("Original        dunkel 2% = "
      f"{lum(original[5]):.3f}   dunkel 5% = {lum(original[13]):.3f}"
      f"   mittel 50% = {lum(original[128]):.3f}")
print()

for black in (0.0, 0.10, 0.25, 0.40, 0.50):
    row(f"black {black:+.2f}", black)
