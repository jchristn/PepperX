namespace PepperX.Core.Services
{
    using System.Threading.Tasks;

    /// <summary>
    /// A caller that waits for a <see cref="LocalLockSlot"/>.
    /// </summary>
    internal sealed class LocalLockWaiter
    {
        #region Internal-Members

        /// <summary>
        /// The slot it waits for.
        /// </summary>
        internal LocalLockSlot Owner { get; }

        /// <summary>
        /// Whether it wants to be the writer.
        /// </summary>
        internal bool Writer { get; }

        /// <summary>
        /// Completes when the caller holds the slot. Its continuation never runs inside the slot's lock.
        /// </summary>
        internal TaskCompletionSource Source { get; } = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="owner">The slot it waits for.</param>
        /// <param name="writer">Whether it wants to be the writer.</param>
        internal LocalLockWaiter(LocalLockSlot owner, bool writer)
        {
            Owner = owner;
            Writer = writer;
        }

        #endregion
    }
}
