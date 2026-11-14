"""Where can Dark Boost still darken? Mirrors the current BuildRamp."""
import math

def build(gamma, boost, black=0.0, tint=(1.0, 1.0, 1.0)):
    exp = 1.0 / max(0.1, min(10.0, gamma))
    out = []
    for i in range(256):
        v = i / 255.0
        s = math.pow(v, exp) * boost
        s = black + s * (1.0 - black)
        out.append([min(1.0, max(0.0, s * t)) for t in tint])
    return out

print("Fall 1: Gamma-Regler unter 1.0 (Fine Tune), Boost aktiv")
for base in (0.5, 0.8, 1.0):
    g = base * 1.25                      # Stärke 1: GammaBoost = 1.25
    r = build(g, 1.02)
    print(f"  base gamma {base}: effektiv {g:.2f} -> dunkel 5% = {r[13][0]:.3f} (Original 0.05)")

print()
print("Fall 2: Tint senkt einen Kanal (Stärke 1, weisser Grundton)")
for name, tint in (("White", (1,1,1)), ("Amber", (1.0, 0.977, 0.655)), ("Green", (0.783, 1.087, 0.783))):
    r = build(1.25, 1.02, 0.0, tint)
    print(f"  {name:6s}: blau bei 20% = {r[51][2]:.3f} (Original 0.20)  rot = {r[51][0]:.3f}")
