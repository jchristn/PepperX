namespace PepperX.Core.DataTypes.Search
{
    using System;

    /// <summary>
    /// A <c>GEOSHAPE</c> predicate (<c>GeometryQuery</c>): <c>@f:[WITHIN|CONTAINS|INTERSECTS|DISJOINT $wkt]</c>.
    /// </summary>
    public sealed class QueryGeometryFilter
    {
        #region Public-Members

        /// <summary>
        /// Field name.
        /// </summary>
        public string FieldName { get; set; } = String.Empty;

        /// <summary>
        /// The field's schema position, or -1 when unknown.
        /// </summary>
        public int FieldIndex { get; set; } = -1;

        /// <summary>
        /// The predicate as RediSearch numbers it (<c>QueryType</c>): 1 <c>CONTAINS</c>, 2 <c>WITHIN</c>,
        /// 3 <c>DISJOINT</c>, 4 <c>INTERSECTS</c>.
        /// </summary>
        public int Predicate { get; set; } = 0;

        /// <summary>
        /// The predicate name, upper case.
        /// </summary>
        public string PredicateName { get; set; } = String.Empty;

        /// <summary>
        /// The shape as WKT (resolved from the parameter).
        /// </summary>
        public string Wkt { get; set; } = String.Empty;

        #endregion
    }
}
