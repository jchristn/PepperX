namespace PepperX.Core.FileState
{
    using OpenCIFS.Server;

    /// <summary>
    /// What a <see cref="CifsStateFlow"/> remembers between a refused replace and the read after it.
    /// </summary>
    internal sealed class CifsStateFlowMark
    {
        #region Internal-Members

        /// <summary>
        /// The file whose replace was refused, or null.
        /// </summary>
        internal OpenCifsSharedFileKey? Refused { get; set; } = null;

        /// <summary>
        /// Who sent the CREATE, or null when it is not known yet.
        /// </summary>
        internal string? ClientName { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        internal CifsStateFlowMark()
        {
        }

        #endregion
    }
}
