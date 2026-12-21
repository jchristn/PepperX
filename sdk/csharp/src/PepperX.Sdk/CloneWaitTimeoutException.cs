namespace PepperX.Sdk
{
    using System;
    using PepperX.Sdk.Models;

    /// <summary>
    /// Thrown by <see cref="PepperXRestClient.WaitForCloneAsync"/> when the clone is still copying after the timeout.
    /// Only the wait ended: the copy keeps running on the server. Wait again, or read progress with
    /// <see cref="PepperXRestClient.ReadCloneAsync"/>.
    /// </summary>
    public class CloneWaitTimeoutException : TimeoutException
    {
        #region Public-Members

        /// <summary>
        /// The clone container waited for.
        /// </summary>
        public string Container { get; }

        /// <summary>
        /// The last clone record read.
        /// </summary>
        public CloneRecord LastClone { get; }

        /// <summary>
        /// How long the wait lasted.
        /// </summary>
        public TimeSpan Timeout { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="container">The clone container waited for.</param>
        /// <param name="lastClone">The last clone record read.</param>
        /// <param name="timeout">How long the wait lasted.</param>
        public CloneWaitTimeoutException(string container, CloneRecord lastClone, TimeSpan timeout)
            : base("Clone '" + container + "' is still " + (lastClone?.State.ToString() ?? "unknown")
                + " (" + (lastClone?.PercentComplete ?? 0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)
                + "% complete) after " + timeout + "; the copy keeps running on the server.")
        {
            Container = container ?? throw new ArgumentNullException(nameof(container));
            LastClone = lastClone ?? throw new ArgumentNullException(nameof(lastClone));
            Timeout = timeout;
        }

        #endregion
    }
}
