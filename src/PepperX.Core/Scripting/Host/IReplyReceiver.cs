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
        /// Whether <see cref="SinceProgress"/> and <see cref="SentBytes"/> follow the parts that the client takes. When false, they
        /// only tell when the whole reply has been taken.
        /// </summary>
        bool ReportsProgress { get; }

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
