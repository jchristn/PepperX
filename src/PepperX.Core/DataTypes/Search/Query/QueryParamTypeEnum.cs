namespace PepperX.Core.DataTypes.Search.Query
{
    /// <summary>
    /// What a <c>$param</c> reference resolves to (<c>ParamType</c>).
    /// </summary>
    internal enum QueryParamTypeEnum
    {
        /// <summary>No parameter (a literal).</summary>
        None = 0,
        /// <summary>Anything.</summary>
        Any,
        /// <summary>A normalized term.</summary>
        Term,
        /// <summary>A case-sensitive term.</summary>
        TermCase,
        /// <summary>A non-negative integer.</summary>
        Size,
        /// <summary>A number.</summary>
        Numeric,
        /// <summary>A range minimum (may be <c>(x</c> or <c>-inf</c>).</summary>
        NumericMinRange,
        /// <summary>A range maximum.</summary>
        NumericMaxRange,
        /// <summary>A coordinate.</summary>
        GeoCoord,
        /// <summary>A distance unit.</summary>
        GeoUnit,
        /// <summary>A vector blob.</summary>
        Vec,
        /// <summary>A wildcard pattern.</summary>
        Wildcard
    }
}
