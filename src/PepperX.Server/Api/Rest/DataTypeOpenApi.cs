namespace PepperX.Server.Api.Rest
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core;
    using WatsonWebserver.Core.OpenApi;

    /// <summary>
    /// OpenAPI schemas, examples, and shared metadata for the data-type surface on REST (D12, D13): the value
    /// envelopes of <c>/object</c>, the command and transaction endpoints, and their error bodies. The schemas are
    /// registered once under <c>components.schemas</c> and referenced by the routes.
    /// </summary>
    public static class DataTypeOpenApi
    {
        #region Public-Members

        /// <summary>
        /// The OpenAPI tag for data-type routes.
        /// </summary>
        public const string Tag = "Data Types";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Register the data-type tag and component schemas.
        /// </summary>
        /// <param name="api">OpenAPI settings.</param>
        /// <exception cref="ArgumentNullException"><paramref name="api"/> is null.</exception>
        public static void Register(OpenApiSettings api)
        {
            if (api == null) throw new ArgumentNullException(nameof(api));
            api.Tags.Add(new OpenApiTag { Name = Tag, Description = "Native Redis data types over REST: structured values as JSON envelopes on the object routes, and the command and transaction endpoints" });
            if (api.Schemas == null) api.Schemas = new Dictionary<string, OpenApiSchemaMetadata>();
            Dictionary<string, OpenApiSchemaMetadata> s = api.Schemas;

            s["ApiErrorResponse"] = Obj("An error. Error is the machine-readable code: BadRequest, NotFound, Conflict, TooLarge, NotImplemented, InternalError, InsufficientStorage, NotSupportedInMode, InvalidValueEnvelope, CommandError, CommandNotAllowed, and the rest of ApiErrorEnum.",
                new string[] { "Error", "Message", "StatusCode" },
                P("Error", Str("Error code, for example CommandError")),
                P("Message", Str("Human-readable message; for CommandError, the Redis error text verbatim")),
                P("StatusCode", Int("HTTP status code")),
                P("Context", Any("Optional details")));
            s["ApiErrorResponse"].Example = new { Error = "CommandError", Message = "WRONGTYPE Operation against a key holding the wrong kind of value", StatusCode = 400 };

            s["HashEnvelope"] = Envelope("Hash", "A hash: field to value. FieldExpiresUtc maps fields to their expiry (hash field expiration).",
                Obj("Fields and values", null), P("FieldExpiresUtc", Map(Str("ISO 8601 UTC expiry"), "Per-field expiry, for fields that have one")));
            s["HashEnvelope"].Example = new { Type = "Hash", Encoding = "Utf8", Count = 2, Value = new { name = "Ada", visits = "42" }, FieldExpiresUtc = new { visits = "2026-12-06T00:00:00.000Z" } };

            s["ListEnvelope"] = Envelope("List", "A list, by position.", Arr(Str("Element"), "Elements in order"));
            s["ListEnvelope"].Example = new { Type = "List", Encoding = "Utf8", Count = 3, Value = new string[] { "job-1", "job-2", "job-3" } };

            s["SetEnvelope"] = Envelope("Set", "A set, ordered by member bytes.", Arr(Str("Member"), "Members"));
            s["SetEnvelope"].Example = new { Type = "Set", Encoding = "Utf8", Count = 2, Value = new string[] { "blue", "red" } };

            OpenApiSchemaMetadata zentry = Obj("A member and its score", new string[] { "Member", "Score" },
                P("Member", Str("Member")),
                P("Score", Any("Score: a JSON number, or the strings \"inf\" and \"-inf\"")));
            s["SortedSetEnvelope"] = Envelope("SortedSet", "A sorted set, ordered by score then member. Geospatial keys read as sorted sets whose scores are 52-bit geohashes.", Arr(zentry, "Members with scores"));
            s["SortedSetEnvelope"].Example = new { Type = "SortedSet", Encoding = "Utf8", Count = 2, Value = new object[] { new { Member = "ada", Score = 120 }, new { Member = "grace", Score = 99.5 } } };

            OpenApiSchemaMetadata xentry = Obj("A stream entry", new string[] { "Id", "Fields" },
                P("Id", Str("Entry id, ms-seq")),
                P("Fields", Arr(Str("Field or value"), "Flat field, value pairs (Redis allows repeated field names)")));
            OpenApiSchemaMetadata xgroup = Obj("A consumer group", new string[] { "Name", "LastDeliveredId" },
                P("Name", Str("Group name")),
                P("LastDeliveredId", Str("Last delivered id")),
                P("EntriesRead", Int("Entries read, or null when unknown")),
                P("Consumers", Arr(Str("Consumer"), "Consumer names")),
                P("Pending", Int("Pending entries (informational; pending entries are not restored on write)")));
            s["StreamEnvelope"] = Envelope("Stream", "A stream, by entry id. Groups are restored on write with their last delivered ids; ids must increase.",
                Arr(xentry, "Entries"), P("LastId", Str("Last id (ignored on write)")), P("Groups", Arr(xgroup, "Consumer groups")));
            s["StreamEnvelope"].Example = new
            {
                Type = "Stream",
                Encoding = "Utf8",
                Count = 2,
                LastId = "1733400000000-1",
                Value = new object[] { new { Id = "1733400000000-0", Fields = new string[] { "temp", "21.5" } }, new { Id = "1733400000000-1", Fields = new string[] { "temp", "21.7" } } },
                Groups = new object[] { new { Name = "workers", LastDeliveredId = "1733400000000-0", EntriesRead = 1, Consumers = new string[] { "w1" }, Pending = 1 } }
            };

            OpenApiSchemaMetadata jsonEnvelope = Obj("A JSON document (RedisJSON); Value is the document itself.", new string[] { "Type", "Value" },
                P("Type", Enum("Json")), P("Value", Any("The document")));
            jsonEnvelope.Example = new { Type = "Json", Value = new { name = "Ada", langs = new string[] { "en", "fr" }, age = 36 } };
            s["JsonEnvelope"] = jsonEnvelope;

            OpenApiSchemaMetadata envelope = new OpenApiSchemaMetadata
            {
                Description = "A structured value as JSON (application/vnd.pepperx.value+json). Read it from GET /object and send the same JSON to PUT /object to create or replace the value. Count, Truncated, and LastId are ignored on write. When any string is not valid UTF-8, Encoding is Base64 and every string in Value is base64.",
                OneOf = new List<OpenApiSchemaMetadata>
                {
                    OpenApiSchemaMetadata.CreateRef("HashEnvelope"),
                    OpenApiSchemaMetadata.CreateRef("ListEnvelope"),
                    OpenApiSchemaMetadata.CreateRef("SetEnvelope"),
                    OpenApiSchemaMetadata.CreateRef("SortedSetEnvelope"),
                    OpenApiSchemaMetadata.CreateRef("StreamEnvelope"),
                    OpenApiSchemaMetadata.CreateRef("JsonEnvelope")
                }
            };
            envelope.Discriminator = new OpenApiDiscriminatorMetadata("Type", new Dictionary<string, string>
            {
                { "Hash", "#/components/schemas/HashEnvelope" },
                { "List", "#/components/schemas/ListEnvelope" },
                { "Set", "#/components/schemas/SetEnvelope" },
                { "SortedSet", "#/components/schemas/SortedSetEnvelope" },
                { "Stream", "#/components/schemas/StreamEnvelope" },
                { "Json", "#/components/schemas/JsonEnvelope" }
            });
            s["ValueEnvelope"] = envelope;

            OpenApiSchemaMetadata argument = new OpenApiSchemaMetadata
            {
                Description = "A string or a number",
                OneOf = new List<OpenApiSchemaMetadata> { Str("String argument"), Num("Numeric argument, passed as its JSON text") }
            };

            s["CommandRequest"] = Obj("One data-type command. The key is in Key or KeyBase64 (or, on REST /command, the key or keyBase64 query parameter); every source given must name the same bytes, otherwise 400. \"Key\": \"\" is the empty key; an absent or null Key means a keyless command. Arguments are the remaining arguments. Keyless commands (FT.*, TS.MGET, TS.MRANGE, TS.MREVRANGE, TS.QUERYINDEX, KEYS, SCAN, DBSIZE, RANDOMKEY, FLUSHDB) have no key; sending one is 400.",
                new string[] { "Command" },
                P("Key", NullableStr("The key; \"\" is the empty key; null or absent for a keyless command")),
                P("KeyBase64", NullableStr("The key bytes in standard or URL-safe base64, for a key that is not valid UTF-8; \"\" is the empty key. Invalid base64 is 400")),
                P("Command", Str("Command name, case-insensitive. \"XGROUP CREATE\" names a subcommand.")),
                P("Arguments", Arr(argument, "Remaining arguments, strings or numbers")),
                P("ArgumentEncoding", Enum("Utf8", "Base64")));
            s["CommandRequest"].Example = new { Command = "HINCRBY", Arguments = new object[] { "visits", 1 } };

            s["CommandResponse"] = Obj("A command's reply as typed JSON: strings, numbers (\"inf\", \"-inf\", \"nan\" as strings), null, booleans, arrays, and objects (maps; arrays of [key, value] pairs when a key is not a string). ReplyEncoding is Base64 when any string was not valid UTF-8, and then every string is base64.",
                new string[] { "Reply" },
                P("Reply", Any("The reply")),
                P("ReplyEncoding", Enum("Base64")));
            s["CommandResponse"].Example = new { Reply = 43 };

            s["IndexListResponse"] = Obj("The container's Query Engine indexes (FT._LIST).", new string[] { "Indexes" },
                P("Indexes", Arr(Str("Index name"), "Index names")));
            s["IndexListResponse"].Example = new { Indexes = new string[] { "idx:products" } };

            s["IndexInfoResponse"] = Obj("One index: the FT.INFO fields with Redis's names (index_name, index_options, index_definition, attributes, num_docs, max_doc_id, num_terms, num_records, indexing, percent_indexed, hash_indexing_failures, cursor_stats, dialect_stats, and the rest). Memory figures are estimates.",
                new string[] { "index_name" },
                P("index_name", Str("Index name")),
                P("index_definition", Any("key_type, prefixes, default_score, and the other definition fields")),
                P("attributes", Arr(Any("One attribute: identifier, attribute, type, and its options"), "Schema attributes")),
                P("num_docs", Int("Indexed documents")),
                P("indexing", Int("1 while existing keys are being indexed in the background")),
                P("percent_indexed", Num("Background indexing progress, 0 to 1")),
                P("PrefixesBase64", Arr(NullableStr("Base64 of a prefix that is not valid UTF-8; null for a text prefix"), "Present only when a prefix in index_definition.prefixes is not valid UTF-8 (that prefix is null there): a list parallel to the prefixes")));

            s["TransactionWatch"] = Obj("A watched key: the transaction runs only if the key still has this version. Give Key or KeyBase64 (both only when they name the same bytes).", new string[] { "Version" },
                P("Key", NullableStr("Key; \"\" is the empty key")),
                P("KeyBase64", NullableStr("The key bytes in standard or URL-safe base64, for a key that is not valid UTF-8")),
                P("Version", Int("Version from x-pepperx-version or metadata; 0 when the key did not exist")));

            s["TransactionRequest"] = Obj("Commands that run atomically, as MULTI/EXEC. A command that does not parse discards the transaction (400 CommandError, EXECABORT); runtime errors are returned in place and later commands still run.",
                new string[] { "Commands" },
                P("Watch", Arr(OpenApiSchemaMetadata.CreateRef("TransactionWatch"), "Watched keys")),
                P("Commands", Arr(OpenApiSchemaMetadata.CreateRef("CommandRequest"), "Commands in order, each with its Key")));
            s["TransactionRequest"].Example = new
            {
                Watch = new object[] { new { Key = "stock:42", Version = 17 } },
                Commands = new object[]
                {
                    new { Key = "stock:42", Command = "DECRBY", Arguments = new object[] { 1 } },
                    new { Key = "orders", Command = "RPUSH", Arguments = new object[] { "order-981" } }
                }
            };

            s["TransactionResponse"] = Obj("Executed is false and Replies null when a watched key changed. A command's runtime error appears in Replies as { \"Error\": \"...\" }.",
                new string[] { "Executed", "Replies" },
                P("Executed", Bool("Whether the commands ran")),
                P("Replies", Arr(Any("Reply"), "One reply per command, or null")),
                P("ReplyEncoding", Enum("Base64")));
            s["TransactionResponse"].Example = new { Executed = true, Replies = new object[] { 6, 12 } };

            s["ObjectWriteResponse"] = Obj("Result of a write.", new string[] { "ExtentId", "Key", "ValueType", "Version" },
                P("ExtentId", Str("Extent id")),
                P("Key", NullableStr("Key; null when the key is not valid UTF-8, and then KeyBase64 holds its bytes")),
                P("KeyBase64", Str("The key bytes in standard base64; present only when the key is not valid UTF-8")),
                P("ContainerId", Str("Container id")),
                P("SizeBytes", Int("Payload bytes; for a structured value, the member byte total")),
                P("Sha256", Str("SHA-256 of a string payload")),
                P("Md5", Str("MD5 of a string payload")),
                P("ContentType", Str("Content type")),
                P("Replaced", Bool("Whether an existing value was replaced")),
                P("ValueType", Str("String, Hash, List, Set, SortedSet, Stream, ...")),
                P("Version", Int("Version after the write")),
                P("ExpiresUtc", Str("Expiry, or null")),
                P("MemberCount", Int("Members of a structured value")),
                P("Deleted", Bool("True when an empty envelope deleted the key")),
                P("VersionId", Str("The version the write created, or \"null\" in an unversioned or suspended container")),
                P("FileAttributes", OpenApiSchemaMetadata.CreateRef("FileAttributes")));

            // FP4.7: the file attributes every object carries, and the metadata block that holds them.
            s["FileAttributes"] = Obj("An object's file attributes (FILE_PROTOCOLS_PLAN.md FP1.6, FP4.7), the same on every protocol. In a response every property is set; in a metadata update only Mode, Uid, Gid, AccessedUtc, ModifiedUtc, and DosAttributes may be, and a property left out keeps its value. Attributes belong to the object, not to one version; changing them changes neither the ETag nor the version ID. Null for a structured value.", null,
                P("ObjectId", Int("Object ID: stable across overwrites and renames, the same for every hard link of the object. Read-only")),
                P("Kind", Str("File for every object (read-only)")),
                P("Mode", Str("Permission bits as four octal digits, for example 0644")),
                P("Uid", Int("Owner, 0 to 4294967294")),
                P("Gid", Int("Group, 0 to 4294967294")),
                P("LinkCount", Int("Hard link count. Read-only")),
                P("AccessedUtc", Str("Last access time, ISO 8601 UTC")),
                P("ModifiedUtc", Str("Last content change time, ISO 8601 UTC")),
                P("ChangedUtc", Str("Last attribute or content change time, ISO 8601 UTC. Read-only")),
                P("BirthUtc", Str("Creation time of the object, kept across overwrites, ISO 8601 UTC. Read-only")),
                P("ChangeCounter", Int("The object's change counter, which every change raises. Read-only")),
                P("DosAttributes", Arr(Enum("ReadOnly", "Hidden", "System", "Archive", "Temporary", "Offline", "NotContentIndexed"), "Windows attributes by name")));
            s["FileAttributes"].Example = new { ObjectId = 4711, Kind = "File", Mode = "0644", Uid = 1000, Gid = 1000, LinkCount = 1, AccessedUtc = "2026-12-20T09:00:00.0000000Z", ModifiedUtc = "2026-12-20T09:00:00.0000000Z", ChangedUtc = "2026-12-20T09:00:00.0000000Z", BirthUtc = "2026-12-19T17:30:00.0000000Z", ChangeCounter = 3, DosAttributes = new string[0] };

            s["ObjectMetadata"] = Obj("An object's metadata, as GET .../object/metadata, a listing, and the WebSocket and MCP metadata reads return it. Etag is what S3 reports: the MD5 of content written whole, the multipart ETag of a multipart upload, or for content written in place through the file data path (inline or a piece list) a tag of the object ID and change counter (32 hex digits and -0) that every content change moves and an attribute, tag, or metadata change or a compaction leaves.", new string[] { "Key", "ExtentId", "ContainerId", "SizeBytes", "ValueType", "Version" },
                P("Key", NullableStr("Key; null when the key is not valid UTF-8, and then KeyBase64 holds its bytes")),
                P("KeyBase64", Str("The key bytes in standard base64; present only when the key is not valid UTF-8")),
                P("ExtentId", Str("Extent id of the version")),
                P("ContainerId", Str("Container id")),
                P("SizeBytes", Int("Content bytes; for a structured value, the member byte total")),
                P("Sha256", Str("SHA-256 of content written whole; empty for content written in place")),
                P("Md5", Str("MD5 of content written whole")),
                P("Etag", Str("The S3 ETag when it is not the MD5 (multipart, or content written in place); see the schema description")),
                P("ContentType", Str("Content type")),
                P("Labels", Arr(Str("Label"), "Labels")),
                P("Tags", Map(Str("Value"), "Tags")),
                P("Object", Any("The freeform metadata object, or null")),
                P("ValueType", Str("String, Hash, List, Set, SortedSet, Stream, ...")),
                P("Version", Int("Version")),
                P("VersionId", Str("Version ID, or null for the null version")),
                P("ExpiresUtc", Str("Expiry, or null")),
                P("FileAttributes", OpenApiSchemaMetadata.CreateRef("FileAttributes")));

            s["WriteObjectRequest"] = Obj("Write request. For a string, DataBase64 holds the payload. For a structured value, Value holds the whole envelope (or, with ValueType, only its inner Value).", null,
                P("ContentType", Str("Payload content type; application/vnd.pepperx.value+json makes DataBase64 an envelope")),
                P("DataBase64", Str("Base64 payload")),
                P("ValueType", Str("Structured value type (Hash, List, Set, SortedSet, Stream)")),
                P("Value", Any("The envelope, or its inner Value with ValueType")),
                P("Labels", Arr(Str("Label"), "Labels")),
                P("Tags", Map(Str("Value"), "Tags")),
                P("Object", Any("Freeform metadata object")),
                P("NoOverwrite", Bool("Fail if the key exists")),
                P("TtlSeconds", Int("Time to live in seconds")),
                P("ExpiresUtc", Str("Absolute expiry")),
                P("NoExpiry", Bool("Never expire")),
                P("UserMetadata", Map(Str("Value"), "User metadata (S3 x-amz-meta-*): names stored lowercase, the pepperx- prefix reserved, at most Storage.MaxUserMetadataBytes bytes. Strings only")),
                P("ContentDisposition", Str("Content-Disposition returned on reads. Strings only")),
                P("ContentEncoding", Str("Content-Encoding returned on reads; the bytes are stored as sent. Strings only")),
                P("ContentLanguage", Str("Content-Language returned on reads. Strings only")),
                P("CacheControl", Str("Cache-Control returned on reads. Strings only")),
                P("ExpiresHeader", Str("The Expires header returned on reads, stored verbatim; does not expire the object. Strings only")));
            s["WriteObjectRequest"].Example = new { ValueType = "Hash", Value = new { name = "Ada", visits = "42" }, Labels = new string[] { "people" } };
        }

        /// <summary>
        /// Request body of <c>PUT /object</c>: raw bytes, or a value envelope.
        /// </summary>
        /// <returns>Body metadata.</returns>
        public static OpenApiRequestBodyMetadata ObjectWriteBody()
        {
            OpenApiRequestBodyMetadata body = new OpenApiRequestBodyMetadata
            {
                Description = "The payload. Any content type stores a string; application/vnd.pepperx.value+json stores a structured value from its envelope.",
                Required = true,
                Content = new Dictionary<string, OpenApiMediaTypeMetadata>()
            };
            body.Content[Constants.OctetStreamContentType] = new OpenApiMediaTypeMetadata { Schema = Binary() };
            body.Content[Constants.ValueEnvelopeContentType] = new OpenApiMediaTypeMetadata
            {
                Schema = OpenApiSchemaMetadata.CreateRef("ValueEnvelope"),
                Example = new { Type = "Hash", Value = new { name = "Ada", visits = "42" } }
            };
            return body;
        }

        /// <summary>
        /// Request body of <c>POST /object</c>.
        /// </summary>
        /// <returns>Body metadata.</returns>
        public static OpenApiRequestBodyMetadata WriteObjectRequestBody()
        {
            return OpenApiRequestBodyMetadata.Json(OpenApiSchemaMetadata.CreateRef("WriteObjectRequest"), "Write request", true);
        }

        /// <summary>
        /// The 200 response of <c>GET /object</c>: bytes for a string, an envelope for a structured value.
        /// </summary>
        /// <returns>Response metadata.</returns>
        public static OpenApiResponseMetadata ObjectReadResponse()
        {
            OpenApiResponseMetadata response = new OpenApiResponseMetadata
            {
                Description = "A string's bytes, or a structured value's envelope",
                Content = new Dictionary<string, OpenApiMediaTypeMetadata>(),
                Headers = new Dictionary<string, OpenApiHeaderMetadata>()
            };
            response.Content[Constants.OctetStreamContentType] = new OpenApiMediaTypeMetadata { Schema = Binary() };
            response.Content[Constants.ValueEnvelopeContentType] = new OpenApiMediaTypeMetadata
            {
                Schema = OpenApiSchemaMetadata.CreateRef("ValueEnvelope"),
                Example = new { Type = "SortedSet", Encoding = "Utf8", Count = 2, Value = new object[] { new { Member = "ada", Score = 120 }, new { Member = "grace", Score = 99.5 } } }
            };
            response.Headers[Constants.ValueTypeHeader] = Header("Value type: String, Hash, List, Set, SortedSet, Stream, ...");
            response.Headers[Constants.VersionHeader] = Header("The value's version, for a transaction's Watch");
            response.Headers[Constants.MemberCountHeader] = Header("Total member count of a structured value");
            response.Headers["ETag"] = Header("MD5 of the JSON body of a structured value");
            response.Headers["Content-Disposition"] = Header("A string's stored Content-Disposition, when set");
            response.Headers["Content-Encoding"] = Header("A string's stored Content-Encoding, when set (the bytes are sent as stored)");
            response.Headers["Content-Language"] = Header("A string's stored Content-Language, when set");
            response.Headers["Cache-Control"] = Header("A string's stored Cache-Control, when set");
            response.Headers["Expires"] = Header("A string's stored Expires header, verbatim, when set (the object's own expiry is x-pepperx-expires-utc)");
            response.Headers[Constants.UserMetadataHeaderPrefix + "{name}"] = Header("A string's user metadata entry {name}, one header per entry");
            return response;
        }

        /// <summary>
        /// Request body of <c>POST /command</c>.
        /// </summary>
        /// <returns>Body metadata.</returns>
        public static OpenApiRequestBodyMetadata CommandRequestBody()
        {
            OpenApiRequestBodyMetadata body = OpenApiRequestBodyMetadata.Json(OpenApiSchemaMetadata.CreateRef("CommandRequest"), "The command", true);
            if (body.Content != null && body.Content.TryGetValue(Constants.JsonContentType, out OpenApiMediaTypeMetadata? media) && media != null)
            {
                media.Example = new { Command = "HINCRBY", Arguments = new object[] { "visits", 1 } };
            }
            return body;
        }

        /// <summary>
        /// Request body of <c>POST /transaction</c>.
        /// </summary>
        /// <returns>Body metadata.</returns>
        public static OpenApiRequestBodyMetadata TransactionRequestBody()
        {
            return OpenApiRequestBodyMetadata.Json(OpenApiSchemaMetadata.CreateRef("TransactionRequest"), "The transaction", true);
        }

        /// <summary>
        /// A JSON response with the component schema of that name.
        /// </summary>
        /// <param name="description">Description.</param>
        /// <param name="schema">Component schema name.</param>
        /// <returns>Response metadata.</returns>
        public static OpenApiResponseMetadata Json(string description, string schema)
        {
            return OpenApiResponseMetadata.Json(description, OpenApiSchemaMetadata.CreateRef(schema));
        }

        /// <summary>
        /// An error response (<c>ApiErrorResponse</c>).
        /// </summary>
        /// <param name="description">When it happens.</param>
        /// <returns>Response metadata.</returns>
        public static OpenApiResponseMetadata Error(string description)
        {
            return OpenApiResponseMetadata.Json(description, OpenApiSchemaMetadata.CreateRef("ApiErrorResponse"));
        }

        #endregion

        #region Private-Methods

        private static KeyValuePair<string, OpenApiSchemaMetadata> P(string name, OpenApiSchemaMetadata schema)
        {
            return new KeyValuePair<string, OpenApiSchemaMetadata>(name, schema);
        }

        private static OpenApiSchemaMetadata Obj(string description, string[]? required, params KeyValuePair<string, OpenApiSchemaMetadata>[] properties)
        {
            OpenApiSchemaMetadata schema = new OpenApiSchemaMetadata { Type = "object", Description = description, Properties = new Dictionary<string, OpenApiSchemaMetadata>() };
            foreach (KeyValuePair<string, OpenApiSchemaMetadata> p in properties) schema.Properties[p.Key] = p.Value;
            if (required != null && required.Length > 0) schema.Required = new List<string>(required);
            return schema;
        }

        private static OpenApiSchemaMetadata Envelope(string type, string description, OpenApiSchemaMetadata value, params KeyValuePair<string, OpenApiSchemaMetadata>[] extra)
        {
            List<KeyValuePair<string, OpenApiSchemaMetadata>> props = new List<KeyValuePair<string, OpenApiSchemaMetadata>>
            {
                P("Type", Enum(type)),
                P("Encoding", Enum("Utf8", "Base64")),
                P("Count", Int("Total member count, even when paged or truncated (ignored on write)")),
                P("Truncated", Bool("True when the body stops at Storage.MaxRenderMembers (ignored on write)")),
                P("Value", value)
            };
            props.AddRange(extra);
            return Obj(description, new string[] { "Type", "Value" }, props.ToArray());
        }

        private static OpenApiSchemaMetadata Str(string description)
        {
            return new OpenApiSchemaMetadata { Type = "string", Description = description };
        }

        private static OpenApiSchemaMetadata NullableStr(string description)
        {
            return new OpenApiSchemaMetadata { Type = "string", Nullable = true, Description = description };
        }

        private static OpenApiSchemaMetadata Int(string description)
        {
            return new OpenApiSchemaMetadata { Type = "integer", Format = "int64", Description = description };
        }

        private static OpenApiSchemaMetadata Num(string description)
        {
            return new OpenApiSchemaMetadata { Type = "number", Description = description };
        }

        private static OpenApiSchemaMetadata Bool(string description)
        {
            return new OpenApiSchemaMetadata { Type = "boolean", Description = description };
        }

        private static OpenApiSchemaMetadata Any(string description)
        {
            return new OpenApiSchemaMetadata { Description = description };
        }

        private static OpenApiSchemaMetadata Binary()
        {
            return new OpenApiSchemaMetadata { Type = "string", Format = "binary" };
        }

        private static OpenApiSchemaMetadata Arr(OpenApiSchemaMetadata items, string description)
        {
            return new OpenApiSchemaMetadata { Type = "array", Items = items, Description = description };
        }

        private static OpenApiSchemaMetadata Map(OpenApiSchemaMetadata values, string description)
        {
            // Watson's schema model has no additionalProperties; the description carries the value shape.
            return new OpenApiSchemaMetadata { Type = "object", Description = description + " (" + (values.Description ?? "values") + ")" };
        }

        private static OpenApiSchemaMetadata Enum(params string[] values)
        {
            OpenApiSchemaMetadata schema = new OpenApiSchemaMetadata { Type = "string", Enum = new List<object>() };
            foreach (string v in values) schema.Enum.Add(v);
            return schema;
        }

        private static OpenApiHeaderMetadata Header(string description)
        {
            return new OpenApiHeaderMetadata { Description = description, Schema = new OpenApiSchemaMetadata { Type = "string" } };
        }

        #endregion
    }
}
