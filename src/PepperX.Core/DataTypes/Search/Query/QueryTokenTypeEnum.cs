namespace PepperX.Core.DataTypes.Search.Query
{
    /// <summary>
    /// The value kind of a lexer token (<c>QueryTokenType</c>); the parameter kinds name what a <c>$param</c> must
    /// resolve to.
    /// </summary>
    internal enum QueryTokenTypeEnum
    {
        /// <summary>A term, normalized when used.</summary>
        Term = 0,
        /// <summary>A case-sensitive term (tags).</summary>
        TermCase,
        /// <summary>A number.</summary>
        Numeric,
        /// <summary>A non-negative integer.</summary>
        Size,
        /// <summary>A wildcard pattern.</summary>
        Wildcard,
        /// <summary>Parameter of any kind.</summary>
        ParamAny,
        /// <summary>Parameter used as a term.</summary>
        ParamTerm,
        /// <summary>Parameter used as a case-sensitive term.</summary>
        ParamTermCase,
        /// <summary>Parameter used as a number.</summary>
        ParamNumeric,
        /// <summary>Parameter used as a size.</summary>
        ParamSize,
        /// <summary>Parameter used as a range minimum.</summary>
        ParamNumericMinRange,
        /// <summary>Parameter used as a range maximum.</summary>
        ParamNumericMaxRange,
        /// <summary>Parameter used as a coordinate.</summary>
        ParamGeoCoord,
        /// <summary>Parameter used as a distance unit.</summary>
        ParamGeoUnit,
        /// <summary>Parameter used as a vector blob.</summary>
        ParamVec,
        /// <summary>Parameter used as a wildcard pattern.</summary>
        ParamWildcard
    }
}
