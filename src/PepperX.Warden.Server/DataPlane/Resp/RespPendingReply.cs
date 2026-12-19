namespace PepperX.Warden.Server.DataPlane.Resp
{
    /// <summary>
    /// One client command's place in the reply order: either Warden's own reply bytes, or the number of node replies
    /// still owed and what to do with them. A value type so queuing a command allocates nothing.
    /// </summary>
    public struct RespPendingReply
    {
        /// <summary>
        /// What to do with the reply.
        /// </summary>
        public RespReplyActionEnum Action { get; set; }

        /// <summary>
        /// Node replies still owed (0 for <see cref="RespReplyActionEnum.Local"/>).
        /// </summary>
        public int Remaining { get; set; }

        /// <summary>
        /// Warden's reply bytes for <see cref="RespReplyActionEnum.Local"/>, else null.
        /// </summary>
        public byte[]? Local { get; set; }

        /// <summary>
        /// For <see cref="RespReplyActionEnum.Hello"/>: the protocol asked for (2 or 3), or 0 when not given.
        /// </summary>
        public int Protocol { get; set; }

        /// <summary>
        /// For <see cref="RespReplyActionEnum.ScriptDenials"/> and <see cref="RespReplyActionEnum.ScriptManaged"/>: what
        /// to audit, else null.
        /// </summary>
        public RespScriptRecord? Record { get; set; }

        /// <summary>
        /// True for a command that runs a script outside a transaction. The node holds a limited number of them.
        /// </summary>
        public bool IsScript { get; set; }
    }
}
