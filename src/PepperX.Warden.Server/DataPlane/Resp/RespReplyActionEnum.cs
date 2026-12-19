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

        /// <summary>A command that can change the state of the node connection: relay, and tell the client loop the answer.</summary>
        State,

        /// <summary>The same for a command Warden sent for itself: drop the node's reply.</summary>
        StateQuiet,

        /// <summary>Warden's <c>CLIENT ID</c> at setup; keep the number, drop the reply.</summary>
        ClientId,

        /// <summary><c>HELLO</c>: relay, switch the connection's protocol when it succeeded, and tell the client loop the answer.</summary>
        Hello,

        /// <summary>Subscribe or unsubscribe confirmations: check them, remove the tenant prefix from the channel or pattern, and tell the client loop when the last one is there.</summary>
        PubSubConfirm,

        /// <summary><c>PUBSUB CHANNELS</c> and <c>SHARDCHANNELS</c>: remove the prefix from every name.</summary>
        PubSubChannels,

        /// <summary><c>PUBSUB NUMSUB</c> and <c>SHARDNUMSUB</c>: remove the prefix from every channel name.</summary>
        PubSubNumSub,

        /// <summary>Warden's <c>PEPPERX.SCRIPTCONTEXT</c>: tell the waiting script whether the node took it, drop the reply.</summary>
        ScriptContext,

        /// <summary>Warden's <c>PEPPERX.SCRIPTDENIALS</c>: audit the commands the node refused inside scripts, drop the reply.</summary>
        ScriptDenials,

        /// <summary>A <c>SCRIPT</c> or <c>FUNCTION</c> command that changes or stops something: audit its outcome, relay the reply.</summary>
        ScriptManaged,

        /// <summary>A <c>MULTI</c> or <c>DISCARD</c> that later commands did not wait for: relay <c>+OK</c>, close on anything else.</summary>
        TransactionOk,

        /// <summary>An <c>EXEC</c> that later commands did not wait for: relay an answer that ends the transaction, close on anything else.</summary>
        TransactionResult
    }
}
