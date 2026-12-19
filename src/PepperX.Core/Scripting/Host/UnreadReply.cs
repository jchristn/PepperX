namespace PepperX.Core.Scripting.Host
{
    using System;
    using System.Diagnostics;

    /// <summary>
    /// One reply that <see cref="UnreadReplies"/> counts.
    /// </summary>
    internal sealed class UnreadReply
    {
        #region Internal-Members

        /// <summary>Who gets the reply.</summary>
        internal IReplyReceiver Receiver { get; }

        /// <summary>Scope of the scripts that made it.</summary>
        internal string Scope { get; }

        /// <summary>Size.</summary>
        internal long Bytes { get; }

        /// <summary>Time since the reply is being sent.</summary>
        internal TimeSpan Age => Stopwatch.GetElapsedTime(_Started);

        /// <summary>Bytes a second that the client has taken so far, on average.</summary>
        internal double Rate => Receiver.SentBytes / Math.Max(0.001, Age.TotalSeconds);

        #endregion

        #region Private-Members

        private readonly long _Started = Stopwatch.GetTimestamp();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="receiver">Who gets the reply.</param>
        /// <param name="scope">Scope of the scripts that made it.</param>
        /// <param name="bytes">Size.</param>
        internal UnreadReply(IReplyReceiver receiver, string scope, long bytes)
        {
            Receiver = receiver ?? throw new ArgumentNullException(nameof(receiver));
            Scope = scope ?? throw new ArgumentNullException(nameof(scope));
            Bytes = bytes;
        }

        #endregion
    }
}
