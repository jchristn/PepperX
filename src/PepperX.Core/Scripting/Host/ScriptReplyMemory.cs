namespace PepperX.Core.Scripting.Host
{
    using System;
    using System.Threading;

    /// <summary>
    /// The replies of scripts that a connection has not sent yet. Their memory counts toward the limit for all scripts until then.
    /// Thread-safe.
    /// </summary>
    internal sealed class ScriptReplyMemory
    {
        #region Internal-Members

        /// <summary>
        /// Whether replies count now.
        /// </summary>
        internal bool IsCounted => Interlocked.Read(ref _Bytes) > 0;

        #endregion

        #region Private-Members

        private ScriptAdmission? _Owner = null;
        private long _Bytes = 0;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Count a reply. The script that made it still has its own reservation.
        /// </summary>
        /// <param name="owner">Whose memory it is.</param>
        /// <param name="bytes">Size.</param>
        internal void Add(ScriptAdmission owner, long bytes)
        {
            ArgumentNullException.ThrowIfNull(owner);
            if (bytes <= 0) return;
            _Owner = owner;
            owner.Memory.Add(bytes);
            Interlocked.Add(ref _Bytes, bytes);
        }

        /// <summary>
        /// The replies are sent or dropped.
        /// </summary>
        internal void Release()
        {
            long bytes = Interlocked.Exchange(ref _Bytes, 0);
            if (bytes > 0) _Owner!.Release(bytes);
        }

        #endregion
    }
}
