namespace PepperX.Core.Exceptions
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// Too few storage nodes answer to write, or to read, an object now. It never means that the object does not exist. Maps to HTTP 503.
    /// </summary>
    public class StorageUnavailableException : PepperXException
    {
        /// <summary>
        /// Container of the object that cannot be read, or null when the failure is about something else.
        /// </summary>
        public string? ContainerName { get; } = null;

        /// <summary>
        /// The message with the name of the container in it. <see cref="Exception.Message"/> leaves it out, because not every client knows its container by that name: one
        /// that speaks RESP has a database number, and one behind PepperX.Warden has a name of its own.
        /// </summary>
        public string MessageWithContainer
        {
            get
            {
                return _Subject == null || ContainerName == null ? Message : Message.Replace(_Subject, _Subject + " in container '" + ContainerName + "'", StringComparison.Ordinal);
            }
        }

        private readonly string? _Subject = null;

        /// <summary>
        /// Instantiate the exception for an object that cannot be read.
        /// </summary>
        /// <param name="containerName">Container.</param>
        /// <param name="key">Key. Control characters are replaced, and a long key is cut.</param>
        /// <param name="reason">What follows the name of the object.</param>
        /// <param name="inner">What the storage nodes answered.</param>
        public StorageUnavailableException(string containerName, string key, string reason, Exception? inner)
            : base(ApiErrorEnum.StorageUnavailable, 503, SubjectOf(key) + ": " + reason, inner)
        {
            ContainerName = containerName;
            _Subject = SubjectOf(key);
        }

        private static string SubjectOf(string key)
        {
            ArgumentNullException.ThrowIfNull(key);
            string shown = key.Length > 200 ? key.Substring(0, 200) + "..." : key;
            return "Cannot read object '" + String.Create(shown.Length, shown, (Span<char> target, string source) =>
            {
                for (int i = 0; i < source.Length; i++) target[i] = Char.IsControl(source[i]) ? '?' : source[i];
            }) + "'";
        }

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="message">Human-readable message that says what to do.</param>
        /// <param name="inner">What the storage nodes answered.</param>
        public StorageUnavailableException(string message, Exception? inner = null)
            : base(ApiErrorEnum.StorageUnavailable, 503, message, inner)
        {
        }
    }
}
