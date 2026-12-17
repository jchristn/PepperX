namespace PepperX.Core.Requests
{
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Core.Scripting.Host;

    /// <summary>
    /// A transaction for the command interface (D10, D13): REST <c>POST /v1.0/containers/{c}/transaction</c>, the
    /// WebSocket <c>Transaction</c> operation, and the MCP <c>pepperx_transaction</c> tool. The commands run
    /// atomically and isolated, as <c>MULTI</c>/<c>EXEC</c> does, after every watched key is checked; a command's
    /// runtime error is returned in its place and the later commands still run.
    /// </summary>
    public class TransactionRequest
    {
        #region Public-Members

        /// <summary>
        /// Keys whose version must be unchanged, or null.
        /// </summary>
        public List<TransactionWatch>? Watch { get; set; } = null;

        /// <summary>
        /// Commands in order, each with its own key (<see cref="CommandRequest.Key"/>).
        /// </summary>
        public List<CommandRequest>? Commands { get; set; } = null;

        /// <summary>
        /// Rules for every script in <see cref="Commands"/>, as in <see cref="CommandRequest.ScriptContext"/>. Null for none.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? ScriptContext { get; set; } = null;

        #endregion

        #region Internal-Members

        /// <summary>
        /// What <see cref="ScriptContext"/> refused, set by the node once it has accepted the rules.
        /// </summary>
        internal ScriptDenials? ScriptDenials { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty transaction.
        /// </summary>
        public TransactionRequest()
        {
        }

        #endregion
    }
}
