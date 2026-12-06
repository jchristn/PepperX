namespace PepperX.Core.DataTypes.Search.Aggregate
{
    using System.Collections.Generic;

    /// <summary>
    /// One FT.AGGREGATE pipeline step.
    /// </summary>
    internal sealed class AggregateStep
    {
        #region Internal-Members

        internal const int Load = 0;
        internal const int Group = 1;
        internal const int Apply = 2;
        internal const int Filter = 3;
        internal const int Arrange = 4;

        internal int Kind { get; set; } = Load;

        internal List<string> Fields { get; } = new List<string>();

        internal bool LoadAll { get; set; } = false;

        internal List<SearchReducer> Reducers { get; } = new List<SearchReducer>();

        internal List<string> Aliases { get; } = new List<string>();

        internal ApplyExpression? Expression { get; set; } = null;

        internal string Alias { get; set; } = "";

        internal List<bool> Ascending { get; } = new List<bool>();

        internal bool HasSort { get; set; } = false;

        internal long Max { get; set; } = -1;

        internal bool HasLimit { get; set; } = false;

        internal long Offset { get; set; } = 0;

        internal long Limit { get; set; } = 0;

        #endregion
    }
}
