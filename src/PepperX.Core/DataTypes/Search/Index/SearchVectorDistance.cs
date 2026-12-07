namespace PepperX.Core.DataTypes.Search.Index
{
    using System;

    /// <summary>
    /// Vector distances as VecSim reports them: <c>L2</c> is the squared Euclidean distance, <c>IP</c> is
    /// 1 minus the dot product, <c>COSINE</c> is 1 minus the cosine similarity. FLOAT32 vectors are computed in
    /// single precision, as VecSim does.
    /// </summary>
    public static class SearchVectorDistance
    {
        #region Public-Methods

        /// <summary>
        /// Distance between two vectors.
        /// </summary>
        /// <param name="metric">L2, IP, or COSINE (default L2).</param>
        /// <param name="a">First vector.</param>
        /// <param name="b">Second vector.</param>
        /// <param name="singlePrecision">Compute in single precision.</param>
        /// <returns>Distance.</returns>
        public static double Compute(string? metric, double[] a, double[] b, bool singlePrecision)
        {
            if (a == null) throw new ArgumentNullException(nameof(a));
            if (b == null) throw new ArgumentNullException(nameof(b));
            string m = (metric ?? "L2").ToUpperInvariant();
            int n = Math.Min(a.Length, b.Length);
            if (singlePrecision)
            {
                float dot = 0;
                float na = 0;
                float nb = 0;
                float l2 = 0;
                for (int i = 0; i < n; i++)
                {
                    float x = (float)a[i];
                    float y = (float)b[i];
                    float d = x - y;
                    l2 += d * d;
                    dot += x * y;
                    na += x * x;
                    nb += y * y;
                }
                if (m == "IP") return 1.0f - dot;
                if (m == "COSINE")
                {
                    // VecSim normalizes each FLOAT32 vector (component / norm) and then takes 1 - inner product.
                    // The norm is summed in double precision and narrowed once, as VecSim does.
                    double sa = 0;
                    double sb = 0;
                    for (int i = 0; i < n; i++)
                    {
                        sa += (double)(float)a[i] * (float)a[i];
                        sb += (double)(float)b[i] * (float)b[i];
                    }
                    float ra = (float)Math.Sqrt(sa);
                    float rb = (float)Math.Sqrt(sb);
                    if (ra == 0 || rb == 0) return 1.0f;
                    float ndot = 0;
                    for (int i = 0; i < n; i++) ndot += ((float)a[i] / ra) * ((float)b[i] / rb);
                    return 1.0f - ndot;
                }
                return l2;
            }
            double ddot = 0;
            double dna = 0;
            double dnb = 0;
            double dl2 = 0;
            for (int i = 0; i < n; i++)
            {
                double d = a[i] - b[i];
                dl2 += d * d;
                ddot += a[i] * b[i];
                dna += a[i] * a[i];
                dnb += b[i] * b[i];
            }
            if (m == "IP") return 1.0 - ddot;
            if (m == "COSINE")
            {
                double denom = Math.Sqrt(dna) * Math.Sqrt(dnb);
                return denom == 0 ? 1.0 : 1.0 - ddot / denom;
            }
            return dl2;
        }

        #endregion
    }
}
