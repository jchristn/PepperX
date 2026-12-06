namespace PepperX.Core.Database.Postgresql.Queries
{
    /// <summary>
    /// SQL for <c>json_documents</c> (D28): one row per JSON value holding its stored document (canonical text, then any typed-array tags; see JsonDocumentCodec.EncodeStored). Common
    /// parameters: <c>@id</c> extent id, <c>@doc</c> bytea.
    /// </summary>
    internal static class JsonQueries
    {
        /// <summary>
        /// Read one document.
        /// </summary>
        internal const string Read = "SELECT document FROM json_documents WHERE extent_id = @id;";

        /// <summary>
        /// Read the documents of several values. Parameter <c>@ids</c> text[]. Returns extent id and document.
        /// </summary>
        internal const string ReadMany = "SELECT extent_id, document FROM json_documents WHERE extent_id = ANY(@ids);";

        /// <summary>
        /// Store a document (insert, or replace the row of the value).
        /// </summary>
        internal const string Upsert =
            "INSERT INTO json_documents (extent_id, document) VALUES (@id, @doc) ON CONFLICT (extent_id) DO UPDATE SET document = EXCLUDED.document;";

        /// <summary>
        /// Copy a document to another value. Parameters <c>@src</c>, <c>@dst</c>.
        /// </summary>
        internal const string Copy = "INSERT INTO json_documents (extent_id, document) SELECT @dst, document FROM json_documents WHERE extent_id = @src;";
    }
}
