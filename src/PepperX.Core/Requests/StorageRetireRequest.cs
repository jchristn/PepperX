namespace PepperX.Core.Requests
{
    /// <summary>
    /// Retires a storage node or volume.
    /// </summary>
    public class StorageRetireRequest
    {
        /// <summary>
        /// Give up what only it holds.
        /// </summary>
        public bool ConfirmDataLoss { get; set; } = false;
    }
}
