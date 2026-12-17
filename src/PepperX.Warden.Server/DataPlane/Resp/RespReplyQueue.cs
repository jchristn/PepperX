namespace PepperX.Warden.Server.DataPlane.Resp
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// A ring buffer of <see cref="RespPendingReply"/> in client order, with in-place access to the head so a
    /// multi-reply command can count down without copying. Grows as needed and never shrinks. Not thread-safe: the
    /// handler guards it with its lock.
    /// </summary>
    public sealed class RespReplyQueue
    {
        /// <summary>
        /// Entries queued.
        /// </summary>
        public int Count
        {
            get
            {
                return _Count;
            }
        }

        private RespPendingReply[] _Items = new RespPendingReply[64];
        private int _Head = 0;
        private int _Count = 0;

        /// <summary>
        /// Add an entry at the tail.
        /// </summary>
        /// <param name="entry">Entry.</param>
        public void Enqueue(RespPendingReply entry)
        {
            if (_Count == _Items.Length)
            {
                RespPendingReply[] grown = new RespPendingReply[_Items.Length * 2];
                for (int i = 0; i < _Count; i++) grown[i] = _Items[(_Head + i) % _Items.Length];
                _Items = grown;
                _Head = 0;
            }

            _Items[(_Head + _Count) % _Items.Length] = entry;
            _Count++;
        }

        /// <summary>
        /// The head entry, by reference.
        /// </summary>
        /// <returns>The head.</returns>
        /// <exception cref="InvalidOperationException">The queue is empty.</exception>
        public ref RespPendingReply Head()
        {
            if (_Count == 0) throw new InvalidOperationException("The reply queue is empty.");
            return ref _Items[_Head];
        }

        /// <summary>
        /// Remove the head entry.
        /// </summary>
        /// <exception cref="InvalidOperationException">The queue is empty.</exception>
        public void Dequeue()
        {
            if (_Count == 0) throw new InvalidOperationException("The reply queue is empty.");
            _Items[_Head] = default(RespPendingReply);
            _Head = (_Head + 1) % _Items.Length;
            _Count--;
        }

        /// <summary>
        /// The audit records of the entries with one action, in order.
        /// </summary>
        /// <param name="action">Action.</param>
        /// <returns>The records. Never null.</returns>
        public List<RespScriptRecord> Records(RespReplyActionEnum action)
        {
            List<RespScriptRecord> records = new List<RespScriptRecord>();
            for (int i = 0; i < _Count; i++)
            {
                RespPendingReply entry = _Items[(_Head + i) % _Items.Length];
                if (entry.Action == action && entry.Record != null) records.Add(entry.Record);
            }

            return records;
        }

        /// <summary>
        /// Remove every entry.
        /// </summary>
        public void Clear()
        {
            Array.Clear(_Items);
            _Head = 0;
            _Count = 0;
        }
    }
}
