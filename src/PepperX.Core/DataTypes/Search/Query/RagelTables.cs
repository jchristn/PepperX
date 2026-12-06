namespace PepperX.Core.DataTypes.Search.Query
{
    /// <summary>
    /// One Ragel <c>-T0</c> scanner's tables (from <see cref="QueryTablesV1"/> or <see cref="QueryTablesV2"/>), plus
    /// the classification of its actions: <see cref="ActionKind"/> is 2 for <c>te = p+1</c>, 3 for <c>act = n</c>,
    /// 4 for a pattern ending at <c>p+1</c>, 5 for a pattern ending at <c>p</c> (then <c>p--</c>), 6 for a pattern
    /// ending at <c>te</c> (<c>p = te-1</c>), and 7 for the longest-match <c>switch (act)</c>; <see cref="ActionArg"/>
    /// is the <c>act</c> value or the pattern's source line, which identifies the pattern.
    /// </summary>
    internal sealed class RagelTables
    {
        #region Internal-Members

        internal int Start;
        internal short[] Actions = new short[0];
        internal short[] KeyOffsets = new short[0];
        internal short[] TransKeys = new short[0];
        internal short[] SingleLengths = new short[0];
        internal short[] RangeLengths = new short[0];
        internal short[] IndexOffsets = new short[0];
        internal short[] Indicies = new short[0];
        internal short[] TransTargs = new short[0];
        internal short[] TransActions = new short[0];
        internal short[] ToStateActions = new short[0];
        internal short[] FromStateActions = new short[0];
        internal short[] EofTrans = new short[0];
        internal int[] ActionKind = new int[0];
        internal int[] ActionArg = new int[0];
        internal int[] ActBodyLine = new int[0];

        /// <summary>
        /// The v1 scanner (dialect 1).
        /// </summary>
        internal static readonly RagelTables V1 = new RagelTables
        {
            Start = QueryTablesV1.LexerStart,
            Actions = QueryTablesV1.Actions,
            KeyOffsets = QueryTablesV1.KeyOffsets,
            TransKeys = QueryTablesV1.TransKeys,
            SingleLengths = QueryTablesV1.SingleLengths,
            RangeLengths = QueryTablesV1.RangeLengths,
            IndexOffsets = QueryTablesV1.IndexOffsets,
            Indicies = QueryTablesV1.Indicies,
            TransTargs = QueryTablesV1.TransTargs,
            TransActions = QueryTablesV1.TransActions,
            ToStateActions = QueryTablesV1.ToStateActions,
            FromStateActions = QueryTablesV1.FromStateActions,
            EofTrans = QueryTablesV1.EofTrans,
            ActionKind = QueryTablesV1.ActionKind,
            ActionArg = QueryTablesV1.ActionArg,
            ActBodyLine = QueryTablesV1.ActBodyLine
        };

        /// <summary>
        /// The v2 scanner (dialects 2 to 4).
        /// </summary>
        internal static readonly RagelTables V2 = new RagelTables
        {
            Start = QueryTablesV2.LexerStart,
            Actions = QueryTablesV2.Actions,
            KeyOffsets = QueryTablesV2.KeyOffsets,
            TransKeys = QueryTablesV2.TransKeys,
            SingleLengths = QueryTablesV2.SingleLengths,
            RangeLengths = QueryTablesV2.RangeLengths,
            IndexOffsets = QueryTablesV2.IndexOffsets,
            Indicies = QueryTablesV2.Indicies,
            TransTargs = QueryTablesV2.TransTargs,
            TransActions = QueryTablesV2.TransActions,
            ToStateActions = QueryTablesV2.ToStateActions,
            FromStateActions = QueryTablesV2.FromStateActions,
            EofTrans = QueryTablesV2.EofTrans,
            ActionKind = QueryTablesV2.ActionKind,
            ActionArg = QueryTablesV2.ActionArg,
            ActBodyLine = QueryTablesV2.ActBodyLine
        };

        #endregion
    }
}
