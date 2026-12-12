namespace PepperX.Core.Memory
{
    using PepperX.Core.Enums;

    /// <summary>
    /// The value held by a <see cref="MemoryEntry"/>. Each subclass keeps its accounted bytes current as it is
    /// mutated (the plan's section 3.3 formula), so an engine accounts a mutation by reading
    /// <see cref="ValueBytes"/> before and after it and passing the difference to
    /// <see cref="MemoryStore.ApplyEntryDelta(MemoryEntry, long)"/>. Values are not thread-safe; the entry's key stripe serializes
    /// access.
    /// </summary>
    public abstract class MemoryValue
    {
        #region Public-Members

        /// <summary>
        /// The value type.
        /// </summary>
        public abstract ValueTypeEnum ValueType { get; }

        /// <summary>
        /// Accounted bytes of the value alone (the entry adds its own overhead).
        /// </summary>
        public abstract long ValueBytes { get; }

        /// <summary>
        /// Members (fields, elements, entries, samples); zero for strings and opaque values.
        /// </summary>
        public abstract long MemberCount { get; }

        #endregion
    }
}
