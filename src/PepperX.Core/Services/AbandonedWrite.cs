namespace PepperX.Core.Services
{
    /// <summary>
    /// A failed write whose file is to be removed (<see cref="AbandonedWrites"/>).
    /// </summary>
    internal sealed class AbandonedWrite
    {
        /// <summary>
        /// Extent identifier.
        /// </summary>
        internal string ExtentId { get; }

        /// <summary>
        /// Location of the file, or null.
        /// </summary>
        internal string? Location { get; }

        /// <summary>
        /// Attempts that failed.
        /// </summary>
        internal int Attempts { get; set; } = 0;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="location">Location of the file, or null.</param>
        internal AbandonedWrite(string extentId, string? location)
        {
            ExtentId = extentId;
            Location = location;
        }
    }
}
