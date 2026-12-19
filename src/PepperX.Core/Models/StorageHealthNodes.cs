namespace PepperX.Core.Models
{
    /// <summary>
    /// Storage nodes by state.
    /// </summary>
    public class StorageHealthNodes
    {
        /// <summary>
        /// All but the retired ones.
        /// </summary>
        public int Total { get; set; } = 0;

        /// <summary>
        /// Those that work.
        /// </summary>
        public int Healthy { get; set; } = 0;

        /// <summary>
        /// Those that have not answered for a short time.
        /// </summary>
        public int Suspect { get; set; } = 0;

        /// <summary>
        /// Those that are down.
        /// </summary>
        public int Down { get; set; } = 0;

        /// <summary>
        /// Those that are being emptied, or are empty.
        /// </summary>
        public int Draining { get; set; } = 0;
    }
}
