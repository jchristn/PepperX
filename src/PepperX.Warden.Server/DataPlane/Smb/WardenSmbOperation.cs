namespace PepperX.Warden.Server.DataPlane.Smb
{
    using OpenCIFS.Protocol;

    /// <summary>
    /// The SMB request being served, carried from OpenCIFS's callback to the state store calls it makes for the request, which
    /// name only the open.
    /// </summary>
    internal sealed class WardenSmbOperation
    {
        /// <summary>
        /// The session.
        /// </summary>
        public WardenSmbSession Session { get; }

        /// <summary>
        /// The CREATE request, or null for SET_INFO.
        /// </summary>
        public Smb2CreateRequest? Create { get; }

        /// <summary>
        /// Whether the open takes part in share modes: null until decided.
        /// </summary>
        public bool? Shares { get; set; } = null;

        /// <summary>
        /// Whether the open is recorded at all: a caller who may only read leaves no trace that could hold up a writer.
        /// </summary>
        public bool Recorded { get; set; } = false;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="session">Session.</param>
        /// <param name="create">CREATE request, or null.</param>
        public WardenSmbOperation(WardenSmbSession session, Smb2CreateRequest? create)
        {
            Session = session;
            Create = create;
        }
    }
}
