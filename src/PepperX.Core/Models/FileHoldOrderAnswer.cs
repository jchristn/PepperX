namespace PepperX.Core.Models
{
    using System.Text.Json.Serialization;

    /// <summary>
    /// An instance's answer to a <see cref="FileHoldOrder"/>.
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public class FileHoldOrderAnswer
    {
        #region Public-Members

        /// <summary>
        /// Order number.
        /// </summary>
        public long OrderId { get; set; } = 0;

        /// <summary>
        /// Whether the client holds it no more.
        /// </summary>
        public bool Released { get; set; } = false;

        /// <summary>
        /// Why not.
        /// </summary>
        public string? Message { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileHoldOrderAnswer()
        {
        }

        #endregion
    }
}
