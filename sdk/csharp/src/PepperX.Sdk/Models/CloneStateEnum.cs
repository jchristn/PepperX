namespace PepperX.Sdk.Models
{
    /// <summary>
    /// The state of a <see cref="CloneRecord"/>.
    /// </summary>
    public enum CloneStateEnum
    {
        /// <summary>The copy is running; the new container is writable already.</summary>
        Copying,

        /// <summary>The copy finished.</summary>
        Ready,

        /// <summary>The copy failed; see <see cref="CloneRecord.Error"/>.</summary>
        Failed
    }
}
