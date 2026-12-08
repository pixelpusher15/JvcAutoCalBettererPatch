namespace ArgyllSensorBridge
{
    /// <summary>
    /// AutoCal's targets (D65 0.3127/0.3290 and the BT.709 primaries) are CIE 1931 2° values. Readings taken with the
    /// CIE 2015 2° observer (spotread -Q 2015_2) are in different coordinates: there, D65 itself is 0.3135/0.3308.
    /// Fed in unchanged, AutoCal would calibrate white to a point slightly away from D65.
    ///
    /// A Bradford white-point adaptation from the 2015 D65 white to the 1931 D65 white maps D65 exactly onto
    /// AutoCal's target, so white and the grayscale land on D65 as the 2015 observer sees it. The primaries move by
    /// at most about 0.0015 u'v'. The BT.709 primaries have no defined spectrum, so they have no exact 2015 coordinates.
    /// </summary>
    public static class ObserverAdaptation
    {
        // D65 (Y = 100), computed with ArgyllCMS 3.3.0 spec2cie from its D65 spectrum.
        private static readonly double[] D65_1931 = { 95.04707, 100.0, 108.8828 };
        private static readonly double[] D65_2015 = { 94.75537, 100.0, 107.5404 };

        private static readonly double[,] Bradford =
        {
            {  0.8951,  0.2664, -0.1614 },
            { -0.7502,  1.7135,  0.0367 },
            {  0.0389, -0.0685,  1.0296 },
        };

        private static readonly double[,] From2015 = Build();

        /// <summary>Adapts XYZ measured with the 2015 2° observer to the 1931 frame AutoCal's targets use.</summary>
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
            var src = Mul(Bradford, D65_2015);
            var dst = Mul(Bradford, D65_1931);
            var scale = new double[3, 3];
            for (int i = 0; i < 3; i++)
                scale[i, i] = dst[i] / src[i];
            return Mul(Mul(Invert(Bradford), scale), Bradford);
        }

        private static double[] Mul(double[,] m, double[] v)
        {
            var r = new double[3];
            for (int i = 0; i < 3; i++)
                r[i] = m[i, 0] * v[0] + m[i, 1] * v[1] + m[i, 2] * v[2];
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
