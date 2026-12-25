namespace PepperX.Warden.Server.DataPlane.Smb
{
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// Whose an open is, for the state store calls that name only the open.
    /// </summary>
    internal sealed class WardenSmbOpen
    {
        /// <summary>
        /// The session that opened the file.
        /// </summary>
        public WardenSmbSession Session { get; }

        /// <summary>
        /// The container.
        /// </summary>
        public FrontendContainer Container { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="session">Session.</param>
        /// <param name="container">Container.</param>
        public WardenSmbOpen(WardenSmbSession session, FrontendContainer container)
        {
            Session = session;
            Container = container;
        }
    }
}
