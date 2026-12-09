namespace PepperX.Warden.Server.DataPlane.Resp
{
    using System;

    /// <summary>
    /// What a tenant may learn about its own RESP connection (D16): the facts Warden's <c>INFO</c>, <c>CLIENT INFO</c>,
    /// and <c>CLIENT LIST</c> answers are built from. A snapshot; not thread-safe.
    /// </summary>
    public sealed class RespConnectionFacts
    {
        /// <summary>Client ID (the node connection's ID, as <c>CLIENT ID</c> returns).</summary>
        public long Id { get; set; } = 0;

        /// <summary>The client's address and port.</summary>
        public string Address { get; set; } = String.Empty;

        /// <summary>The address and port the client connected to (Warden's listener).</summary>
        public string LocalAddress { get; set; } = String.Empty;

        /// <summary>Client name (<c>CLIENT SETNAME</c>).</summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>When the connection was accepted, UTC.</summary>
        public DateTime ConnectedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>When the last command arrived, UTC.</summary>
        public DateTime LastCommandUtc { get; set; } = DateTime.UtcNow;

        /// <summary>The tenant's database index, or -1 when a container was selected by name.</summary>
        public int Database { get; set; } = 0;

        /// <summary>The frontend container selected by name, or null.</summary>
        public string? Container { get; set; } = null;

        /// <summary>Channel subscriptions.</summary>
        public int Subscriptions { get; set; } = 0;

        /// <summary>Pattern subscriptions.</summary>
        public int PatternSubscriptions { get; set; } = 0;

        /// <summary>Shard channel subscriptions.</summary>
        public int ShardSubscriptions { get; set; } = 0;

        /// <summary>Whether a transaction is open.</summary>
        public bool InMulti { get; set; } = false;

        /// <summary>Protocol version (2 or 3).</summary>
        public int Protocol { get; set; } = 2;

        /// <summary>Client library name (<c>CLIENT SETINFO lib-name</c>).</summary>
        public string LibraryName { get; set; } = String.Empty;

        /// <summary>Client library version (<c>CLIENT SETINFO lib-ver</c>).</summary>
        public string LibraryVersion { get; set; } = String.Empty;

        /// <summary>The principal's display name (email or access key), shown as <c>user</c>.</summary>
        public string User { get; set; } = "default";

        /// <summary>Lowercase name of the last command.</summary>
        public string LastCommand { get; set; } = "NULL";

        /// <summary>Commands received on the connection.</summary>
        public long Commands { get; set; } = 0;
    }
}
