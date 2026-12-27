namespace PepperX.Warden.Server.DataPlane.Smb
{
    /// <summary>
    /// A delete mark made through this Warden. The delete runs when the last open of the file closes, as this session.
    /// </summary>
    internal sealed class WardenSmbMark
    {
        /// <summary>
        /// Name of the mark on the nodes.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// The session that marked the file, or null when it is not known.
        /// </summary>
        public WardenSmbSession? Session { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="name">Name of the mark on the nodes.</param>
        /// <param name="session">Session, or null.</param>
        public WardenSmbMark(string name, WardenSmbSession? session)
        {
            Name = name;
            Session = session;
        }
    }
}
