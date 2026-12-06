namespace PepperX.Core.Services
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// One pub/sub message as a subscriber receives it: the namespace it matched, the pattern (for a pattern
    /// match), the channel, and the payload. Immutable; one instance is shared by every receiver.
    /// </summary>
    public sealed class PubSubMessage
    {
        #region Public-Members

        /// <summary>
        /// How the subscriber matched: <see cref="PubSubKindEnum.Channel"/> (<c>message</c>),
        /// <see cref="PubSubKindEnum.Pattern"/> (<c>pmessage</c>), or <see cref="PubSubKindEnum.Shard"/>
        /// (<c>smessage</c>).
        /// </summary>
        public PubSubKindEnum Kind { get; }

        /// <summary>
        /// The matching pattern for <see cref="PubSubKindEnum.Pattern"/>, otherwise null.
        /// </summary>
        public byte[]? Pattern { get; }

        /// <summary>
        /// The channel the message was published to.
        /// </summary>
        public byte[] Channel { get; }

        /// <summary>
        /// The payload.
        /// </summary>
        public byte[] Payload { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="kind">Match kind.</param>
        /// <param name="pattern">Pattern for a pattern match, otherwise null.</param>
        /// <param name="channel">Channel.</param>
        /// <param name="payload">Payload.</param>
        /// <exception cref="ArgumentNullException">The channel or payload is null.</exception>
        public PubSubMessage(PubSubKindEnum kind, byte[]? pattern, byte[] channel, byte[] payload)
        {
            Kind = kind;
            Pattern = pattern;
            Channel = channel ?? throw new ArgumentNullException(nameof(channel));
            Payload = payload ?? throw new ArgumentNullException(nameof(payload));
        }

        #endregion
    }
}
