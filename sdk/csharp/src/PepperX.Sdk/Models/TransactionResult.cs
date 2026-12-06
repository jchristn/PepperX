namespace PepperX.Sdk.Models
{
    using System.Collections.Generic;
    using System.Text.Json;

    /// <summary>
    /// The outcome of a transaction. When a watched key changed, <see cref="Executed"/> is false and nothing ran.
    /// Otherwise every command ran, and a command's runtime error is returned in its place
    /// (<see cref="CommandReply.IsError"/>) while later commands still ran, as in Redis.
    /// </summary>
    public class TransactionResult
    {
        #region Public-Members

        /// <summary>Whether the commands ran.</summary>
        public bool Executed { get; set; } = false;

        /// <summary>One reply per command when <see cref="Executed"/>; otherwise null.</summary>
        public List<CommandReply>? Replies { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty result.
        /// </summary>
        public TransactionResult()
        {
        }

        /// <summary>
        /// Parse a transaction response body, <c>{ "Executed": ..., "Replies": [...], "ReplyEncoding": ... }</c>.
        /// </summary>
        /// <param name="body">The response body.</param>
        /// <returns>The result.</returns>
        public static TransactionResult FromResponse(JsonElement body)
        {
            TransactionResult result = new TransactionResult();
            if (body.ValueKind != JsonValueKind.Object) return result;

            string? encoding = null;
            if (body.TryGetProperty("ReplyEncoding", out JsonElement enc) && enc.ValueKind == JsonValueKind.String) encoding = enc.GetString();
            if (body.TryGetProperty("Executed", out JsonElement executed)) result.Executed = executed.ValueKind == JsonValueKind.True;
            if (body.TryGetProperty("Replies", out JsonElement replies) && replies.ValueKind == JsonValueKind.Array)
            {
                result.Replies = new List<CommandReply>();
                foreach (JsonElement reply in replies.EnumerateArray()) result.Replies.Add(new CommandReply(reply, encoding));
            }
            return result;
        }

        #endregion
    }
}
