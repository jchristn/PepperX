namespace PepperX.Core.Smb
{
    using System;

    /// <summary>
    /// What this controller knows about a file while SMB clients have it open: whether it has writes that are not committed,
    /// the write time to show for them, and the allocation a client asked for.
    /// </summary>
    /// <remarks>
    /// The write time follows Windows. The first write shows in LastWriteTime after <see cref="WriteTimeDelay"/>; later writes
    /// show at the next flush, size change, attribute change, or close.
    /// </remarks>
    internal sealed class SmbOpenFile
    {
        #region Internal-Members

        /// <summary>
        /// How long after the first write a query starts to show its time.
        /// </summary>
        internal static readonly TimeSpan WriteTimeDelay = TimeSpan.FromSeconds(1);

        /// <summary>
        /// Allocation a client asked for, or 0. It lasts until the last close, as on NTFS, which then frees what is not used.
        /// </summary>
        internal long AllocationSize
        {
            get
            {
                lock (_Lock) return _AllocationSize;
            }
            set
            {
                lock (_Lock) _AllocationSize = value;
            }
        }

        /// <summary>
        /// Whether there are writes since the last commit.
        /// </summary>
        internal bool Dirty
        {
            get
            {
                lock (_Lock) return _Dirty;
            }
        }

        #endregion

        #region Private-Members

        private readonly object _Lock = new object();
        private int _Opens = 0;
        private long _AllocationSize = 0;
        private bool _Dirty = false;
        private long _Writes = 0;
        private DateTime? _FirstWriteUtc = null;
        private bool _WroteAfterShown = false;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Count an open.
        /// </summary>
        internal void Open()
        {
            lock (_Lock) _Opens++;
        }

        /// <summary>
        /// Count a close.
        /// </summary>
        /// <returns>Whether it was the last one.</returns>
        internal bool Close()
        {
            lock (_Lock)
            {
                if (_Opens > 0) _Opens--;
                if (_Opens > 0) return false;
                _AllocationSize = 0;
                return true;
            }
        }

        /// <summary>
        /// Note a write, before it is buffered.
        /// </summary>
        /// <param name="nowUtc">Now.</param>
        /// <param name="movesTime">False when the open froze LastWriteTime.</param>
        /// <returns>The write time the buffered bytes get when they are committed without anybody asking, or null when frozen.</returns>
        internal DateTime? NoteWrite(DateTime nowUtc, bool movesTime)
        {
            nowUtc = Storable(nowUtc);
            lock (_Lock)
            {
                _Dirty = true;
                _Writes++;
                if (!movesTime) return null;
                if (!_FirstWriteUtc.HasValue)
                {
                    _FirstWriteUtc = nowUtc;
                    return nowUtc;
                }
                if (!_WroteAfterShown && nowUtc - _FirstWriteUtc.Value < WriteTimeDelay) return _FirstWriteUtc;
                _WroteAfterShown = true;
                return nowUtc;
            }
        }

        /// <summary>
        /// The write time to show instead of the committed one, or null.
        /// </summary>
        /// <param name="nowUtc">Now.</param>
        /// <returns>Time, or null.</returns>
        internal DateTime? ShownWriteTime(DateTime nowUtc)
        {
            lock (_Lock)
            {
                if (!_FirstWriteUtc.HasValue || nowUtc - _FirstWriteUtc.Value < WriteTimeDelay) return null;
                return _FirstWriteUtc;
            }
        }

        /// <summary>
        /// Start a commit: the write time it sets.
        /// </summary>
        /// <param name="nowUtc">Now.</param>
        /// <returns>The commit; give it to <see cref="EndCommit"/> when it succeeded.</returns>
        internal SmbWriteCommit BeginCommit(DateTime nowUtc)
        {
            nowUtc = Storable(nowUtc);
            lock (_Lock)
            {
                DateTime? time = _FirstWriteUtc.HasValue && _WroteAfterShown ? nowUtc : _FirstWriteUtc;
                return new SmbWriteCommit(_Writes, time, _WroteAfterShown);
            }
        }

        /// <summary>
        /// Finish a commit: nothing is pending, unless a write came in meanwhile.
        /// </summary>
        /// <param name="commit">What <see cref="BeginCommit"/> returned.</param>
        internal void EndCommit(SmbWriteCommit commit)
        {
            lock (_Lock)
            {
                if (_Writes != commit.Writes) return;
                _Dirty = false;
                _FirstWriteUtc = null;
                _WroteAfterShown = false;
            }
        }

        #endregion

        #region Private-Methods

        // PostgreSQL keeps microseconds. A time shown before the commit with more digits would change with it, and a client that
        // sees the write time change drops what it has cached.
        private static DateTime Storable(DateTime utc)
        {
            return new DateTime(utc.Ticks - utc.Ticks % TimeSpan.TicksPerMicrosecond, DateTimeKind.Utc);
        }

        #endregion
    }
}
