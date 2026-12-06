namespace PepperX.Core.DataTypes
{
    using System;

    /// <summary>
    /// <c>sin</c>, <c>cos</c>, and <c>asin</c> rounded to the nearest double, computed in double-double arithmetic.
    /// Redis's geo distances come from glibc's libm, which rounds these functions correctly in practice, while the
    /// platform libm .NET calls (Apple's, for one) can be one unit in the last place off, which shows in the
    /// seventeen-digit scores <c>STOREDIST</c> writes. Computing them here makes the result the same on every
    /// platform. Arguments are expected to be moderate (the geo code passes at most a few radians).
    /// </summary>
    public static class RoundedMath
    {
        #region Private-Members

        // Pi/2 as three doubles; the products with k are taken exactly with a fused multiply-add.
        private static readonly double _PiOver2Hi = 1.5707963267948966;
        private static readonly double _PiOver2Mid = 6.123233995736766e-17;
        private static readonly double _PiOver2Lo = -1.4973849048591698e-33;
        private static readonly double _TwoOverPi = 0.6366197723675814;

        // Pi/2 as a double-double.
        private static readonly double _HalfPiHi = 1.5707963267948966;
        private static readonly double _HalfPiLo = 6.123233995736766e-17;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Sine, correctly rounded.
        /// </summary>
        /// <param name="x">Radians.</param>
        /// <returns>Sine.</returns>
        public static double Sin(double x)
        {
            if (Double.IsNaN(x) || Double.IsInfinity(x)) return Double.NaN;
            if (x == 0) return x;
            if (Math.Abs(x) > 1e5) return Math.Sin(x);
            double hi;
            double lo;
            SinCos(x, 0, true, out hi, out lo);
            return hi + lo;
        }

        /// <summary>
        /// Cosine, correctly rounded.
        /// </summary>
        /// <param name="x">Radians.</param>
        /// <returns>Cosine.</returns>
        public static double Cos(double x)
        {
            if (Double.IsNaN(x) || Double.IsInfinity(x)) return Double.NaN;
            if (Math.Abs(x) > 1e5) return Math.Cos(x);
            double hi;
            double lo;
            SinCos(x, 0, false, out hi, out lo);
            return hi + lo;
        }

        /// <summary>
        /// Arcsine, correctly rounded.
        /// </summary>
        /// <param name="x">Value in [-1, 1].</param>
        /// <returns>Radians.</returns>
        public static double Asin(double x)
        {
            if (Double.IsNaN(x) || x > 1 || x < -1) return Double.NaN;
            if (x == 0) return x;
            double ax = Math.Abs(x);
            double hi;
            double lo;
            if (ax <= 0.5)
            {
                AsinNewton(ax, 0, out hi, out lo);
            }
            else
            {
                // asin(x) = pi/2 - 2 asin(sqrt((1 - x) / 2)); 1 - x and the halving are exact here.
                double t = (1 - ax) / 2;
                double sHi = Math.Sqrt(t);
                double sLo = Math.FusedMultiplyAdd(-sHi, sHi, t) / (2 * sHi);
                double zHi;
                double zLo;
                if (sHi == 0)
                {
                    zHi = 0;
                    zLo = 0;
                }
                else
                {
                    AsinNewton(sHi, sLo, out zHi, out zLo);
                }
                // pi/2 - 2z.
                Add(_HalfPiHi, _HalfPiLo, -2 * zHi, -2 * zLo, out hi, out lo);
            }
            double result = hi + lo;
            return x < 0 ? -result : result;
        }

        #endregion

        #region Private-Methods

        private static void AsinNewton(double xHi, double xLo, out double hi, out double lo)
        {
            // One Newton step on sin(y) = x from the platform's estimate, in double-double.
            double y0 = Math.Asin(xHi + xLo);
            double sHi;
            double sLo;
            SinCos(y0, 0, true, out sHi, out sLo);
            double cHi;
            double cLo;
            SinCos(y0, 0, false, out cHi, out cLo);
            double dHi;
            double dLo;
            Add(sHi, sLo, -xHi, -xLo, out dHi, out dLo);
            double qHi;
            double qLo;
            Divide(dHi, dLo, cHi, cLo, out qHi, out qLo);
            Add(y0, 0, -qHi, -qLo, out hi, out lo);
        }

        /// <summary>
        /// Sine or cosine of a double-double, as a double-double.
        /// </summary>
        private static void SinCos(double xHi, double xLo, bool sine, out double hi, out double lo)
        {
            double k = Math.Round(xHi * _TwoOverPi, MidpointRounding.ToEven);
            double rHi = xHi;
            double rLo = xLo;
            if (k != 0)
            {
                double pHi;
                double pLo;
                TwoProduct(k, _PiOver2Hi, out pHi, out pLo);
                Add(rHi, rLo, -pHi, -pLo, out rHi, out rLo);
                TwoProduct(k, _PiOver2Mid, out pHi, out pLo);
                Add(rHi, rLo, -pHi, -pLo, out rHi, out rLo);
                TwoProduct(k, _PiOver2Lo, out pHi, out pLo);
                Add(rHi, rLo, -pHi, -pLo, out rHi, out rLo);
            }

            long quadrant = ((long)k) & 3;
            if (!sine) quadrant = (quadrant + 1) & 3;
            // sin(r + q pi/2): q=0 sin r, q=1 cos r, q=2 -sin r, q=3 -cos r.
            if (quadrant == 0 || quadrant == 2) SinSeries(rHi, rLo, out hi, out lo);
            else CosSeries(rHi, rLo, out hi, out lo);
            if (quadrant >= 2)
            {
                hi = -hi;
                lo = -lo;
            }
        }

        private static void SinSeries(double xHi, double xLo, out double hi, out double lo)
        {
            // x - x^3/3! + x^5/5! - ...
            double x2Hi;
            double x2Lo;
            Multiply(xHi, xLo, xHi, xLo, out x2Hi, out x2Lo);
            double termHi = xHi;
            double termLo = xLo;
            double sumHi = xHi;
            double sumLo = xLo;
            for (int n = 1; n < 30; n++)
            {
                Multiply(termHi, termLo, x2Hi, x2Lo, out termHi, out termLo);
                DivideByDouble(termHi, termLo, -(double)((2 * n) * (2 * n + 1)), out termHi, out termLo);
                if (termHi == 0 || Math.Abs(termHi) < Math.Abs(sumHi) * 1e-36) break;
                Add(sumHi, sumLo, termHi, termLo, out sumHi, out sumLo);
            }
            hi = sumHi;
            lo = sumLo;
        }

        private static void CosSeries(double xHi, double xLo, out double hi, out double lo)
        {
            // 1 - x^2/2! + x^4/4! - ...
            double x2Hi;
            double x2Lo;
            Multiply(xHi, xLo, xHi, xLo, out x2Hi, out x2Lo);
            double termHi = 1;
            double termLo = 0;
            double sumHi = 1;
            double sumLo = 0;
            for (int n = 1; n < 30; n++)
            {
                Multiply(termHi, termLo, x2Hi, x2Lo, out termHi, out termLo);
                DivideByDouble(termHi, termLo, -(double)((2 * n - 1) * (2 * n)), out termHi, out termLo);
                if (termHi == 0 || Math.Abs(termHi) < 1e-36) break;
                Add(sumHi, sumLo, termHi, termLo, out sumHi, out sumLo);
            }
            hi = sumHi;
            lo = sumLo;
        }

        private static void TwoSum(double a, double b, out double s, out double e)
        {
            s = a + b;
            double bb = s - a;
            e = (a - (s - bb)) + (b - bb);
        }

        private static void TwoProduct(double a, double b, out double p, out double e)
        {
            p = a * b;
            e = Math.FusedMultiplyAdd(a, b, -p);
        }

        private static void Add(double aHi, double aLo, double bHi, double bLo, out double hi, out double lo)
        {
            double s;
            double e;
            TwoSum(aHi, bHi, out s, out e);
            double t;
            double f;
            TwoSum(aLo, bLo, out t, out f);
            e += t;
            TwoSum(s, e, out s, out e);
            e += f;
            TwoSum(s, e, out hi, out lo);
        }

        private static void Multiply(double aHi, double aLo, double bHi, double bLo, out double hi, out double lo)
        {
            double p;
            double e;
            TwoProduct(aHi, bHi, out p, out e);
            e += aHi * bLo + aLo * bHi;
            TwoSum(p, e, out hi, out lo);
        }

        private static void DivideByDouble(double aHi, double aLo, double b, out double hi, out double lo)
        {
            double q1 = aHi / b;
            double p;
            double e;
            TwoProduct(q1, b, out p, out e);
            double r = ((aHi - p) - e + aLo) / b;
            TwoSum(q1, r, out hi, out lo);
        }

        private static void Divide(double aHi, double aLo, double bHi, double bLo, out double hi, out double lo)
        {
            double q1 = aHi / bHi;
            double pHi;
            double pLo;
            Multiply(q1, 0, bHi, bLo, out pHi, out pLo);
            double rHi;
            double rLo;
            Add(aHi, aLo, -pHi, -pLo, out rHi, out rLo);
            double q2 = rHi / bHi;
            TwoSum(q1, q2, out hi, out lo);
        }

        #endregion
    }
}
