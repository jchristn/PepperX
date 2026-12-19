namespace PepperX.Sdk.Models
{
    /// <summary>
    /// Which cluster key a request was signed with.
    /// </summary>
    public enum ClusterKeyMatchEnum
    {
        /// <summary>
        /// The current key.
        /// </summary>
        Current,

        /// <summary>
        /// The previous key, during a rotation.
        /// </summary>
        Previous
    }
}
