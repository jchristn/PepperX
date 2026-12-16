namespace PepperX.Core.Scripting.Host
{
    using System;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// The outcome of a script whose writes were kept.
    /// </summary>
    public sealed class ScriptRunResult
    {
        #region Public-Members

        /// <summary>
        /// The reply: what the body returned, or the error it raised.
        /// </summary>
        public CommandReply Reply { get; }

        /// <summary>
        /// True when the body ended by raising an error. What it wrote before that is committed.
        /// </summary>
        public bool RaisedError { get; }

        /// <summary>
        /// How many times the body ran (more than once after conflicts).
        /// </summary>
        public int Attempts { get; }

        /// <summary>
        /// Commands the last run executed.
        /// </summary>
        public long Commands { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="reply">Reply.</param>
        /// <param name="raisedError">True when the body raised an error.</param>
        /// <param name="attempts">Runs of the body.</param>
        /// <param name="commands">Commands the last run executed.</param>
        /// <exception cref="ArgumentNullException"><paramref name="reply"/> is null.</exception>
        public ScriptRunResult(CommandReply reply, bool raisedError, int attempts, long commands)
        {
            Reply = reply ?? throw new ArgumentNullException(nameof(reply));
            RaisedError = raisedError;
            Attempts = attempts;
            Commands = commands;
        }

        #endregion
    }
}
