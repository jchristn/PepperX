namespace PepperX.Core.Helpers
{
    using System;

    /// <summary>
    /// This process's boot instance (archive/FILE_PROTOCOLS_PLAN.md FP2.3): an identifier made once when the process starts and never
    /// again, so anything derived from it (the NFS write verifier) changes on every restart.
    /// </summary>
    public static class BootInstance
    {
        #region Public-Members

        /// <summary>
        /// The boot instance ID: 32 hexadecimal digits, random, made at process start.
        /// </summary>
        public static string Id { get; } = Guid.NewGuid().ToString("N");

        /// <summary>
        /// When the process started (when this type was first used), UTC.
        /// </summary>
        public static DateTime StartedUtc { get; } = DateTime.UtcNow;

        #endregion
    }
}
