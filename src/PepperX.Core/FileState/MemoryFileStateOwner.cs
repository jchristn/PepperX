namespace PepperX.Core.FileState
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One instance of a server outside the cluster, in process memory.
    /// </summary>
    internal sealed class MemoryFileStateOwner
    {
        #region Internal-Members

        /// <summary>
        /// SHA-256 of the secret.
        /// </summary>
        internal byte[] SecretHash { get; }

        /// <summary>
        /// SHA-256 of the current token.
        /// </summary>
        internal byte[] TokenHash { get; }

        /// <summary>
        /// When the lease ends.
        /// </summary>
        internal DateTimeOffset ExpiresUtc { get; set; } = DateTimeOffset.MinValue;

        #endregion

        #region Private-Members

        private readonly Dictionary<string, KeyValuePair<long, DateTimeOffset>> _Sequences = new Dictionary<string, KeyValuePair<long, DateTimeOffset>>(StringComparer.Ordinal);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="secretHash">SHA-256 of the secret.</param>
        /// <param name="tokenHash">SHA-256 of the token.</param>
        internal MemoryFileStateOwner(byte[] secretHash, byte[] tokenHash)
        {
            SecretHash = secretHash;
            TokenHash = tokenHash;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Move an item's sequence on.
        /// </summary>
        /// <param name="item">Item.</param>
        /// <param name="sequence">The change's place.</param>
        /// <param name="now">Current time.</param>
        /// <returns>False when a later change was applied already.</returns>
        internal bool Advance(string item, long sequence, DateTimeOffset now)
        {
            KeyValuePair<long, DateTimeOffset> last;
            if (_Sequences.TryGetValue(item, out last) && last.Key >= sequence) return false;
            _Sequences[item] = new KeyValuePair<long, DateTimeOffset>(sequence, now);
            return true;
        }

        /// <summary>
        /// Forget items that did not change for a while.
        /// </summary>
        /// <param name="before">Forget items last changed before this time.</param>
        /// <returns>Items forgotten.</returns>
        internal int Purge(DateTimeOffset before)
        {
            List<string> old = new List<string>();
            foreach (KeyValuePair<string, KeyValuePair<long, DateTimeOffset>> entry in _Sequences)
            {
                if (entry.Value.Value < before) old.Add(entry.Key);
            }
            foreach (string item in old) _Sequences.Remove(item);
            return old.Count;
        }

        #endregion
    }
}
