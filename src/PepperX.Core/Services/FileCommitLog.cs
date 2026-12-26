namespace PepperX.Core.Services
{
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Threading;

    /// <summary>
    /// Which files this controller committed lately, by number. Whoever reads a file's row and then looks for buffered writes
    /// can miss both: the row is from before the commit, and the buffer is empty after it. With the number from before the read
    /// it can tell, and read the row again.
    /// </summary>
    internal sealed class FileCommitLog
    {
        #region Internal-Members

        /// <summary>
        /// The number of the last commit. Take it before reading rows.
        /// </summary>
        internal long Mark
        {
            get
            {
                return Interlocked.Read(ref _Last);
            }
        }

        #endregion

        #region Private-Members

        private readonly ConcurrentDictionary<long, long> _Commits = new ConcurrentDictionary<long, long>();
        private readonly int _Keep;
        private long _Last = 0;
        private int _Trimming = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="keep">How many commits back a mark is answered for.</param>
        internal FileCommitLog(int keep = 32768)
        {
            _Keep = keep;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Note a commit, after it succeeded and before the buffer is emptied.
        /// </summary>
        /// <param name="objectId">Object ID.</param>
        internal void Note(long objectId)
        {
            long number = Interlocked.Increment(ref _Last);
            _Commits[objectId] = number;
            if (_Commits.Count <= 2 * _Keep || Interlocked.Exchange(ref _Trimming, 1) == 1) return;
            foreach (KeyValuePair<long, long> pair in _Commits)
            {
                if (pair.Value < number - _Keep) _Commits.TryRemove(pair);
            }
            Volatile.Write(ref _Trimming, 0);
        }

        /// <summary>
        /// Whether a file was committed after a mark.
        /// </summary>
        /// <param name="objectId">Object ID.</param>
        /// <param name="mark">The <see cref="Mark"/> from before the read.</param>
        /// <returns>True when a row read in between can be out of date.</returns>
        internal bool Since(long objectId, long mark)
        {
            return _Commits.TryGetValue(objectId, out long number) && number > mark;
        }

        #endregion
    }
}
