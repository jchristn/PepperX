namespace Test.Shared.FileProtocols
{
    using System.Collections.Generic;
    using OpenNFS.Client;

    /// <summary>
    /// What an <see cref="NfsTestMount"/> call answered: the NFS status and, as the call allows, a handle, attributes, bytes,
    /// or names.
    /// </summary>
    public sealed class NfsTestResult
    {
        #region Public-Members

        /// <summary>
        /// NFS status.
        /// </summary>
        public OpenNfsV3Status Status { get; }

        /// <summary>
        /// True when the status is OK.
        /// </summary>
        public bool Ok
        {
            get
            {
                return Status == OpenNfsV3Status.Ok;
            }
        }

        /// <summary>
        /// File handle, when the call names an object.
        /// </summary>
        public byte[]? Handle { get; }

        /// <summary>
        /// Attributes, when the server sent them.
        /// </summary>
        public OpenNfsV3Attributes? Attributes { get; }

        /// <summary>
        /// Bytes read.
        /// </summary>
        public byte[]? Data { get; set; } = null;

        /// <summary>
        /// Names listed.
        /// </summary>
        public List<string>? Names { get; set; } = null;

        /// <summary>
        /// The stability a WRITE answered.
        /// </summary>
        public OpenNfsWriteStability? Committed { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="status">Status.</param>
        /// <param name="handle">Handle, or null.</param>
        /// <param name="attributes">Attributes, or null.</param>
        public NfsTestResult(OpenNfsV3Status status, byte[]? handle = null, OpenNfsV3Attributes? attributes = null)
        {
            Status = status;
            Handle = handle;
            Attributes = attributes;
        }

        #endregion
    }
}
