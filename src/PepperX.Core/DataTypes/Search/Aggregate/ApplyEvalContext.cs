namespace PepperX.Core.DataTypes.Search.Aggregate
{
    /// <summary>
    /// Per-evaluation state: the row and the first error (later errors do not replace it, as with
    /// <c>QueryError</c>).
    /// </summary>
    internal sealed class ApplyEvalContext
    {
        #region Internal-Members

        internal AggregateRow Row { get; }

        internal string? Error { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        internal ApplyEvalContext(AggregateRow row)
        {
            Row = row;
        }

        #endregion

        #region Internal-Methods

        internal void SetError(string message)
        {
            if (Error == null) Error = message;
        }

        #endregion
    }
}
