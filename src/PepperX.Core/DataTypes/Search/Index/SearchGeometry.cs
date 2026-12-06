namespace PepperX.Core.DataTypes.Search.Index
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;

    /// <summary>
    /// A basic <c>GEOSHAPE</c> value: a WKT <c>POINT</c> or <c>POLYGON</c> (outer ring only), compared on the plane
    /// (Redis uses Boost.Geometry; this covers the common cases: point in polygon, polygon in polygon, overlap).
    /// </summary>
    public sealed class SearchGeometry
    {
        #region Public-Members

        /// <summary>
        /// Whether this is a point (otherwise a polygon).
        /// </summary>
        public bool IsPoint { get; private set; } = false;

        /// <summary>
        /// The point, or the polygon's ring vertices, each as { x, y }.
        /// </summary>
        public List<double[]> Points { get; } = new List<double[]>();

        #endregion

        #region Constructors-and-Factories

        private SearchGeometry()
        {
        }

        /// <summary>
        /// Parse WKT (<c>POINT (x y)</c> or <c>POLYGON ((x y, ...))</c>, case-insensitive).
        /// </summary>
        /// <param name="wkt">Text.</param>
        /// <param name="geometry">Geometry.</param>
        /// <returns>True when parsed.</returns>
        public static bool TryParse(string wkt, out SearchGeometry? geometry)
        {
            geometry = null;
            if (wkt == null) return false;
            string s = wkt.Trim();
            string upper = s.ToUpperInvariant();
            SearchGeometry g = new SearchGeometry();
            string body;
            if (upper.StartsWith("POINT", StringComparison.Ordinal))
            {
                g.IsPoint = true;
                body = s.Substring(5).Trim();
            }
            else if (upper.StartsWith("POLYGON", StringComparison.Ordinal))
            {
                body = s.Substring(7).Trim();
            }
            else
            {
                return false;
            }
            body = body.Replace("(", " ").Replace(")", " ");
            string[] pairs = body.Split(',');
            foreach (string pair in pairs)
            {
                string[] parts = pair.Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0) continue;
                if (parts.Length != 2) return false;
                double x;
                double y;
                if (!Double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out x)) return false;
                if (!Double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out y)) return false;
                g.Points.Add(new double[] { x, y });
                if (g.IsPoint && g.Points.Count > 1) return false;
            }
            if (g.Points.Count == 0) return false;
            if (!g.IsPoint && g.Points.Count < 3) return false;
            geometry = g;
            return true;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether this geometry lies within another (boundary included).
        /// </summary>
        /// <param name="other">Container.</param>
        /// <returns>True when within.</returns>
        public bool Within(SearchGeometry other)
        {
            if (other.IsPoint)
            {
                return IsPoint && Same(Points[0], other.Points[0]);
            }
            foreach (double[] p in Points)
            {
                if (!other.Covers(p)) return false;
            }
            if (!IsPoint && EdgesCross(other)) return false;
            return true;
        }

        /// <summary>
        /// Whether this geometry contains another.
        /// </summary>
        /// <param name="other">Contained geometry.</param>
        /// <returns>True when contained.</returns>
        public bool Contains(SearchGeometry other)
        {
            return other.Within(this);
        }

        /// <summary>
        /// Whether the geometries share any point.
        /// </summary>
        /// <param name="other">Other.</param>
        /// <returns>True when they intersect.</returns>
        public bool Intersects(SearchGeometry other)
        {
            if (IsPoint && other.IsPoint) return Same(Points[0], other.Points[0]);
            if (IsPoint) return other.Covers(Points[0]);
            if (other.IsPoint) return Covers(other.Points[0]);
            foreach (double[] p in Points)
            {
                if (other.Covers(p)) return true;
            }
            foreach (double[] p in other.Points)
            {
                if (Covers(p)) return true;
            }
            return EdgesCross(other);
        }

        /// <summary>
        /// Whether the geometries share no point.
        /// </summary>
        /// <param name="other">Other.</param>
        /// <returns>True when disjoint.</returns>
        public bool Disjoint(SearchGeometry other)
        {
            return !Intersects(other);
        }

        #endregion

        #region Private-Methods

        private static bool Same(double[] a, double[] b)
        {
            return a[0] == b[0] && a[1] == b[1];
        }

        private bool Covers(double[] p)
        {
            if (IsPoint) return Same(Points[0], p);
            int n = Points.Count;
            bool inside = false;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                double[] a = Points[i];
                double[] b = Points[j];
                if (OnSegment(a, b, p)) return true;
                if ((a[1] > p[1]) != (b[1] > p[1]))
                {
                    double x = (b[0] - a[0]) * (p[1] - a[1]) / (b[1] - a[1]) + a[0];
                    if (p[0] < x) inside = !inside;
                }
            }
            return inside;
        }

        private static bool OnSegment(double[] a, double[] b, double[] p)
        {
            double cross = (b[0] - a[0]) * (p[1] - a[1]) - (b[1] - a[1]) * (p[0] - a[0]);
            if (cross != 0) return false;
            return p[0] >= Math.Min(a[0], b[0]) && p[0] <= Math.Max(a[0], b[0]) && p[1] >= Math.Min(a[1], b[1]) && p[1] <= Math.Max(a[1], b[1]);
        }

        private bool EdgesCross(SearchGeometry other)
        {
            if (IsPoint || other.IsPoint) return false;
            for (int i = 0; i < Points.Count; i++)
            {
                double[] a1 = Points[i];
                double[] a2 = Points[(i + 1) % Points.Count];
                for (int j = 0; j < other.Points.Count; j++)
                {
                    double[] b1 = other.Points[j];
                    double[] b2 = other.Points[(j + 1) % other.Points.Count];
                    if (ProperCross(a1, a2, b1, b2)) return true;
                }
            }
            return false;
        }

        private static bool ProperCross(double[] p1, double[] p2, double[] q1, double[] q2)
        {
            double d1 = Orient(q1, q2, p1);
            double d2 = Orient(q1, q2, p2);
            double d3 = Orient(p1, p2, q1);
            double d4 = Orient(p1, p2, q2);
            return ((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0)) && ((d3 > 0 && d4 < 0) || (d3 < 0 && d4 > 0));
        }

        private static double Orient(double[] a, double[] b, double[] c)
        {
            return (b[0] - a[0]) * (c[1] - a[1]) - (b[1] - a[1]) * (c[0] - a[0]);
        }

        #endregion
    }
}
