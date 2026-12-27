namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// One protocol listener in the settings response.
    /// </summary>
    public class ProtocolSettings
    {
        #region Public-Members

        /// <summary>Protocol name: <c>REST</c>, <c>S3</c>, <c>RESP</c>, <c>WebSockets</c>, or <c>MCP</c>.</summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>Whether the listener is enabled.</summary>
        public bool Enabled { get; set; } = false;

        /// <summary>Whether the controller started with the listener; it differs from <see cref="Enabled"/> until a restart. Null from a server that does not report it.</summary>
        public bool? Running { get; set; } = null;

        /// <summary>Hostname the listener binds to.</summary>
        public string Hostname { get; set; } = String.Empty;

        /// <summary>Port the listener binds to.</summary>
        public int Port { get; set; } = 0;

        /// <summary>Port clients connect to, for example a container's published port. 0 from a server that does not report it.</summary>
        public int PublicPort { get; set; } = 0;

        /// <summary>URL scheme, for example <c>http</c> or <c>redis</c>.</summary>
        public string Scheme { get; set; } = String.Empty;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty instance.
        /// </summary>
        public ProtocolSettings()
        {
        }

        #endregion
    }
}
