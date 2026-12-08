namespace ArgyllSensorBridge
{
    /// <summary>
    /// Turns readings taken with the CIE 2015 2° observer (spotread -Q 2015_2) into the CIE 1931 numbers AutoCal's
    /// targets are written in (D65 0.3127/0.3290, BT.709 primaries and their luminances).
    ///
    /// AutoCal's targets can't be changed, only the XYZ it is given, and a 3×3 matrix on the readings is the same as
    /// moving every target at once. "BT.709 in 2015 terms" has no single answer: it depends on the display the image
    /// is meant to look like. The reference here is a CRT, the display BT.709 was defined on: the matrix gives the 1931
    /// XYZ a CRT needs in order to look, to the 2015 observer, the way the projector's light does. So when AutoCal hits
    /// its targets, the projector looks to the 2015 observer like a CRT calibrated to BT.709/D65 the usual (1931) way:
    /// white, grayscale, colours and their brightness. The matrix depends only on the two observers and the CRT, not on
    /// the projector, so it works the same for every projector and meter.
    ///
    /// For each CRT k, M31_k and M15_k hold its red, green and blue primaries' XYZ (columns) under each observer;
    /// M31_k · M15_k⁻¹ maps a 2015 reading to that CRT's 1931 numbers. Two CRTs are averaged.
    /// </summary>
    public static class ObserverAdaptation
    {
        // XYZ of the primaries (rows R, G, B) of the two CRTs in ArgyllCMS's ref\CRT.ccss (samples 1, 2, 4 and 8, 9, 11:
        // Hitachi CM2112MET and Diamond View 1772ie), computed with ArgyllCMS 3.3.0 spec2cie -o 1931_2 / -o 2012_2
        // (2012_2 is ArgyllCMS's older name for the CIE 2015 2° observer). Each primary's scale cancels out.
        private static readonly double[][,] Crt1931 =
        {
            new double[,] { { 394.526500, 209.023700, 19.670210 }, { 309.935400, 623.670200, 97.470070 }, { 175.657900, 88.125670, 908.019500 } },
            new double[,] { { 408.296400, 222.800400, 27.280240 }, { 281.090700, 574.173500, 96.465340 }, { 124.431600, 58.883480, 637.139200 } },
        };

        private static readonly double[][,] Crt2015 =
        {
            new double[,] { { 424.100100, 229.194300, 19.541530 }, { 328.095400, 635.108000, 84.811120 }, { 171.314700, 108.320500, 936.044400 } },
            new double[,] { { 438.702200, 243.709100, 27.413370 }, { 297.248500, 584.641700, 84.881480 }, { 122.520600, 72.880580, 663.809600 } },
        };

        private static readonly double[,] From2015 = Build();

        /// <summary>The 3×3 matrix applied to 2015 readings (exposed for tests and the log).</summary>
        public static double[,] Matrix => (double[,])From2015.Clone();

        /// <summary>Converts XYZ measured with the CIE 2015 2° observer into the 1931 numbers AutoCal expects.</summary>
        public static void From2015To1931(ref double x, ref double y, ref double z)
        {
            var m = From2015;
            double ox = m[0, 0] * x + m[0, 1] * y + m[0, 2] * z;
            double oy = m[1, 0] * x + m[1, 1] * y + m[1, 2] * z;
            double oz = m[2, 0] * x + m[2, 1] * y + m[2, 2] * z;
            x = ox; y = oy; z = oz;
        }

        private static double[,] Build()
        {
            var sum = new double[3, 3];
            for (int k = 0; k < Crt1931.Length; k++)
            {
                var f = Mul(Transpose(Crt1931[k]), Invert(Transpose(Crt2015[k])));
                for (int i = 0; i < 3; i++)
                    for (int j = 0; j < 3; j++)
                        sum[i, j] += f[i, j] / Crt1931.Length;
            }
            return sum;
        }

        private static double[,] Transpose(double[,] m)
        {
            var r = new double[3, 3];
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < 3; j++)
                    r[i, j] = m[j, i];
            return r;
        }

        private static double[,] Mul(double[,] a, double[,] b)
        {
            var r = new double[3, 3];
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < 3; j++)
                    r[i, j] = a[i, 0] * b[0, j] + a[i, 1] * b[1, j] + a[i, 2] * b[2, j];
            return r;
        }

        private static double[,] Invert(double[,] m)
        {
            double a = m[0, 0], b = m[0, 1], c = m[0, 2];
            double d = m[1, 0], e = m[1, 1], f = m[1, 2];
            double g = m[2, 0], h = m[2, 1], k = m[2, 2];
            double det = a * (e * k - f * h) - b * (d * k - f * g) + c * (d * h - e * g);
            return new double[,]
            {
                { (e * k - f * h) / det, (c * h - b * k) / det, (b * f - c * e) / det },
                { (f * g - d * k) / det, (a * k - c * g) / det, (c * d - a * f) / det },
                { (d * h - e * g) / det, (b * g - a * h) / det, (a * e - b * d) / det },
            };
        }
    }
}
