namespace PepperX.Core.Memory
{
    using System.Collections.Generic;
    using System.Threading.Tasks;

    /// <summary>
    /// One caller that waits to enter a <see cref="MemoryScriptRoom"/>.
    /// </summary>
    internal sealed class MemoryScriptRoomWaiter
    {
        #region Internal-Members

        /// <summary>The script, or null for a reader.</summary>
        internal MemoryScriptHold? Hold { get; }

        /// <summary>Completed when the caller is let in.</summary>
        internal TaskCompletionSource<bool> Source { get; } = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Its place in the queue.</summary>
        internal LinkedListNode<MemoryScriptRoomWaiter> Node { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="hold">The script, or null for a reader.</param>
        internal MemoryScriptRoomWaiter(MemoryScriptHold? hold)
        {
            Hold = hold;
            Node = new LinkedListNode<MemoryScriptRoomWaiter>(this);
        }

        #endregion
    }
}
