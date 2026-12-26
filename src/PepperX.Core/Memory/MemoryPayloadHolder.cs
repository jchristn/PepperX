namespace PepperX.Core.Memory
{
    using PepperX.Core.Enums;

    /// <summary>
    /// A holder of payloads that is no key's entry: the piece lists of a snapshot. Its bytes count as staged bytes.
    /// </summary>
    internal sealed class MemoryPayloadHolder : MemoryHolder
    {
        #region Internal-Members

        /// <inheritdoc />
        internal override ValueTypeEnum HolderType => ValueTypeEnum.String;

        /// <inheritdoc />
        internal override string HolderContainerId => string.Empty;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate, holding nothing yet.
        /// </summary>
        internal MemoryPayloadHolder()
        {
            HolderState = MemoryHolderStateEnum.Pinned;
        }

        #endregion
    }
}
