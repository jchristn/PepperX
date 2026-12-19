namespace PepperX.Core.DataTypes.Search.Engine
{
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// Limits what the <c>FILTER</c> of an index may hold for one document. The index belongs to the node, so the script that
    /// happens to write the document neither pays for it nor stops because of it. The document is not indexed and counts as a failure.
    /// </summary>
    internal sealed class SearchFilterBudget : CommandBudget
    {
        #region Protected-Members

        /// <inheritdoc/>
        protected override bool CountsValues => false;

        /// <inheritdoc/>
        protected override bool Deferred => false;

        /// <inheritdoc/>
        protected override long HeldTotal => _Held;

        #endregion

        #region Private-Members

        private const long _MaxBytes = 64L * 1024 * 1024;
        // Room for a few copies of the values that the filter reads.
        private const int _Copies = 8;

        private readonly long _Limit;
        private long _Held = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="valueBytes">Size of the values that the filter reads.</param>
        internal SearchFilterBudget(long valueBytes)
        {
            _Limit = _MaxBytes + (_Copies * valueBytes);
        }

        #endregion

        #region Protected-Methods

        /// <inheritdoc/>
        protected override void Add(long bytes)
        {
            _Held += bytes;
            if (_Held > _Limit) throw new SearchFilterLimitException("The filter needs more than " + _Limit + " bytes of memory for this document");
        }

        /// <inheritdoc/>
        protected override void Remove(long bytes)
        {
            _Held -= bytes;
        }

        /// <inheritdoc/>
        protected override void Defer()
        {
        }

        /// <inheritdoc/>
        protected override void Spend(long units)
        {
        }

        #endregion
    }
}
