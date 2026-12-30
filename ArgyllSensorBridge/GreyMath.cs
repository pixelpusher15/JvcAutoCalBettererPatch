using System;
using System.Collections.Generic;
using System.Linq;

namespace ArgyllSensorBridge
{
    /// <summary>
    /// The model behind <see cref="ResultFix"/>'s grey step, with no projector or meter in it. For a signal v the projector shows
    ///
    ///     light = panel(table(share x decode(v)))     for red, green and blue each
    ///
    /// The panel's own curve doesn't change when the table or the colors do, so every reading adds to one picture of it and
    /// none has to be repeated after a change. Two things AutoCal leaves out make its dark greys wrong:
    ///
    /// Below its first gamma step it lets a spline guess the curve, which is really a power law.
    /// Near black the projector doesn't decode with the gamma that is set but along a straight line, so 1% to 3% grey ask
    /// for more light than AutoCal's tables are made for.
    ///
    /// Eight sweeps of an NZ500 with six different tables fit this to within the meter's own steps (Dec 22, 2026).
    /// The fit starts from AutoCal's table and what is known about the panel, and lets readings move it as far as they are sure.
    /// </summary>
    internal sealed class GreyFit
    {
        /// <summary>Table entries at or above this signal stay AutoCal's; the change fades in below it, so 100% white never moves.</summary>
        public const double FadeEnd = 0.98;
        private const double FadeOver = 0.06;

        /// <summary>Slope of light against drive (both as logs) below the first gamma step.</summary>
        private const double DarkSlope = 2.44;
        /// <summary>How unsure that slope is, and how far the curve may wander from AutoCal's per step of e in drive.</summary>
        private const double SlopeUnsure = 0.13, Wander = 0.035;
        /// <summary>How alike red, green and blue are in each of the two.</summary>
        private const double SlopeShared = 0.8, WanderShared = 0.5;

        /// <summary>Decoding near black at gamma 2.4: light asked for = this x signal. Measured on an NZ500.</summary>
        private const double Line24 = 0.0092;

        /// <summary>The meter's smallest step, as a share of white, or of the black reading where that is more.</summary>
        private const double MeterStep = 5.5e-6, OfBlack = 0.14;
        /// <summary>What a reading can be off by otherwise: below and above 5% light.</summary>
        private const double DarkUnsure = 0.003, BrightUnsure = 0.006;

        /// <summary>
        /// Right after new colors and tables go in, the middle and dark greys can all read 2% to 4% off for a few minutes, then
        /// come back by themselves (Dec 23, 2026: 31% grey 3.6% too dark at first, 0.3% eight minutes later). Readings taken
        /// then may share an error of about this much, full size from a log drive of -2 (14%) down and none at white.
        /// </summary>
        private const double Unsettled = 0.035, UnsettledFrom = -2;

        private const int Points = 1000;
        private const double DarkestDrive = 2e-4;

        private sealed class Reading
        {
            public ushort[][] Tables;
            public double[] Share, Light, Sigma;
            public double Signal;
            /// <summary>Which set of just-after-a-change readings this is from, or 0.</summary>
            public int Look;
        }

        private readonly double[] _x = new double[Points];
        private readonly double[][] _base = new double[3][], _curve = new double[3][];
        private readonly double[,] _native;
        private readonly double[] _black;
        private readonly ushort[][] _own;
        private readonly double _firstStep, _likelyLine, _lineUnsure;
        private readonly List<Reading> _readings = new List<Reading>();

        public double Gamma { get; }

        /// <summary>The straight line near black: light asked for = this x signal.</summary>
        public double Line { get; private set; }

        /// <param name="own">AutoCal's three tables.</param>
        /// <param name="firstStep">The drive of AutoCal's darkest gamma step above black, 0 to 1.</param>
        /// <param name="native">Columns: red, green and blue at full drive in the gamma stage, black subtracted.</param>
        /// <param name="black">The black reading.</param>
        /// <param name="gamma">The projector's gamma setting, e.g. 2.4.</param>
        public GreyFit(ushort[][] own, double firstStep, double[,] native, double[] black, double gamma)
        {
            if (own.Length != 3 || own.Any(o => o == null || o.Length != GreyMath.TableSize))
                throw new InvalidOperationException("unexpected gamma table");
            if (!(firstStep > 0.005 && firstStep < 0.5))
                throw new InvalidOperationException("AutoCal's gamma steps aren't as expected");
            _own = own;
            _native = native;
            _black = black;
            Gamma = gamma;
            _firstStep = Math.Log(firstStep);
            GreyMath.Invert(native); // Refuses primaries that can't be told apart.

            // Only 2.4 was measured. For other settings the line either keeps its slope or meets the curve at the same signal.
            bool measured = Math.Abs(gamma - 2.4) < 0.01;
            _likelyLine = measured ? Line24 : Math.Sqrt(Line24 * Math.Pow(Line24, (gamma - 1) / 1.4));
            _lineUnsure = measured ? 0.25 : 0.45;
            Line = _likelyLine;

            for (int i = 0; i < Points; i++) _x[i] = Math.Log(DarkestDrive) * (1 - i / (Points - 1.0));
            var order = GreyMath.LightOrder(out var light);
            for (int c = 0; c < 3; c++)
            {
                // The table read backwards: the light AutoCal expects at each drive.
                var drive = new List<double>();
                var gives = new List<double>();
                foreach (var entry in order)
                    if (drive.Count == 0 || own[c][entry] > drive[drive.Count - 1])
                    {
                        drive.Add(own[c][entry]);
                        gives.Add(light[entry]);
                    }
                if (drive.Count < 100) throw new InvalidOperationException("unexpected gamma table");
                var d = drive.ToArray();
                var g = gives.ToArray();
                var b = _base[c] = new double[Points];
                int first = Array.FindIndex(_x, x => x >= _firstStep);
                for (int i = first; i < Points; i++)
                    b[i] = Math.Log(Math.Max(GreyMath.Interpolate(d, g, Math.Exp(_x[i]) * ushort.MaxValue), 1e-9));
                for (int i = 0; i < first; i++) b[i] = b[first] + DarkSlope * (_x[i] - _x[first]);
                _curve[c] = (double[])b.Clone();
            }
        }

        private double Decode(double signal, double line)
        {
            var joins = Math.Pow(line, 1 / (Gamma - 1));
            return signal < joins ? line * signal : Math.Pow(signal, Gamma);
        }

        /// <summary>The log drive the tables give channel <paramref name="c"/> for a grey.</summary>
        private static double LogDrive(ushort[][] tables, int c, double ask)
        {
            // Entries 0 to 2048 are fine steps, the rest 1/2048 each (see LightOrder).
            double at = ask <= 2048 / 262144.0 ? ask * 262144 : Math.Min((ask * 65536 - 2048) / 32 + 2111, GreyMath.TableSize - 1);
            int i = Math.Min((int)at, GreyMath.TableSize - 2);
            var drive = tables[c][i] + (at - i) * (tables[c][i + 1] - (double)tables[c][i]);
            return Math.Log(Math.Max(drive / ushort.MaxValue, DarkestDrive));
        }

        /// <summary>Each channel's share of its own maximum in a measured white.</summary>
        public double[] ShareOf(double[] white)
        {
            var share = GreyMath.Multiply(GreyMath.Invert(_native), GreyMath.Subtract(white, _black));
            if (share.Any(s => !(s > 0.05 && s < 1.5)))
                throw new InvalidOperationException("white doesn't match the gamma stage's red, green and blue");
            return share;
        }

        /// <summary>
        /// Adds a grey measured with <paramref name="tables"/> in use, next to its white. Readings with the same
        /// <paramref name="look"/> above 0 were taken together right after a change (see <see cref="Unsettled"/>).
        /// </summary>
        public void Add(ushort[][] tables, double[] white, double signal, double[] reading, int look = 0)
        {
            var light = GreyMath.Subtract(reading, _black);
            var y = white[1] - _black[1];
            var step = Math.Max(MeterStep * y, OfBlack * _black[1]);
            var unsure = light[1] < 0.05 * y ? DarkUnsure : BrightUnsure;
            _readings.Add(new Reading
            {
                Tables = tables,
                Share = ShareOf(white),
                Signal = signal,
                Look = look,
                Light = light,
                Sigma = light.Select(v => Math.Sqrt(step * step + unsure * unsure * v * v)).ToArray()
            });
        }

        /// <summary>Works the panel's curve and the line near black out from everything added so far.</summary>
        public void Update()
        {
            if (_readings.Count == 0) return;
            const int tries = 13;
            const double range = 2.4;
            var score = new double[tries];
            var step = 2 * range * _lineUnsure / (tries - 1);
            double At(double i) => _likelyLine * Math.Exp((i - (tries - 1) / 2.0) * step);
            for (int i = 0; i < tries; i++) score[i] = Solve(At(i), out _, out _);
            int best = Math.Min(Math.Max(Array.IndexOf(score, score.Max()), 1), tries - 2);
            double a = score[best - 1], b = score[best], c = score[best + 1], bend = a - 2 * b + c;
            Line = At(best + (bend < 0 ? GreyMath.Clamp(0.5 * (a - c) / bend, -1, 1) : 0));

            Solve(Line, out var x, out var weight);
            for (int ch = 0; ch < 3; ch++)
            {
                double top = double.NegativeInfinity;
                for (int i = 0; i < Points; i++)
                {
                    double r = 0;
                    for (int j = 0; j < x.Length; j++) r += Alike(_x[i], x[j], ch == j % 3) * weight[j];
                    _curve[ch][i] = top = Math.Max(top + 1e-9, _base[ch][i] + r); // More drive always means more light.
                }
            }
        }

        /// <summary>How much an error at one drive says about the error at another, before any reading.</summary>
        private double Alike(double x, double y, bool sameChannel)
        {
            var wander = Wander * Wander * Math.Min(-x, -y); // None at white, more the further below it.
            var slope = SlopeUnsure * SlopeUnsure * Math.Max(0, _firstStep - x) * Math.Max(0, _firstStep - y);
            return sameChannel ? wander + slope : WanderShared * wander + SlopeShared * slope;
        }

        /// <summary>
        /// The most likely curve for one line near black (Gaussian process regression on the log error of the starting curve,
        /// linearized around the last estimate). Three rows per reading, one per X, Y and Z.
        /// </summary>
        /// <returns>How well that line explains the readings, as a log likelihood.</returns>
        private double Solve(double line, out double[] x, out double[] weight)
        {
            int n = _readings.Count, m = 3 * n;
            x = new double[m];
            var start = new double[m];
            for (int i = 0; i < n; i++)
                for (int c = 0; c < 3; c++)
                {
                    var r = _readings[i];
                    int j = 3 * i + c;
                    x[j] = LogDrive(r.Tables, c, r.Share[c] * Decode(r.Signal, line));
                    start[j] = GreyMath.Interpolate(_x, _base[c], x[j]);
                }
            var prior = new double[m, m];
            for (int i = 0; i < m; i++)
                for (int j = 0; j < m; j++) prior[i, j] = Alike(x[i], x[j], i % 3 == j % 3);

            var error = new double[m];
            double[] w = null, off = null;
            double[,] lower = null;
            weight = new double[m];
            for (int round = 0; round < 4; round++)
            {
                // Row k of reading i sees that reading's three channels: h[k, c] = native x light.
                var h = new double[m, 3];
                off = new double[m];
                for (int i = 0; i < n; i++)
                    for (int k = 0; k < 3; k++)
                    {
                        double got = 0, back = 0;
                        for (int c = 0; c < 3; c++)
                        {
                            var one = h[3 * i + k, c] = _native[k, c] * Math.Exp(start[3 * i + c] + error[3 * i + c]);
                            got += one;
                            back += one * error[3 * i + c];
                        }
                        off[3 * i + k] = _readings[i].Light[k] - got + back;
                    }
                var ph = new double[m, m]; // prior x h'
                for (int i = 0; i < m; i++)
                    for (int j = 0; j < m; j++)
                        for (int c = 0; c < 3; c++) ph[i, j] += prior[i, j / 3 * 3 + c] * h[j, c];
                var unsettled = new double[m];
                for (int i = 0; i < m; i++)
                    for (int c = 0; c < 3; c++)
                        unsettled[i] += h[i, c] * Unsettled * GreyMath.Clamp(x[i / 3 * 3 + c] / UnsettledFrom, 0, 1);
                var s = new double[m, m];
                for (int i = 0; i < m; i++)
                {
                    for (int j = 0; j < m; j++)
                    {
                        for (int c = 0; c < 3; c++) s[i, j] += h[i, c] * ph[i / 3 * 3 + c, j];
                        if (_readings[i / 3].Look > 0 && _readings[i / 3].Look == _readings[j / 3].Look)
                            s[i, j] += unsettled[i] * unsettled[j];
                    }
                    s[i, i] += Sq(_readings[i / 3].Sigma[i % 3]);
                }
                lower = Cholesky(s);
                w = SolveWith(lower, off);
                for (int i = 0; i < m; i++)
                {
                    double e = 0;
                    for (int j = 0; j < m; j++) e += ph[i, j] * w[j];
                    error[i] = GreyMath.Clamp(e, -3, 3);
                    weight[i] = 0;
                    for (int k = 0; k < 3; k++) weight[i] += h[i / 3 * 3 + k, i % 3] * w[i / 3 * 3 + k];
                }
            }
            double fit = -0.5 * Sq(Math.Log(line / _likelyLine) / _lineUnsure);
            for (int i = 0; i < m; i++) fit -= 0.5 * off[i] * w[i] + Math.Log(lower[i, i]);
            return fit;
        }

        /// <summary>
        /// Tables that make every grey land on the gamma. Black, white and everything from <see cref="FadeEnd"/> up stay
        /// exactly AutoCal's.
        /// </summary>
        public ushort[][] Tables(double[] share)
        {
            var order = GreyMath.LightOrder(out var light);
            double joins = Math.Pow(Line, 1 / (Gamma - 1)), joinsAt = Line * joins;
            var result = new ushort[3][];
            for (int c = 0; c < 3; c++)
            {
                var to = (ushort[])_own[c].Clone();
                double highest = 0;
                foreach (var entry in order)
                {
                    var ask = light[entry] / share[c];
                    // The signal that asks for this much light.
                    var signal = ask < joinsAt ? ask / Line : Math.Pow(ask, 1 / Gamma);
                    if (ask > 0 && signal < FadeEnd)
                    {
                        var want = Math.Log(share[c]) + Gamma * Math.Log(signal);
                        var drive = Math.Exp(GreyMath.Interpolate(_curve[c], _x, want)) * ushort.MaxValue;
                        var fade = GreyMath.Clamp((FadeEnd - signal) / FadeOver, 0, 1);
                        to[entry] = (ushort)GreyMath.Clamp(Math.Round(fade * drive + (1 - fade) * _own[c][entry]), 0, ushort.MaxValue);
                        // A brighter entry never gets less than the one below it.
                        if (to[entry] < highest) to[entry] = (ushort)highest;
                    }
                    highest = Math.Max(highest, to[entry]);
                }
                result[c] = to;
            }
            return result;
        }

        /// <summary>
        /// How far red, green and blue are off in a grey, each against its own share of the white, as logs of the light. This
        /// works at any laser level: the panels' own colors hardly change with it.
        /// </summary>
        public double[] Misses(double[] light, double[] white, double signal)
        {
            var split = GreyMath.Invert(_native);
            var grey = GreyMath.Multiply(split, light);
            var full = GreyMath.Multiply(split, white);
            var miss = grey.Select((g, c) => g > 0 && full[c] > 0 ? Math.Log(g / full[c]) - Gamma * Math.Log(signal) : double.NaN).ToArray();
            if (miss.Any(m => !(Math.Abs(m) < 0.5))) throw new InvalidOperationException("the greys at another laser level don't make sense");
            return miss;
        }

        /// <summary>How much more light each channel gives for a grey with <paramref name="to"/> in use instead of <paramref name="from"/>.</summary>
        public double[] Between(ushort[][] from, ushort[][] to, double[] share, double signal) => Enumerable.Range(0, 3).Select(c =>
        {
            var ask = share[c] * Decode(signal, Line);
            return Math.Exp(GreyMath.Interpolate(_x, _curve[c], LogDrive(to, c, ask)) - GreyMath.Interpolate(_x, _curve[c], LogDrive(from, c, ask)));
        }).ToArray();

        /// <summary>A reading, black subtracted, with each channel's light multiplied by <paramref name="by"/>.</summary>
        public double[] Relight(double[] light, double[] by) =>
            GreyMath.Multiply(_native, GreyMath.Multiply(GreyMath.Invert(_native), light).Select((l, c) => l * by[c]).ToArray());

        /// <summary>
        /// The tables with the light of every grey changed as <paramref name="curve"/> says. Like in <see cref="Tables"/>, black
        /// and everything from <see cref="FadeEnd"/> up stay as they are.
        /// </summary>
        public ushort[][] Shared(ushort[][] tables, double[] share, SharedCurve curve)
        {
            var order = GreyMath.LightOrder(out var light);
            return tables.Select((table, c) =>
            {
                var to = (ushort[])table.Clone();
                double highest = 0;
                foreach (var entry in order)
                {
                    var signal = Math.Pow(light[entry] / share[c], 1 / Gamma);
                    if (light[entry] > 0 && signal < FadeEnd && table[entry] > 0)
                    {
                        var gives = GreyMath.Interpolate(_x, _curve[c], Math.Log(Math.Max(table[entry] / (double)ushort.MaxValue, DarkestDrive)));
                        var drive = Math.Exp(GreyMath.Interpolate(_curve[c], _x, gives + Math.Log(curve.At(c, signal))));
                        to[entry] = (ushort)GreyMath.Clamp(Math.Round(drive * ushort.MaxValue), 0, ushort.MaxValue);
                        // A brighter entry never gets less than the one below it.
                        if (to[entry] < highest) to[entry] = (ushort)highest;
                    }
                    highest = Math.Max(highest, to[entry]);
                }
                return to;
            }).ToArray();
        }

        /// <summary>What the meter would read for a grey, black subtracted, with <paramref name="tables"/> in use.</summary>
        public double[] Predict(ushort[][] tables, double[] share, double signal)
        {
            var part = new double[3];
            for (int c = 0; c < 3; c++)
                part[c] = Math.Exp(GreyMath.Interpolate(_x, _curve[c], LogDrive(tables, c, share[c] * Decode(signal, Line))));
            return GreyMath.Multiply(_native, part);
        }

        /// <summary>
        /// ΔE ITP of a grey against the gamma, in the color of the measured white. Light without black. ΔE ITP needs nits, so
        /// when the meter reads lux, white counts as 100.
        /// </summary>
        public double Error(double[] light, double[] white, double signal, bool lux)
        {
            var scale = lux ? 100 / white[1] : 1;
            var target = Math.Pow(signal, Gamma);
            return GreyMath.DeltaE(light.Select(v => v * scale).ToArray(), white.Select(v => v * target * scale).ToArray());
        }

        public double[] WithoutBlack(double[] reading) => GreyMath.Subtract(reading, _black);

        private static double[,] Cholesky(double[,] s)
        {
            int n = s.GetLength(0);
            var l = new double[n, n];
            for (int i = 0; i < n; i++)
                for (int j = 0; j <= i; j++)
                {
                    double v = s[i, j];
                    for (int k = 0; k < j; k++) v -= l[i, k] * l[j, k];
                    if (i == j)
                    {
                        if (!(v > 0)) throw new InvalidOperationException("the grey readings can't be made sense of");
                        l[i, i] = Math.Sqrt(v);
                    }
                    else
                    {
                        l[i, j] = v / l[j, j];
                    }
                }
            return l;
        }

        private static double[] SolveWith(double[,] l, double[] b)
        {
            int n = b.Length;
            var y = new double[n];
            for (int i = 0; i < n; i++)
            {
                y[i] = b[i];
                for (int k = 0; k < i; k++) y[i] -= l[i, k] * y[k];
                y[i] /= l[i, i];
            }
            for (int i = n - 1; i >= 0; i--)
            {
                for (int k = i + 1; k < n; k++) y[i] -= l[k, i] * y[k];
                y[i] /= l[i, i];
            }
            return y;
        }

        private static double Sq(double v) => v * v;
    }

    /// <summary>
    /// One gamma curve that suits every laser level. The projector has only one, and corrected at a single level it leaves the
    /// dark greys of the lower ones 4% to 16% too dark (NZ500). That isn't the picture still settling: at 67 they stand still
    /// at 6% after eight minutes (Dec 29). This is the average of what each level would need. A real fit to all of them at
    /// once comes out no better.
    /// </summary>
    internal sealed class SharedCurve
    {
        /// <summary>The greys read at each level, out of 4095: 44%, 25%, 12%. Only one byte differs, which shows them faster.</summary>
        public static readonly int[] Levels = { 1791, 1023, 511 };
        /// <summary>
        /// The part the level of the calibration has in the curve, and how much the one below LD Power 0 counts. The others
        /// count 1. Half, since calibrated at 100, no grey from 10% to 50% is then much over 3 dE ITP
        /// at 100, 67, 33 or 0. More leaves the greys at 67 and 0 too dark, less makes those at 100 too bright.
        /// </summary>
        public const double Own = 0.5, Lowest = 0.5;
        /// <summary>The most any grey's light may change, as a log.</summary>
        private const double Most = 0.2;

        // Darkest first, white last.
        private readonly double[] _signal;
        private readonly double[][] _change;

        /// <summary>How much each laser level counts, for the constructor.</summary>
        /// <param name="others">The same for all but the level of the calibration, which comes first in the result.</param>
        public static double[] Counts(IReadOnlyCollection<double> others) =>
            new[] { others.Count == 0 ? 1 : others.Sum() * Own / (1 - Own) }.Concat(others).ToArray();

        /// <param name="counts">How much each laser level counts.</param>
        /// <param name="misses">For each laser level and each of <see cref="Levels"/>: see <see cref="GreyFit.Misses"/>.</param>
        public SharedCurve(double[] counts, double[][][] misses)
        {
            _signal = Levels.Reverse().Select(l => Math.Log(l / 4095.0)).Concat(new[] { 0.0 }).ToArray();
            _change = Enumerable.Range(0, 3).Select(c => Enumerable.Range(0, Levels.Length).Reverse()
                .Select(g => GreyMath.Clamp(-counts.Select((w, i) => w * misses[i][g][c]).Sum() / counts.Sum(), -Most, Most))
                .Concat(new[] { 0.0 }).ToArray()).ToArray();
        }

        /// <summary>What a channel's light has to be multiplied by at a signal from 0 to 1.</summary>
        public double At(int channel, double signal) =>
            signal > 0 ? Math.Exp(GreyMath.Interpolate(_signal, _change[channel], Math.Log(signal))) : 1;
    }

    /// <summary>AutoCal's gamma table layout, ΔE ITP and small matrix helpers.</summary>
    internal static class GreyMath
    {
        /// <summary>AutoCal's gamma tables: 4096 entries a channel, linear light in, 16-bit panel drive out.</summary>
        public const int TableSize = 4096;

        /// <summary>
        /// The light each table entry stands for (AutoCal's targetLUT): fine steps for the darkest entries, then 1/2048
        /// steps. The two parts overlap, so the entries are also returned in order of light.
        /// </summary>
        internal static int[] LightOrder(out double[] light)
        {
            var l = new double[TableSize];
            for (int i = 0; i < TableSize; i++)
                l[i] = i <= 2048 ? i / 262144.0 : Math.Max(0, ((i - 2111) * 32 + 2048) / 65536.0);
            light = l;
            return Enumerable.Range(0, TableSize).OrderBy(i => l[i]).ThenBy(i => i).ToArray();
        }

        // ---------- ΔE ITP (BT.2124) ----------

        public static double DeltaE(double[] a, double[] b)
        {
            var p = Itp(a);
            var q = Itp(b);
            return 720 * Math.Sqrt(Sq(p[0] - q[0]) + Sq(p[1] - q[1]) + Sq(p[2] - q[2]));
        }

        private static readonly double[,] XyzToLms =
        {
            { 0.3592832590121217, 0.6976051147779502, -0.0358915932320290 },
            { -0.1920808463704993, 1.1004767970374321, 0.0753748658519118 },
            { 0.0070797844607479, 0.0748396662186362, 0.8433265453898765 }
        };

        internal static double[] Itp(double[] xyz)
        {
            var lms = Multiply(XyzToLms, xyz);
            double l = Pq(lms[0]), m = Pq(lms[1]), s = Pq(lms[2]);
            return new[]
            {
                (2048 * l + 2048 * m) / 4096,
                0.5 * (6610 * l - 13613 * m + 7003 * s) / 4096,
                (17933 * l - 17390 * m - 543 * s) / 4096
            };
        }

        private static double Pq(double nits)
        {
            var y = Math.Pow(Math.Max(nits, 0) / 10000, 0.1593017578125);
            return Math.Pow((0.8359375 + 18.8515625 * y) / (1 + 18.6875 * y), 78.84375);
        }

        // ---------- small helpers ----------

        internal static double[] Mean(List<double[]> readings)
        {
            if (readings.Count == 0) throw new InvalidOperationException("a level has no readings");
            return new[] { readings.Average(r => r[0]), readings.Average(r => r[1]), readings.Average(r => r[2]) };
        }

        /// <summary>Looks <paramref name="at"/> up in rising <paramref name="x"/>; past either end the end value holds.</summary>
        internal static double Interpolate(double[] x, double[] y, double at)
        {
            if (at <= x[0]) return y[0];
            int lo = 0, hi = x.Length - 1;
            if (at >= x[hi]) return y[hi];
            while (hi - lo > 1)
            {
                int mid = (lo + hi) / 2;
                if (x[mid] <= at) lo = mid; else hi = mid;
            }
            return x[hi] - x[lo] < 1e-15 ? y[hi] : y[lo] + (y[hi] - y[lo]) * (at - x[lo]) / (x[hi] - x[lo]);
        }

        internal static double[,] Invert(double[,] m)
        {
            double a = m[0, 0], b = m[0, 1], c = m[0, 2], d = m[1, 0], e = m[1, 1], f = m[1, 2], g = m[2, 0], h = m[2, 1], i = m[2, 2];
            double det = a * (e * i - f * h) - b * (d * i - f * g) + c * (d * h - e * g);
            double size = Math.Abs(a * e * i);
            if (!(size > 0) || Math.Abs(det) < 0.01 * size)
                throw new InvalidOperationException("red, green and blue can't be told apart");
            return new[,]
            {
                { (e * i - f * h) / det, (c * h - b * i) / det, (b * f - c * e) / det },
                { (f * g - d * i) / det, (a * i - c * g) / det, (c * d - a * f) / det },
                { (d * h - e * g) / det, (b * g - a * h) / det, (a * e - b * d) / det }
            };
        }

        internal static double[] Multiply(double[,] m, double[] v) => new[]
        {
            m[0, 0] * v[0] + m[0, 1] * v[1] + m[0, 2] * v[2],
            m[1, 0] * v[0] + m[1, 1] * v[1] + m[1, 2] * v[2],
            m[2, 0] * v[0] + m[2, 1] * v[1] + m[2, 2] * v[2]
        };

        internal static double[] Subtract(double[] a, double[] b) => new[] { a[0] - b[0], a[1] - b[1], a[2] - b[2] };
        internal static double Clamp(double v, double lo, double hi) => Math.Min(Math.Max(v, lo), hi);
        private static double Sq(double v) => v * v;
    }
}
