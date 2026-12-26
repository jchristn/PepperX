namespace PepperX.Warden.Server.DataPlane.Smb
{
    /// <summary>
    /// Whether a connection may watch a container, for a while.
    /// </summary>
    internal sealed class WardenSmbVerdict
    {
        /// <summary>
        /// The answer.
        /// </summary>
        public bool Permitted { get; }

        /// <summary>
        /// The authorization epoch it was found in.
        /// </summary>
        public int Epoch { get; }

        /// <summary>
        /// Tick count until which it is used.
        /// </summary>
        public long UntilMs { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="permitted">Answer.</param>
        /// <param name="epoch">Epoch.</param>
        /// <param name="untilMs">Tick count until which it is used.</param>
        public WardenSmbVerdict(bool permitted, int epoch, long untilMs)
        {
            Permitted = permitted;
            Epoch = epoch;
            UntilMs = untilMs;
        }
    }
}
