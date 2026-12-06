namespace PepperX.Core.DataTypes.Json
{
    /// <summary>
    /// The engine side of <see cref="JsonOperations"/>: resolves keys to document roots. The engine holds the key
    /// locks for the whole operation. A root it returns may be mutated in place by the operation; every key whose
    /// document changed (or was created or deleted) is listed in <see cref="JsonCommandResult.Changes"/>.
    /// </summary>
    public interface IJsonDocumentStore
    {
        /// <summary>
        /// Look a key up.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <param name="root">The document root when the key holds JSON, otherwise null.</param>
        /// <returns>State.</returns>
        JsonDocumentStateEnum TryGet(string key, out JsonValue? root);
    }
}
