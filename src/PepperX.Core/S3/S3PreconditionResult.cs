namespace PepperX.Core.S3
{
    using System;

    /// <summary>
    /// The outcome of <see cref="S3Preconditions.Evaluate"/> and the header that decided it.
    /// </summary>
    public sealed class S3PreconditionResult
    {
        #region Public-Members

        /// <summary>
        /// The passing result, shared.
        /// </summary>
        public static readonly S3PreconditionResult Passed = new S3PreconditionResult(S3PreconditionOutcomeEnum.Pass, null);

        /// <summary>
        /// Outcome.
        /// </summary>
        public S3PreconditionOutcomeEnum Outcome { get; }

        /// <summary>
        /// The header whose condition failed, as Amazon S3 names it in the <c>Condition</c> element of a
        /// <c>412 PreconditionFailed</c> body (<c>If-Match</c>, <c>If-Unmodified-Since</c>, <c>If-None-Match</c>,
        /// <c>If-Modified-Since</c>), or null when every condition holds.
        /// </summary>
        public string? Condition { get; }

        /// <summary>
        /// True when the request proceeds.
        /// </summary>
        public bool Passes => Outcome == S3PreconditionOutcomeEnum.Pass;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="outcome">Outcome.</param>
        /// <param name="condition">The header that failed, or null.</param>
        public S3PreconditionResult(S3PreconditionOutcomeEnum outcome, string? condition)
        {
            Outcome = outcome;
            Condition = condition;
        }

        #endregion
    }
}
