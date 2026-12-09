namespace Test.Shared.Suites.Warden
{
    using System;

    /// <summary>
    /// A WebSocket upgrade refused by the server, with the HTTP status it answered.
    /// </summary>
    public sealed class WardenWsUpgradeException : Exception
    {
        /// <summary>
        /// The upgrade's HTTP status, or 0 when unknown.
        /// </summary>
        public int Status { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="status">HTTP status.</param>
        /// <param name="message">Message.</param>
        public WardenWsUpgradeException(int status, string message)
            : base("WebSocket upgrade refused (" + status + "): " + message)
        {
            Status = status;
        }
    }
}
