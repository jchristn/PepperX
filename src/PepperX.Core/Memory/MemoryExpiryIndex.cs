namespace PepperX.Core.Memory
{
    using System;

    /// <summary>
    /// What expires in a Memory store: every live entry with a key expiry, every hash entry with at least
    /// one field expiry (D17), and every set entry with at least one member expiry (D36). Both are uniform sample sets, which is all Redis's active expiry needs: it
    /// samples, it does not scan in order. Maintained by <see cref="MemoryStore"/>; the engine calls
    /// <see cref="MemoryStore.TrackFieldExpiry"/> after changing a hash's field expiries. This type is
    /// thread-safe.
    /// </summary>
    public sealed class MemoryExpiryIndex
    {
        #region Public-Members

        /// <summary>
        /// Live entries that carry a key expiry.
        /// </summary>
        public MemorySampleSet Keys
        {
            get
            {
                return _Keys;
            }
        }

        /// <summary>
        /// Live hash entries with at least one field expiry, and live set entries with at least one member expiry
        /// (D36; an entry holds one type, so one sample set serves both).
        /// </summary>
        public MemorySampleSet HashFields
        {
            get
            {
                return _HashFields;
            }
        }

        #endregion

        #region Private-Members

        private readonly MemorySampleSet _Keys = new MemorySampleSet(1);
        private readonly MemorySampleSet _HashFields = new MemorySampleSet(2);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty index.
        /// </summary>
        public MemoryExpiryIndex()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Add or remove an entry from the key set to match its expiry.
        /// </summary>
        /// <param name="entry">Entry.</param>
        public void TrackKey(MemoryEntry entry)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            if (!entry.Removed && entry.ExpiresAtMs != 0) _Keys.Add(entry);
            else _Keys.Remove(entry);
        }

        /// <summary>
        /// Add or remove a hash or set entry from the field set to match its field or member expiries.
        /// </summary>
        /// <param name="entry">Entry.</param>
        public void TrackFields(MemoryEntry entry)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            MemoryHashValue? hash = entry.Value as MemoryHashValue;
            MemorySetValue? set = entry.Value as MemorySetValue;
            bool tracked = (hash != null && hash.FieldExpiryCount > 0) || (set != null && set.MemberExpiryCount > 0);
            if (!entry.Removed && tracked) _HashFields.Add(entry);
            else _HashFields.Remove(entry);
        }

        /// <summary>
        /// Remove an entry from both sets.
        /// </summary>
        /// <param name="entry">Entry.</param>
        public void Forget(MemoryEntry entry)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            _Keys.Remove(entry);
            _HashFields.Remove(entry);
        }

        #endregion
    }
}
