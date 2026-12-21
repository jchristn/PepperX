namespace PepperX.Core.Requests
{
    using System.Text.Json.Serialization;

    /// <summary>
    /// Clone a container, from one of its snapshots or from its live state.
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public class CloneCreateRequest
    {
        #region Public-Members

        /// <summary>
        /// Name of the new container. Required; it must not exist.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// For a clone of the live container: keep the snapshot taken for it after the copy instead of deleting it. Default false.
        /// Ignored for a clone of a named snapshot, which the clone never deletes.
        /// </summary>
        public bool KeepSnapshot { get; set; } = false;

        /// <summary>
        /// Wait for the copy to finish before answering: 201 when it is Ready, 409 <c>CloneFailed</c> when it failed. Default
        /// false: the answer (202) comes once the copy has started; poll <c>GET /v1.0/containers/{name}/clone</c>, or use an SDK's
        /// wait helper. A wait longer than the client's timeout leaves the copy running; retrying the clone then answers 409
        /// because the container exists, so poll instead.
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
