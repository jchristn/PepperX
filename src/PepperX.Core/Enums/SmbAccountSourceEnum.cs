namespace PepperX.Core.Enums
{
    /// <summary>
    /// Where an SMB account is defined. Persisted by name.
    /// </summary>
    public enum SmbAccountSourceEnum
    {
        /// <summary>
        /// Created over the API or the dashboard; stored in the database (Durable mode) or in memory (Memory mode).
        /// </summary>
        Api,

        /// <summary>
        /// Defined in <c>Smb.Accounts</c>, with its password in the environment; read-only over the API.
        /// </summary>
        Settings
    }
}
