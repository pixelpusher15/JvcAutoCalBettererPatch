using System;
using System.Collections.Generic;
using System.Linq;

namespace ArgyllSensorBridge
{
    /// <summary>
    /// The maths of <see cref="ResultFix"/>'s color step, with no projector or meter in it.
    ///
    /// The projector turns the light it's asked for (XYZ) into panel drive with one matrix, M2. AutoCal measures one M2 at
    /// each of four laser levels, and the projector mixes two of them for the level in use. AutoCal never checks the mix.
    /// If the result is A times what was asked for, asking for T = 1/A times as much gives the right light, and M2 x T is
    /// the matrix that does it. Only the ones in use at the LD Powers that were corrected change (see
    /// <see cref="Fit"/>): at the levels AutoCal measured, its own matrices are right.
    /// </summary>
    internal static class ColorMath
    {
        /// <summary>The patches measured, at full level: red, green, blue, cyan, magenta, yellow, white.</summary>
        public static readonly int[][] Patches =
        {
            new[] { 1, 0, 0 }, new[] { 0, 1, 0 }, new[] { 0, 0, 1 }, new[] { 0, 1, 1 }, new[] { 1, 0, 1 }, new[] { 1, 1, 0 }, new[] { 1, 1, 1 }
        };
        public const int White = 6;

        public const double D65X = 0.3127, D65Y = 0.3290;

        /// <summary>
        /// The most any entry of a whole correction may change, apart from what another white than D65 needs. AutoCal's own
        /// miss takes about 0.07 on an NZ500.
        /// </summary>
        private const double MostChange = 0.15;

        /// <summary>
        /// How far an entry of the matrix in use may be from a mix of two stored ones. The right two come within 0.7 of
        /// 1/4096 on an NZ500, any others miss by 150 or more.
        /// </summary>
        private const double MostOff = 8 / 4096.0;

        /// <summary>
        /// How much <see cref="Fit"/> holds on to the stored matrices. At 0.002, one LD Power gets over 99% of its correction,
        /// and so do two, except where they need opposite things from the same two matrices: about 98% there for 100 and 67.
        /// </summary>
        private const double KeepClose = 0.002;

        /// <summary>
        /// BT.709's red, green and blue as XYZ columns that add up to a white of the given x, y with a Y of 1. Throws if they
        /// can't make that white.
        /// </summary>
        public static double[,] Bt709(double whiteX, double whiteY)
        {
            var c = new[] { Xyz(0.64, 0.33), Xyz(0.30, 0.60), Xyz(0.15, 0.06) };
            var m = new double[3, 3];
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < 3; j++) m[i, j] = c[j][i];
            var k = Mul(GreyMath.Invert(m), Xyz(whiteX, whiteY));
            if (!(k.Min() > 0)) throw new InvalidOperationException("the custom white is outside BT.709");
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < 3; j++) m[i, j] *= k[j];
            return m;
        }

        /// <summary>The error of each patch (ΔE ITP) against the target, at the brightness of the measured white.</summary>
        public static double[] Errors(double[][] measured, double[,] target)
        {
            var y = measured[White][1];
            return Patches.Select((p, i) => GreyMath.DeltaE(measured[i], Scale(Light(target, p), y))).ToArray();
        }

        /// <summary>The T that brings every patch as close to the target as it gets, without asking any panel for more than now.</summary>
        /// <param name="m2">The matrix in use.</param>
        /// <param name="m1">What feeds it: the light asked for at full level, as columns.</param>
        /// <param name="asked">The picture's own red, green and blue (D65).</param>
        /// <param name="target">Where they should land. The same as <paramref name="asked"/>, unless another white was picked.</param>
        public static double[,] Solve(double[][] measured, double[,] m2, double[,] m1, double[,] asked, double[,] target)
        {
            var y = measured[White][1];
            if (!(y > 0)) throw new InvalidOperationException("100% white reads no light");
            var shown = new double[3, 3];
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < 3; j++) shown[i, j] = measured[j][i];
            var a = Mul(shown, GreyMath.Invert(Scale(asked, y)));
            // Colors don't add up perfectly: what's left over stays as it was measured.
            var rest = Patches.Select((p, i) => Sub(measured[i], Light(shown, p))).ToArray();
            var ask = Patches.Select(p => Scale(Light(asked, p), y)).ToArray();
            var goal = Patches.Select(p => Scale(Light(target, p), y)).ToArray();

            var peak = Peak(m2, m1);
            var t = Mul(GreyMath.Invert(a), Mul(target, GreyMath.Invert(asked)));
            double bright = 1;
            for (int round = 0; round < 40; round++)
            {
                var from = Miss(a, t, ask, rest, goal, bright);
                var slope = new double[from.Length, 9];
                const double step = 1e-5;
                for (int k = 0; k < 9; k++)
                {
                    var moved = (double[,])t.Clone();
                    moved[k / 3, k % 3] += step;
                    var to = Miss(a, moved, ask, rest, goal, bright);
                    for (int r = 0; r < from.Length; r++) slope[r, k] = (to[r] - from[r]) / step;
                }
                var d = LeastSquares(slope, from);
                for (int k = 0; k < 9; k++) t[k / 3, k % 3] -= d[k];
                // The panel that is already fully open can't give more, so everything comes down together.
                var fit = peak / Peak(Mul(m2, t), m1);
                bright *= fit;
                t = Scale(t, fit);
            }
            return t;
        }

        /// <summary>Throws if a whole correction changes more than AutoCal could have missed by: then the readings are wrong.</summary>
        /// <param name="toWhite">The part of it that moves the white on purpose (see <see cref="ToWhite"/>).</param>
        public static void CheckSize(double[,] correction, double[,] toWhite)
        {
            var miss = Mul(correction, GreyMath.Invert(toWhite));
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < 3; j++)
                    if (!(Math.Abs(miss[i, j] - (i == j ? 1 : 0)) <= MostChange))
                        throw new InvalidOperationException("the colors are too far off to correct");
        }

        /// <summary>What moves a matrix from the picture's own white to the target's, with its strongest panel as open as before.</summary>
        public static double[,] ToWhite(double[,] m2, double[,] m1, double[,] asked, double[,] target)
        {
            var w = Mul(target, GreyMath.Invert(asked));
            return Scale(w, Peak(m2, m1) / Peak(Mul(m2, w), m1));
        }

        /// <summary>The highest drive any panel gets at 100% white. The projector scales it to fully open.</summary>
        internal static double Peak(double[,] m2, double[,] m1)
        {
            var m = Mul(m2, m1);
            return Enumerable.Range(0, 3).Max(i => m[i, 0] + m[i, 1] + m[i, 2]);
        }

        private static double[] Miss(double[,] a, double[,] t, double[][] ask, double[][] rest, double[][] goal, double bright)
        {
            var at = Mul(a, t);
            var e = new List<double>();
            for (int i = 0; i < ask.Length; i++)
            {
                var got = GreyMath.Itp(Add(Mul(at, ask[i]), rest[i]));
                var want = GreyMath.Itp(Scale(goal[i], bright));
                for (int k = 0; k < 3; k++) e.Add(720 * (got[k] - want[k]));
            }
            return e.ToArray();
        }

        /// <summary>The x that makes m·x closest to v.</summary>
        internal static double[] LeastSquares(double[,] m, double[] v)
        {
            int rows = m.GetLength(0), n = m.GetLength(1);
            var s = new double[n, n + 1];
            for (int i = 0; i < n; i++)
                for (int r = 0; r < rows; r++)
                {
                    for (int j = 0; j < n; j++) s[i, j] += m[r, i] * m[r, j];
                    s[i, n] += m[r, i] * v[r];
                }
            for (int i = 0; i < n; i++)
            {
                int best = i;
                for (int r = i + 1; r < n; r++) if (Math.Abs(s[r, i]) > Math.Abs(s[best, i])) best = r;
                if (!(Math.Abs(s[best, i]) > 1e-12)) throw new InvalidOperationException("the color readings don't make sense");
                for (int j = 0; j <= n; j++) { var h = s[i, j]; s[i, j] = s[best, j]; s[best, j] = h; }
                for (int r = 0; r < n; r++)
                {
                    if (r == i) continue;
                    var f = s[r, i] / s[i, i];
                    for (int j = i; j <= n; j++) s[r, j] -= f * s[i, j];
                }
            }
            return Enumerable.Range(0, n).Select(i => s[i, n] / s[i, i]).ToArray();
        }

        // ---------- the four stored matrices ----------

        /// <summary>
        /// How much of each stored matrix is in the one in use. The projector draws a straight line through two neighboring
        /// laser levels, and goes past the end of it above the brightest one. On an NZ500 (read back Dec 27) the levels are at
        /// LD Power 67, 33, 0 and -33, so the last is never used: LD Power 60 takes 0.80 and 0.20 of the first two, 15 takes
        /// 0.47 and 0.53 of the second and third, and 100 takes 1.73 of the first minus 0.73 of the second.
        /// </summary>
        public static double[] Shares(double[][,] stored, double[,] inUse)
        {
            double[] best = null;
            var least = MostOff;
            for (int i = 0; i + 1 < stored.Length; i++)
            {
                double along = 0, length = 0, off = 0;
                for (int k = 0; k < 9; k++)
                {
                    double step = stored[i + 1][k / 3, k % 3] - stored[i][k / 3, k % 3];
                    along += (inUse[k / 3, k % 3] - stored[i][k / 3, k % 3]) * step;
                    length += step * step;
                }
                if (!(length > 0)) continue;
                var t = along / length;
                if (!(t > -1.5 && t < 2.5)) continue; // Nowhere near these two levels.
                for (int k = 0; k < 9; k++)
                    off = Math.Max(off, Math.Abs((1 - t) * stored[i][k / 3, k % 3] + t * stored[i + 1][k / 3, k % 3] - inUse[k / 3, k % 3]));
                if (!(off < least)) continue;
                least = off;
                best = new double[stored.Length];
                best[i] = 1 - t;
                best[i + 1] = t;
            }
            return best ?? throw new InvalidOperationException("the colors in use don't match the ones AutoCal stored");
        }

        /// <summary>The matrix the projector mixes from the stored ones.</summary>
        public static double[,] Mix(double[][,] stored, double[] shares)
        {
            var use = new double[3, 3];
            for (int i = 0; i < stored.Length; i++) use = Add(use, Scale(stored[i], shares[i]));
            return use;
        }

        /// <summary>LD Power of the four laser levels the projector stores a matrix for. The last is below 0.</summary>
        internal static readonly double[] StoredAt = { 67, 33, 0, -33 };

        /// <summary>
        /// The stored matrices of the levels that weren't measured, worked out from the ones that were: what each measured one
        /// had to be multiplied by, on a straight line between the two around it. Only needed when one was skipped or couldn't
        /// be shown. Outside the measured range nothing is assumed.
        /// </summary>
        /// <param name="own">AutoCal's own stored matrices.</param>
        /// <param name="outside">The ones to use outside the measured range.</param>
        /// <param name="ldPowers">Where was measured.</param>
        /// <param name="changes">What AutoCal's own mix had to be multiplied by there.</param>
        public static double[][,] FillIn(double[][,] own, double[][,] outside, double[,] m1, double[] ldPowers, double[][,] changes)
        {
            var order = Enumerable.Range(0, ldPowers.Length).OrderBy(i => ldPowers[i]).ToArray();
            return own.Select((m, k) =>
            {
                int hi = Array.FindIndex(order, i => ldPowers[i] >= StoredAt[k]);
                if (hi < 0 || hi == 0 && ldPowers[order[0]] > StoredAt[k]) return outside[k];
                int a = order[Math.Max(0, hi - 1)], b = order[hi];
                var t = a == b ? 0 : (StoredAt[k] - ldPowers[a]) / (ldPowers[b] - ldPowers[a]);
                var filled = Mul(m, Add(Scale(changes[a], 1 - t), Scale(changes[b], t)));
                return Scale(filled, Peak(m, m1) / Peak(filled, m1)); // As strong as AutoCal's.
            }).ToArray();
        }

        /// <summary>
        /// The stored matrices that bring the one in use as close as they can to what is wanted at every LD Power given, with
        /// little change. Stored ones that no given LD Power uses stay as they are. One LD Power, or two that don't mix the
        /// same two levels the same way, come out as wanted. With more, two stored matrices have to serve all of them.
        /// </summary>
        /// <param name="shares">For each LD Power, how much of each stored matrix is in the one in use.</param>
        /// <param name="want">For each LD Power, the matrix that should be in use.</param>
        public static double[][,] Fit(double[][,] stored, double[][] shares, double[][,] want)
        {
            int rows = shares.Length, n = stored.Length;
            var m = new double[rows + n, n];
            for (int r = 0; r < rows; r++)
                for (int i = 0; i < n; i++) m[r, i] = shares[r][i];
            for (int i = 0; i < n; i++) m[rows + i, i] = Math.Sqrt(KeepClose);
            var now = shares.Select(s => Mix(stored, s)).ToArray();
            var fitted = stored.Select(s => (double[,])s.Clone()).ToArray();
            for (int k = 0; k < 9; k++)
            {
                var miss = new double[rows + n];
                for (int r = 0; r < rows; r++) miss[r] = want[r][k / 3, k % 3] - now[r][k / 3, k % 3];
                var change = LeastSquares(m, miss);
                for (int i = 0; i < n; i++) fitted[i][k / 3, k % 3] += change[i];
            }
            return fitted;
        }

        /// <summary>
        /// How much light a patch asks each panel channel for. 1 is the strongest channel in white. Full red also takes a little
        /// green and blue, from the dark end of their gamma.
        /// </summary>
        public static double[] Asks(double[,] m2, double[,] asked, int[] patch)
        {
            var m = Mul(m2, asked);
            return Mul(Scale(m, 1 / Mul(m, new double[] { 1, 1, 1 }).Max()), patch.Select(on => (double)on).ToArray());
        }

        /// <summary>What the patches would have read with another matrix in use, from readings taken with this one.</summary>
        public static double[][] Predict(double[][] measured, double[,] with, double[,] other, double[,] asked)
        {
            var shown = new double[3, 3];
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < 3; j++) shown[i, j] = measured[j][i];
            var then = Mul(Mul(shown, GreyMath.Invert(asked)), Mul(GreyMath.Invert(with), Mul(other, asked)));
            return Patches.Select((p, i) => Add(Light(then, p), Sub(measured[i], Light(shown, p)))).ToArray();
        }

        // ---------- the projector's matrix format: 9 signed 16-bit values, row by row ----------

        public static double[,] FromWords(ushort[] w, int at, double one)
        {
            var m = new double[3, 3];
            for (int k = 0; k < 9; k++) m[k / 3, k % 3] = (short)w[at + k] / one;
            return m;
        }

        public static ushort[] ToWords(double[,] m, double one)
        {
            var w = new ushort[9];
            for (int k = 0; k < 9; k++)
            {
                var v = Math.Round(m[k / 3, k % 3] * one);
                if (!(v >= short.MinValue && v <= short.MaxValue)) throw new InvalidOperationException("the corrected colors don't fit the projector's format");
                w[k] = (ushort)(short)v;
            }
            return w;
        }

        // ---------- small helpers ----------

        private static double[] Xyz(double x, double y) => new[] { x / y, 1, (1 - x - y) / y };
        private static double[] Light(double[,] m, int[] rgb) => Mul(m, new double[] { rgb[0], rgb[1], rgb[2] });
        internal static double[,] Mul(double[,] a, double[,] b)
        {
            var m = new double[3, 3];
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < 3; j++) m[i, j] = a[i, 0] * b[0, j] + a[i, 1] * b[1, j] + a[i, 2] * b[2, j];
            return m;
        }
        private static double[] Mul(double[,] m, double[] v) => GreyMath.Multiply(m, v);
        private static double[] Add(double[] a, double[] b) => new[] { a[0] + b[0], a[1] + b[1], a[2] + b[2] };
        private static double[] Sub(double[] a, double[] b) => GreyMath.Subtract(a, b);
        private static double[,] Add(double[,] a, double[,] b)
        {
            var m = new double[3, 3];
            for (int i = 0; i < 9; i++) m[i / 3, i % 3] = a[i / 3, i % 3] + b[i / 3, i % 3];
            return m;
        }
        private static double[] Scale(double[] a, double k) => new[] { a[0] * k, a[1] * k, a[2] * k };
        private static double[,] Scale(double[,] a, double k)
        {
            var m = new double[3, 3];
            for (int i = 0; i < 9; i++) m[i / 3, i % 3] = a[i / 3, i % 3] * k;
            return m;
        }
    }
}
