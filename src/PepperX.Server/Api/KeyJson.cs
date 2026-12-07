namespace PepperX.Server.Api
{
    using System;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// The M24.6 key convention for result shapes built as anonymous objects (the WebSocket and MCP object reads): a
    /// text key is left as it is; for a key that is not valid UTF-8, <c>Key</c> becomes an explicit JSON null and
    /// <c>KeyBase64</c> carries the bytes. Model classes use <see cref="PepperX.Core.Serialization.RedisKeyJsonConverter"/>
    /// instead. This type is thread-safe.
    /// </summary>
    public static class KeyJson
    {
        #region Public-Methods

        /// <summary>
        /// The value to put in a result's <c>Key</c>: the key when it is text, otherwise null (the bytes are added
        /// as <c>KeyBase64</c> by <see cref="WithKey"/>).
        /// </summary>
        /// <param name="key">Key.</param>
        /// <returns>The key or null.</returns>
        public static string? Text(string key)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return RedisKeyCodec.IsText(key) ? key : null;
        }

        /// <summary>
        /// Apply the key convention to a result object whose <c>Key</c> property was set with <see cref="Text"/>.
        /// </summary>
        /// <param name="result">Result object.</param>
        /// <param name="key">The key it carries.</param>
        /// <returns><paramref name="result"/> unchanged for a text key; otherwise a JSON object with <c>Key</c> null and
        /// <c>KeyBase64</c> set.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public static object WithKey(object result, string key)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (RedisKeyCodec.IsText(key)) return result;

            JsonObject obj = JsonSerializer.SerializeToNode(result)!.AsObject();
            obj["Key"] = null;
            obj["KeyBase64"] = RedisKeyCodec.ToBase64(key);
            return obj;
        }

        #endregion
    }
}
