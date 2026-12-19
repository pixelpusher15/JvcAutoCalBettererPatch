"""Decode an AutoCal 14 calibration backup (.cbd) for the NZ500/NZ700 (LEO3 / SCORPIO).

Layout (FileIO_Library.FileIO.SaveCaribData, AutoCal 14 v2.0):
  128 bytes      header
  3 x 4096 bytes low bytes of the per-channel gamma tables p1Red, p1Green, p1Blue
  3 x 4096 bytes high bytes of the same tables (values 0..65535 = panel drive)
  2 x 36 bytes   colour matrices M2, 4 laser-current banks x 9, low bytes then high bytes, signed / 4096
  2 x 9 bytes    the "free point" matrix (zeros on the NZ500)

Gamma table index -> linear light (AppControl.initTargetLUT_ZEUS):
  i <= 2048 : L = i / 262144                     (0 .. 0.78 %, fine steps)
  i >  2048 : L = ((i - 2111) * 32 + 2048) / 65536 (0.1 % .. 100 %, steps of 32/65536)
Each entry is the drive at which that channel's measured output (normalised to its own maximum) reaches L.

Usage: python -I decode_cbd.py file.cbd [--csv out.csv]
"""
import sys


def light(i):
    return i / 262144 if i <= 2048 else ((i - 2111) * 32 + 2048) / 65536


def load(path):
    b = open(path, "rb").read()
    o = 128
    tabs = [[b[o + c * 4096 + i] + 256 * b[o + (3 + c) * 4096 + i] for i in range(4096)] for c in range(3)]
    o = 128 + 6 * 4096
    raw = [b[o + i] + 256 * b[o + 36 + i] for i in range(36)]
    m2 = [[(v - 65536 if v > 32767 else v) / 4096 for v in raw[9 * k:9 * k + 9]] for k in range(4)]
    return b[:128], tabs, m2


def main():
    path = sys.argv[1]
    _, tabs, m2 = load(path)
    print(path)
    print("  linear light   R drive   G drive   B drive")
    for i in [0, 256, 512, 1024, 2048, 2111, 2200, 2400, 2700, 3100, 3500, 3900, 4095]:
        print("  %8.4f%%   %7.4f   %7.4f   %7.4f" % (light(i) * 100, *(t[i] / 65535 for t in tabs)))
    for k, m in enumerate(m2, 1):
        print("  M2 bank %d: [%s]" % (k, " ".join("%.4f" % v for v in m)))
    if "--csv" in sys.argv:
        out = sys.argv[sys.argv.index("--csv") + 1]
        with open(out, "w") as f:
            f.write("index,linear_light,R,G,B\n")
            for i in range(4096):
                f.write("%d,%.8f,%d,%d,%d\n" % (i, light(i), tabs[0][i], tabs[1][i], tabs[2][i]))
        print("  wrote", out)


if __name__ == "__main__":
    main()
