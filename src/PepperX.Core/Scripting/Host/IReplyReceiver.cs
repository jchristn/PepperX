namespace PepperX.Core.Scripting.Host
{
    using System;

    /// <summary>
    /// A connection that a long reply of a script is sent to.
    /// </summary>
    internal interface IReplyReceiver
    {
        /// <summary>
        /// Name for the log.
        /// </summary>
        string Label { get; }

        /// <summary>
        /// Time since the client last took a part of the reply, or since the start.
        /// </summary>
        TimeSpan SinceProgress { get; }

        /// <summary>
        /// Bytes of the reply that the client has taken since <see cref="StartTracking"/>, when <see cref="ReportsProgress"/>.
        /// </summary>
        long SentBytes { get; }

        /// <summary>
        /// Whether <see cref="SinceProgress"/> and <see cref="SentBytes"/> follow the parts that the client takes. When false, only the
        /// end of a message is seen, and <see cref="SinceProgress"/> is the time that the current one takes.
        /// </summary>
        bool ReportsProgress { get; }

        /// <summary>
        /// Size of the message that is being sent, when not <see cref="ReportsProgress"/>; otherwise 0.
        /// </summary>
        long MessageBytes { get; }

        /// <summary>
        /// Start the time of <see cref="SinceProgress"/> now, as the reply is about to be sent.
        /// </summary>
        void StartTracking();

        /// <summary>
        /// Close the connection, also while a write waits for the client. Returns at once.
        /// </summary>
        void Disconnect();
    }
}
