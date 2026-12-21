namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// A request to clone a container or a snapshot into a new container.
    /// </summary>
    public class CloneCreateRequest
    {
        #region Public-Members

        /// <summary>Name of the new container (required).</summary>
        public string? Name { get; set; } = null;

        /// <summary>For a clone of the live container: keep the implicit snapshot after the copy.</summary>
        public bool KeepSnapshot { get; set; } = false;

        /// <summary>Wait for the copy to finish (the server answers 201) instead of returning at once (202).</summary>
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
