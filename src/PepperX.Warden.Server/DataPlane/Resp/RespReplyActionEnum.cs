namespace PepperX.Warden.Server.DataPlane.Resp
{
    /// <summary>
    /// What the RESP handler does with the reply (or replies) that answer one client command, in client order.
    /// </summary>
    public enum RespReplyActionEnum
    {
        /// <summary>Relay the node's reply bytes unchanged.</summary>
        Relay,

        /// <summary>Warden's own reply; nothing comes from the node.</summary>
        Local,

        /// <summary>A command Warden sent for itself; drop the node's reply.</summary>
        Swallow,

        /// <summary>Warden's <c>CLIENT ID</c> at setup; keep the number, drop the reply.</summary>
        ClientId,

        /// <summary><c>HELLO</c>: relay, and switch the connection's protocol when it succeeded.</summary>
        Hello,

        /// <summary>Subscribe or unsubscribe confirmations: remove the tenant prefix from the channel or pattern.</summary>
        PubSubConfirm,

        /// <summary><c>PUBSUB CHANNELS</c> and <c>SHARDCHANNELS</c>: remove the prefix from every name.</summary>
        PubSubChannels,

        /// <summary><c>PUBSUB NUMSUB</c> and <c>SHARDNUMSUB</c>: remove the prefix from every channel name.</summary>
        PubSubNumSub
    }
}
