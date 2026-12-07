namespace PepperX.Core.Analytics
{
    using System;

    /// <summary>
    /// One key tracked by a <see cref="SpaceSavingSketch"/>: its estimated count and the most that estimate can
    /// exceed the true count. The true count lies between <c>EstimatedCount - ErrorBound</c> and
    /// <c>EstimatedCount</c>.
    /// </summary>
    public sealed class SpaceSavingEntry
    {
        #region Public-Members

        /// <summary>
        /// Key bytes. Never null.
        /// </summary>
        public byte[] Key { get; }

        /// <summary>
        /// Estimated count, never below the true count.
        /// </summary>
        public long EstimatedCount { get; }

        /// <summary>
        /// Most by which <see cref="EstimatedCount"/> can exceed the true count.
        /// </summary>
        public long ErrorBound { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an entry.
        /// </summary>
        /// <param name="key">Key bytes.</param>
        /// <param name="estimatedCount">Estimated count.</param>
        /// <param name="errorBound">Error bound.</param>
        public SpaceSavingEntry(byte[] key, long estimatedCount, long errorBound)
        {
            Key = key ?? throw new ArgumentNullException(nameof(key));
            EstimatedCount = estimatedCount;
            ErrorBound = errorBound;
        }

        #endregion
    }
}
