namespace PepperX.Core.DataTypes.Search.Aggregate
{
    using System.Collections.Generic;

    /// <summary>
    /// A node of a parsed expression (<c>RSExpr</c>).
    /// </summary>
    internal sealed class ApplyNode
    {
        #region Internal-Members

        internal const int Literal = 0;
        internal const int Property = 1;
        internal const int Function = 2;
        internal const int Op = 3;
        internal const int Predicate = 4;
        internal const int Inverted = 5;

        internal int Kind { get; set; } = Literal;

        internal SearchValue Value { get; set; } = SearchValue.NullValue;

        internal string Name { get; set; } = "";

        internal char Operator { get; set; } = '+';

        internal string Condition { get; set; } = "";

        internal ApplyNode? Left { get; set; } = null;

        internal ApplyNode? Right { get; set; } = null;

        internal List<ApplyNode> Args { get; } = new List<ApplyNode>();

        #endregion
    }
}
