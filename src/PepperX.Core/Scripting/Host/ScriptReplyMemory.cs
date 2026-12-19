namespace PepperX.Core.Scripting.Host
{
    using System;
    using System.Threading;

    /// <summary>
    /// The replies of scripts that a connection has not sent yet. Their memory counts toward the limit for all scripts until they begin
    /// to be sent, and toward that of <see cref="UnreadReplies"/> from then on. Thread-safe.
    /// </summary>
    internal sealed class ScriptReplyMemory
    {
        #region Private-Members

        private ScriptAdmission? _Owner = null;
        private string _Scope = String.Empty;
        private long _Bytes = 0;
        private UnreadReply? _Unread = null;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Count a reply. The script that made it still has its own reservation.
        /// </summary>
        /// <param name="owner">Whose memory it is.</param>
        /// <param name="scope">Scope of the script.</param>
        /// <param name="bytes">Size.</param>
        internal void Add(ScriptAdmission owner, string scope, long bytes)
        {
            ArgumentNullException.ThrowIfNull(owner);
            ArgumentNullException.ThrowIfNull(scope);
            if (bytes <= 0) return;
            _Owner = owner;
            _Scope = scope;
            owner.Memory.Add(bytes);
            Interlocked.Add(ref _Bytes, bytes);
        }

        /// <summary>
        /// The replies are sent from now on, which can take as long as the client likes. Other scripts get the memory back, and the
        /// replies count as unread. Call <see cref="Release"/> when they are sent or dropped.
        /// </summary>
        /// <param name="receiver">Who gets the replies.</param>
        /// <param name="size">Memory of what is sent, or null for what was counted.</param>
        /// <returns>False when no script made them, or they are so short that they count nowhere from now on.</returns>
        internal bool BeginSend(IReplyReceiver receiver, long? size = null)
        {
            ArgumentNullException.ThrowIfNull(receiver);
            long bytes = Interlocked.Exchange(ref _Bytes, 0);
            if (bytes == 0) return false;
            _Owner!.Release(bytes);
            long sent = size ?? bytes;
            if (sent < UnreadReplies.SmallestBytes) return false;
            Forget(Interlocked.Exchange(ref _Unread, _Owner.Unread.Add(receiver, _Scope, sent)));
            return true;
        }

        /// <summary>
        /// The replies are sent or dropped.
        /// </summary>
        internal void Release()
        {
            long bytes = Interlocked.Exchange(ref _Bytes, 0);
            if (bytes > 0) _Owner!.Release(bytes);
            Forget(Interlocked.Exchange(ref _Unread, null));
        }

        #endregion

        #region Private-Methods

        private void Forget(UnreadReply? reply)
        {
            if (reply != null) _Owner!.Unread.Remove(reply);
        }

        #endregion
    }
}
