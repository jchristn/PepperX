namespace PepperX.Core.Services
{
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;

    /// <summary>
    /// The end of a blocked command: its outcome and, when served, the reply.
    /// </summary>
    public sealed class BlockingResult
    {
        #region Public-Members

        /// <summary>
        /// Outcome.
        /// </summary>
        public BlockingOutcomeEnum Outcome { get; }

        /// <summary>
        /// The reply for <see cref="BlockingOutcomeEnum.Served"/>, otherwise null.
        /// </summary>
        public CommandReply? Reply { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="outcome">Outcome.</param>
        /// <param name="reply">Reply when served.</param>
        public BlockingResult(BlockingOutcomeEnum outcome, CommandReply? reply)
        {
            Outcome = outcome;
            Reply = reply;
        }

        #endregion
    }
}
