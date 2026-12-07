namespace PepperX.Sdk.Models
{
    /// <summary>
    /// The mode a PepperX node runs in.
    /// </summary>
    public enum ServerModeEnum
    {
        /// <summary>Durable mode: PostgreSQL and extent files hold everything, and data survives restarts.</summary>
        Durable,

        /// <summary>Memory mode: a single node holds everything in memory, and data is lost when the process stops.</summary>
        Memory
    }
}
