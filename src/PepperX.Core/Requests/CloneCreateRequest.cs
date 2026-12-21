namespace PepperX.Core.Requests
{
    /// <summary>
    /// Clone a container, from one of its snapshots or from its live state.
    /// </summary>
    public class CloneCreateRequest
    {
        #region Public-Members

        /// <summary>
        /// Name of the new container. Required; it must not exist.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// For a clone of the live container: keep the snapshot taken for it after the copy instead of deleting it. Default false.
        /// </summary>
        public bool KeepSnapshot { get; set; } = false;

        /// <summary>
        /// Wait for the copy to finish before answering. Default false: the answer comes once the copy has started.
        /// </summary>
        public bool Wait { get; set; } = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public CloneCreateRequest()
        {
        }

        #endregion
    }
}
