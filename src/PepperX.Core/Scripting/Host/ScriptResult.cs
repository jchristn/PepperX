namespace PepperX.Core.Scripting.Host
{
    using System;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// What a run gives back.
    /// </summary>
    internal sealed class ScriptResult
    {
        #region Internal-Members

        /// <summary>Reply for the client.</summary>
        internal CommandReply Reply { get; }

        /// <summary>How the script ended.</summary>
        internal ScriptOutcomeEnum Outcome { get; }

        /// <summary>Commands that the script called.</summary>
        internal int Commands { get; }

        /// <summary>Whether the script called a command that can write.</summary>
        internal bool Wrote { get; }

        /// <summary>How often the script ran: more than once after conflicts in Durable mode.</summary>
        internal int Attempts { get; set; } = 1;

        /// <summary>Memory of the reply, in bytes.</summary>
        internal long ReplyBytes { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="reply">Reply.</param>
        /// <param name="outcome">How the script ended.</param>
        /// <param name="commands">Commands called.</param>
        /// <param name="wrote">Whether a command that can write was called.</param>
        internal ScriptResult(CommandReply reply, ScriptOutcomeEnum outcome, int commands = 0, bool wrote = false)
        {
            Reply = reply ?? throw new ArgumentNullException(nameof(reply));
            Outcome = outcome;
            Commands = commands;
            Wrote = wrote;
        }

        #endregion
    }
}
