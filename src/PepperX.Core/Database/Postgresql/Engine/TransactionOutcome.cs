namespace PepperX.Core.Database.Postgresql
{
    /// <summary>
    /// What the body of a multi-command transaction decided.
    /// </summary>
    /// <typeparam name="T">Result type.</typeparam>
    internal sealed class TransactionOutcome<T>
    {
        #region Internal-Members

        /// <summary>The result for the caller.</summary>
        internal T Value { get; }

        /// <summary>False to undo the transaction (a failed <c>WATCH</c>).</summary>
        internal bool Commit { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="value">Result.</param>
        /// <param name="commit">False to undo the transaction.</param>
        internal TransactionOutcome(T value, bool commit)
        {
            Value = value;
            Commit = commit;
        }

        #endregion
    }
}
