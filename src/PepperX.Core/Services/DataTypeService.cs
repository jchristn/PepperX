namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Security.Cryptography;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Responses;
    using PepperX.Core.Scripting;
    using PepperX.Core.Scripting.Functions;
    using PepperX.Core.Scripting.Host;
    using PepperX.Core.Settings;
    using PepperX.Core.Telemetry;

    /// <summary>
    /// The data-type surface the non-RESP protocols share: the command interface (D13, D33) and structured-value
    /// reads and writes as JSON envelopes (D12). REST, WebSockets, and MCP call the same methods, so they accept,
    /// refuse, and reply identically; every command is parsed by <see cref="DataTypeCommandParser"/> and runs on
    /// the mode's <see cref="IDataTypeEngine"/>.
    /// </summary>
    public sealed class DataTypeService
    {
        #region Public-Members

        /// <summary>
        /// The engine.
        /// </summary>
        public IDataTypeEngine Engine
        {
            get
            {
                return _Engine;
            }
        }

        #endregion

        #region Internal-Members

        /// <summary>
        /// Word before the name of a script command that comes with rules (<see cref="CommandRequest.ScriptContext"/>).
        /// </summary>
        internal const string ScriptContextCommand = "PEPPERX.SCRIPTCONTEXT";

        /// <summary>
        /// The node's scripts and functions, or null until the RESP handler has them (<see cref="AttachScripts"/>).
        /// </summary>
        internal ScriptAccess? Scripts { get; private set; } = null;

        #endregion

        #region Private-Members

        private static readonly TimeSpan _MaxFunctionListTime = TimeSpan.FromSeconds(5);
        private Action? _MakeRoom = null;
        private static readonly Dictionary<string, DataTypeCommandSpec> _ScriptSpecs = ScriptCommandParser.Specs.ToDictionary(spec => spec.Name, StringComparer.Ordinal);
        private static readonly Dictionary<string, string> _NotAllowed = BuildNotAllowed();
        private static readonly HashSet<string> _KeylessCommands = new HashSet<string>(StringComparer.Ordinal)
        {
            "TS.MGET", "TS.MRANGE", "TS.MREVRANGE", "TS.QUERYINDEX"
        };
        private static readonly HashSet<string> _NumKeysFirst = new HashSet<string>(StringComparer.Ordinal)
        {
            "LMPOP", "ZMPOP", "SINTERCARD", "ZINTERCARD", "ZUNION", "ZINTER", "ZDIFF", "MSETEX"
        };

        private readonly IDataTypeEngine _Engine;
        private readonly IMetadataDatabaseDriver _Db;
        private readonly ContainerService _Containers;
        private readonly ObjectWriteService _Writes;
        private readonly PepperXSettings _Settings;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="engine">The mode's data-type engine.</param>
        /// <param name="db">Metadata database (container lookups).</param>
        /// <param name="containers">Container service (auto-creation, P1).</param>
        /// <param name="writes">Object write service (envelope writes share its validation and expiry rules).</param>
        /// <param name="settings">Settings (<c>Storage.MaxRenderMembers</c>, <c>Resp.MaxTransactionCommands</c>).</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public DataTypeService(IDataTypeEngine engine, IMetadataDatabaseDriver db, ContainerService containers, ObjectWriteService writes, PepperXSettings settings)
        {
            _Engine = engine ?? throw new ArgumentNullException(nameof(engine));
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            _Containers = containers ?? throw new ArgumentNullException(nameof(containers));
            _Writes = writes ?? throw new ArgumentNullException(nameof(writes));
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Run one command (REST <c>/command</c>, WebSocket <c>Command</c>, MCP <c>pepperx_command</c>). The
        /// container is created when it does not exist (P1). The reply uses the RESP3 shapes; map it with
        /// <see cref="CommandReplyJsonMapper.ToResponseJson"/>.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="request">The command; its <see cref="CommandRequest.Key"/> is the key, or null.</param>
        /// <param name="source">Calling protocol.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The reply.</returns>
        /// <exception cref="CommandNotAllowedException">A blocking, pub/sub, connection, server, scripting, or transaction-control command.</exception>
        /// <exception cref="CommandException">A Redis error (unknown command, arity, arguments, WRONGTYPE, ...), with Redis's text.</exception>
        /// <exception cref="ArgumentException">The request is malformed (no command, an argument that is not a string or number).</exception>
        public async Task<CommandReply> ExecuteAsync(string containerName, CommandRequest request, CommandSourceEnum source, CancellationToken token = default)
        {
            return await ExecuteAsync(containerName, request, source, null, token).ConfigureAwait(false);
        }

        /// <summary>
        /// <see cref="ExecuteAsync(string, CommandRequest, CommandSourceEnum, CancellationToken)"/> with the response body. Dispose the
        /// result once the body is sent: the reply of a script counts as script memory until then.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="request">The command.</param>
        /// <param name="source">Calling protocol.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The response body.</returns>
        /// <exception cref="CommandNotAllowedException">The command is not allowed on the command interface.</exception>
        /// <exception cref="CommandException">A Redis error, with Redis's text.</exception>
        /// <exception cref="ArgumentException">The request is malformed.</exception>
        public async Task<CommandJson> ExecuteJsonAsync(string containerName, CommandRequest request, CommandSourceEnum source, CancellationToken token = default)
        {
            ScriptReplyMemory memory = new ScriptReplyMemory();
            try
            {
                return new CommandJson(CommandReplyJsonMapper.ToResponseJson(await ExecuteAsync(containerName, request, source, memory, token).ConfigureAwait(false)), memory);
            }
            catch (Exception)
            {
                memory.Release();
                throw;
            }
        }

        /// <summary>
        /// <see cref="TransactionAsync(string, TransactionRequest, CommandSourceEnum, CancellationToken)"/> with the response body. Dispose
        /// the result once the body is sent.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="request">The transaction.</param>
        /// <param name="source">Calling protocol.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The response body.</returns>
        /// <exception cref="CommandNotAllowedException">A command is not allowed on the command interface.</exception>
        /// <exception cref="CommandException">The transaction was discarded.</exception>
        /// <exception cref="ArgumentException">The request is malformed.</exception>
        public async Task<CommandJson> TransactionJsonAsync(string containerName, TransactionRequest request, CommandSourceEnum source, CancellationToken token = default)
        {
            ScriptReplyMemory memory = new ScriptReplyMemory();
            try
            {
                DataTypeTransactionResult result = await TransactionAsync(containerName, request, source, memory, token).ConfigureAwait(false);
                return new CommandJson(CommandReplyJsonMapper.ToTransactionJson(result.Executed ? result.Replies : null), memory);
            }
            catch (Exception)
            {
                memory.Release();
                throw;
            }
        }

        /// <summary>
        /// The function libraries of the node.
        /// </summary>
        /// <param name="withCode">Whether to include the source of each library.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Libraries in the order of their names.</returns>
        public async Task<FunctionListResponse> FunctionsAsync(bool withCode, CancellationToken token = default)
        {
            FunctionListResponse response = new FunctionListResponse();
            ScriptAccess? scripts = Scripts;
            if (scripts == null) return response;

            response.Enabled = true;
            FunctionCatalog catalog = await scripts.Service.Functions.CurrentAsync(scripts.Scope, token).ConfigureAwait(false);
            long start = Stopwatch.GetTimestamp();
            foreach (FunctionLibrary stored in catalog.Libraries.Values)
            {
                FunctionLibrary library = stored;
                if (library.Code == null && Stopwatch.GetElapsedTime(start) < _MaxFunctionListTime)
                {
                    // Descriptions and flags are known only once a library is compiled. One that does not compile is listed without them.
                    try
                    {
                        using (ScriptSlot slot = await scripts.Service.EnterAsync(scripts, token).ConfigureAwait(false))
                        {
                            library = await scripts.Service.Functions.CompiledAsync(scripts.Scope, stored, scripts.Service.Limits(scripts), token).ConfigureAwait(false);
                        }
                    }
                    catch (CommandException)
                    {
                        library = stored;
                    }
                }
                FunctionLibraryEntry entry = new FunctionLibraryEntry { Name = library.Name, SizeBytes = library.Source.Length };
                if (withCode) entry.Code = Encoding.UTF8.GetString(library.Source);
                foreach (ScriptDefinition script in library.Functions.Values)
                {
                    FunctionDefinition function = script.Function!;
                    entry.Functions.Add(new FunctionEntry
                    {
                        Name = function.Name,
                        Description = function.Description == null ? null : Encoding.UTF8.GetString(Encoding.Latin1.GetBytes(function.Description)),
                        Flags = FunctionDefinition.FlagNames(function.Flags)
                    });
                }
                if (library.Code == null)
                {
                    foreach (string name in library.FunctionNames) entry.Functions.Add(new FunctionEntry { Name = name });
                }
                entry.Functions.Sort((a, b) => String.CompareOrdinal(a.Name, b.Name));
                response.Libraries.Add(entry);
            }
            response.Libraries.Sort((a, b) => String.CompareOrdinal(a.Name, b.Name));
            return response;
        }

        /// <summary>
        /// Run a read-only Query Engine command (<c>FT._LIST</c>, <c>FT.INFO</c>) in an existing container, for the
        /// REST index routes. The container is not created.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="args">Command and arguments.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The reply (RESP3 shape).</returns>
        /// <exception cref="ContainerNotFoundException">The container does not exist.</exception>
        /// <exception cref="CommandException">A Redis error, with Redis's text.</exception>
        public async Task<CommandReply> SearchReadAsync(string containerName, string[] args, CancellationToken token = default)
        {
            if (args == null || args.Length == 0) throw new ArgumentException("A command is required.", nameof(args));
            DataTypeContext context = await ContextAsync(containerName, false, CommandSourceEnum.Rest, token).ConfigureAwait(false);
            DataTypeCommand command = DataTypeCommandParser.Parse(CommandArguments.FromStrings(args));
            return await command.ExecuteAsync(_Engine, context, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Run a transaction (REST <c>/transaction</c>, WebSocket <c>Transaction</c>, MCP
        /// <c>pepperx_transaction</c>): every command is parsed first (a parse error discards the transaction with
        /// <c>EXECABORT</c>, as Redis does), then the commands run atomically under every key's lock after the
        /// watched versions are checked. Runtime errors are error replies in place. The container is created when it
        /// does not exist (P1).
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="request">The transaction.</param>
        /// <param name="source">Calling protocol.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The result; <see cref="DataTypeTransactionResult.Executed"/> is false when a watched key changed.</returns>
        /// <exception cref="CommandNotAllowedException">A command is not allowed on the command interface.</exception>
        /// <exception cref="CommandException"><c>EXECABORT</c> naming the command that did not parse.</exception>
        /// <exception cref="ArgumentException">No commands, more than <c>Resp.MaxTransactionCommands</c>, or a malformed entry.</exception>
        public async Task<DataTypeTransactionResult> TransactionAsync(string containerName, TransactionRequest request, CommandSourceEnum source, CancellationToken token = default)
        {
            return await TransactionAsync(containerName, request, source, null, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Parse a command request into a command, refusing what the command interface does not run.
        /// </summary>
        /// <param name="request">The command.</param>
        /// <param name="index">Its index in a transaction, or -1, for error messages.</param>
        /// <param name="source">Calling protocol, which decides whether a script may run.</param>
        /// <returns>The parsed command.</returns>
        /// <exception cref="CommandNotAllowedException">The command is not allowed on the command interface.</exception>
        /// <exception cref="CommandException">A Redis parse error.</exception>
        /// <exception cref="ArgumentException">The request is malformed.</exception>
        public DataTypeCommand Prepare(CommandRequest request, int index = -1, CommandSourceEnum source = CommandSourceEnum.Rest)
        {
            return Prepare(request, index, source, false);
        }

        /// <summary>
        /// Read a value through the engine: a structured value's paged JSON envelope, or, for a string, only its type
        /// and version (the protocols stream strings themselves). The container must exist.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="offset">Members to skip (zero or greater).</param>
        /// <param name="count">Members to return, or null for as many as <c>Storage.MaxRenderMembers</c> allows.</param>
        /// <param name="source">Calling protocol.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The read, or null when the key does not exist.</returns>
        /// <exception cref="ContainerNotFoundException">The container does not exist.</exception>
        /// <exception cref="ArgumentException">A negative offset or count.</exception>
        public async Task<StructuredValueRead?> ReadValueAsync(string containerName, string key, long offset, long? count, CommandSourceEnum source, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (offset < 0) throw new ArgumentException("offset must be zero or greater.");
            if (count.HasValue && count.Value < 0) throw new ArgumentException("count must be zero or greater.");

            DataTypeContext context = await ContextAsync(containerName, false, source, token).ConfigureAwait(false);
            ValueReadRequest request = new ValueReadRequest
            {
                Key = key,
                Offset = offset,
                Count = count,
                MaxRenderMembers = _Settings.Storage.MaxRenderMembers
            };
            ValueReadResult result = await _Engine.ValueReadAsync(context, request, token).ConfigureAwait(false);
            if (!result.Exists) return null;
            return Render(result);
        }

        /// <summary>
        /// Read one version of a value by version ID through the engine (S3_VERSIONING_PLAN.md D10, V25): a structured
        /// version's paged JSON envelope, exactly as <see cref="ReadValueAsync"/> renders the current value (same body,
        /// MD5 ETag, member count, and truncation), or, for a string version, only its type and version (the protocols
        /// stream strings themselves). The container must exist.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="versionId">Version ID (a generated ID, or <c>null</c> for the null version).</param>
        /// <param name="offset">Members to skip (zero or greater).</param>
        /// <param name="count">Members to return, or null for as many as <c>Storage.MaxRenderMembers</c> allows.</param>
        /// <param name="source">Calling protocol.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="maxRenderMembers">Render limit, or null for <c>Storage.MaxRenderMembers</c> (a copy of a whole
        /// version passes <see cref="Int32.MaxValue"/>).</param>
        /// <returns>The read, or null when the key has no object version with that ID (a delete marker included).</returns>
        /// <exception cref="ContainerNotFoundException">The container does not exist.</exception>
        /// <exception cref="ArgumentException">A negative offset or count, or no version ID.</exception>
        public async Task<StructuredValueRead?> ReadValueVersionAsync(string containerName, string key, string versionId, long offset, long? count, CommandSourceEnum source, CancellationToken token = default, int? maxRenderMembers = null)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (String.IsNullOrEmpty(versionId)) throw new ArgumentException("A version ID is required.", nameof(versionId));
            if (offset < 0) throw new ArgumentException("offset must be zero or greater.");
            if (count.HasValue && count.Value < 0) throw new ArgumentException("count must be zero or greater.");

            DataTypeContext context = await ContextAsync(containerName, false, source, token).ConfigureAwait(false);
            context.NoTouch = true;
            ValueVersionReadRequest request = new ValueVersionReadRequest
            {
                Key = key,
                VersionId = versionId,
                Offset = offset,
                Count = count,
                MaxRenderMembers = maxRenderMembers ?? _Settings.Storage.MaxRenderMembers
            };
            ValueReadResult result = await _Engine.ValueReadVersionAsync(context, request, token).ConfigureAwait(false);
            if (!result.Exists) return null;
            return Render(result);
        }

        /// <summary>
        /// Restore one version of a structured value through the engine (S3_VERSIONING_PLAN.md D10, V25): a copy of the
        /// version, with its labels and tags and no expiry, becomes the key's new current version. See
        /// <see cref="ObjectWriteService.RestoreVersionAsync"/>, which restores any version and calls this for
        /// structured ones.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="versionId">Version ID.</param>
        /// <param name="source">Calling protocol.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The engine's result.</returns>
        /// <exception cref="ContainerNotFoundException">The container does not exist.</exception>
        public async Task<ValueRestoreVersionResult> RestoreValueVersionAsync(string containerName, string key, string versionId, CommandSourceEnum source, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (String.IsNullOrEmpty(versionId)) throw new ArgumentException("A version ID is required.", nameof(versionId));
            DataTypeContext context = await ContextAsync(containerName, false, source, token).ConfigureAwait(false);
            return await _Engine.ValueRestoreVersionAsync(context, new ValueRestoreVersionRequest { Key = key, VersionId = versionId }, token).ConfigureAwait(false);
        }

        private static StructuredValueRead Render(ValueReadResult result)
        {
            StructuredValueRead read = new StructuredValueRead
            {
                Exists = true,
                ValueType = result.ValueType,
                Version = result.Version,
                ExtentId = result.ExtentId,
                ExpiresUtc = result.ExpiresUtc,
                EncodingHint = result.EncodingHint,
                VersionId = result.VersionId
            };
            if (result.ValueType == ValueTypeEnum.String) return read;
            if (result.Envelope == null)
                throw new PepperXException(ApiErrorEnum.NotImplemented, 501, "Reading a " + result.ValueType + " value as an envelope is not available yet.");

            read.Body = ValueEnvelopeWriter.Write(result.Envelope);
            read.MemberCount = result.Envelope.Count;
            read.Truncated = result.Envelope.Truncated;
            read.Md5 = Convert.ToHexString(MD5.HashData(read.Body)).ToLowerInvariant();
            return read;
        }

        /// <summary>
        /// Create or replace a structured value from its JSON envelope (D12); see
        /// <see cref="ObjectWriteService.WriteStructuredAsync"/>. The container must exist.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="body">Envelope JSON.</param>
        /// <param name="labels">Labels, or null.</param>
        /// <param name="tags">Tags, or null.</param>
        /// <param name="metadataObject">Metadata object, or null.</param>
        /// <param name="noOverwrite">Fail if the key exists.</param>
        /// <param name="expiry">Expiry, or null for the container default.</param>
        /// <param name="source">Calling protocol.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="condition">Compare-and-write condition (S13, from
        /// <see cref="ObjectWriteService.ResolveConditionAsync"/>), or null for none.</param>
        /// <returns>The write result.</returns>
        public Task<ObjectWriteResponse> WriteValueAsync(string containerName, string key, Stream body, List<string>? labels, Dictionary<string, string>? tags, object? metadataObject, bool noOverwrite, ObjectExpiry? expiry, CommandSourceEnum source, CancellationToken token = default, ObjectWriteCondition? condition = null)
        {
            return _Writes.WriteStructuredAsync(_Engine, containerName, key, body, labels, tags, metadataObject, noOverwrite, source, token, expiry, condition);
        }

        /// <summary>
        /// Build the engine context for a container.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="create">Create the container when it does not exist (P1).</param>
        /// <param name="source">Calling protocol.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Context (RESP3 replies; <c>COPY ... DB</c> and <c>MOVE</c> may name only this container).</returns>
        /// <exception cref="ContainerNotFoundException">The container does not exist and <paramref name="create"/> is false.</exception>
        public async Task<DataTypeContext> ContextAsync(string containerName, bool create, CommandSourceEnum source, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerName)) throw new ArgumentException("Container name is required.");
            Container? container = await _Db.Containers.ReadByNameAsync(containerName, token).ConfigureAwait(false);
            if (container == null && create)
            {
                try
                {
                    await _Containers.CreateAsync(new ContainerCreateRequest { Name = containerName }, token).ConfigureAwait(false);
                }
                catch (PepperXException)
                {
                    // Created concurrently.
                }
                container = await _Db.Containers.ReadByNameAsync(containerName, token).ConfigureAwait(false);
            }
            if (container == null) throw new ContainerNotFoundException(containerName);

            DataTypeContainer target = new DataTypeContainer(container.Id, container.Name, container.RespDatabaseIndex);
            DataTypeContext context = new DataTypeContext(target);
            context.Source = source;
            context.ShareClient = PepperX.Core.FileState.ShareModeScope.Client;
            context.ReplyProtocol = ReplyProtocolEnum.Resp3;
            context.ContainerResolver = new SingleContainerResolver(target);
            return context;
        }

        /// <summary>
        /// Parse UTF-8 JSON (a command or transaction response body) into an element that serializes back to the same
        /// JSON, for protocols that embed it in a larger response (WebSockets, MCP).
        /// </summary>
        /// <param name="json">UTF-8 JSON.</param>
        /// <returns>The element.</returns>
        public static JsonElement ToElement(byte[] json)
        {
            if (json == null) throw new ArgumentNullException(nameof(json));
            using (JsonDocument document = JsonDocument.Parse(json))
            {
                return document.RootElement.Clone();
            }
        }

        /// <summary>
        /// Whether a content type names the value envelope (<c>application/vnd.pepperx.value+json</c>, parameters
        /// and case ignored). Any other content type, including <c>application/json</c>, stores a string (D12).
        /// </summary>
        /// <param name="contentType">Content type, or null.</param>
        /// <returns>True for the envelope type.</returns>
        public static bool IsEnvelopeContentType(string? contentType)
        {
            if (String.IsNullOrEmpty(contentType)) return false;
            int semicolon = contentType.IndexOf(';');
            string media = (semicolon < 0 ? contentType : contentType.Substring(0, semicolon)).Trim();
            return String.Equals(media, Constants.ValueEnvelopeContentType, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Build the envelope JSON for a structured write that names its value as <c>ValueType</c> plus <c>Value</c>
        /// (WebSockets, MCP, REST <c>POST /object</c>). <paramref name="value"/> is either the whole envelope as a read
        /// returns it, or, with <paramref name="valueType"/>, the envelope's inner <c>Value</c>. A whole envelope is
        /// recognized as a JSON object whose <c>Type</c> names <paramref name="valueType"/> (or any type when
        /// <paramref name="valueType"/> is null) and that has a <c>Value</c>, <c>Data</c>, or <c>Groups</c> member.
        /// </summary>
        /// <param name="valueType">Value type, or null when <paramref name="value"/> is a whole envelope.</param>
        /// <param name="value">The envelope or its inner value: a <see cref="JsonElement"/>, JSON text, or a CLR object to serialize.</param>
        /// <returns>UTF-8 envelope JSON.</returns>
        /// <exception cref="InvalidValueEnvelopeException">The value is not an envelope and no type was given, or the types disagree.</exception>
        public static byte[] EnvelopeJson(string? valueType, object? value)
        {
            if (value == null) throw new InvalidValueEnvelopeException("$", "the value is missing");
            JsonElement element;
            if (value is JsonElement e) element = e;
            else if (value is string text)
            {
                try
                {
                    element = ToElement(Encoding.UTF8.GetBytes(text));
                }
                catch (JsonException)
                {
                    throw new InvalidValueEnvelopeException("$", "the value is a string that is not JSON");
                }
            }
            else element = JsonSerializer.SerializeToElement(value);

            bool whole = false;
            if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty("Type", out JsonElement type) && type.ValueKind == JsonValueKind.String)
            {
                bool hasBody = element.TryGetProperty("Value", out JsonElement _) || element.TryGetProperty("Data", out JsonElement _) || element.TryGetProperty("Groups", out JsonElement _);
                whole = hasBody && (String.IsNullOrEmpty(valueType) || String.Equals(type.GetString(), valueType, StringComparison.OrdinalIgnoreCase));
            }

            if (whole) return Encoding.UTF8.GetBytes(element.GetRawText());
            if (String.IsNullOrEmpty(valueType)) throw new InvalidValueEnvelopeException("$", "the value is not an envelope with a Type; give its ValueType or send the whole envelope");

            using (MemoryStream ms = new MemoryStream())
            {
                using (Utf8JsonWriter w = new Utf8JsonWriter(ms))
                {
                    w.WriteStartObject();
                    ValueTypeEnum canonical;
                    w.WriteString("Type", Enum.TryParse<ValueTypeEnum>(valueType, true, out canonical) && !Char.IsDigit(valueType[0]) ? canonical.ToString() : valueType);
                    w.WritePropertyName("Value");
                    element.WriteTo(w);
                    w.WriteEndObject();
                }
                return ms.ToArray();
            }
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Give the service the scripts of the node. They are the ones RESP clients see, but a script sent here reaches only the
        /// container of its request.
        /// </summary>
        /// <param name="scripts">The node's scripts.</param>
        /// <param name="makeRoom">Evicts keys when the node is over its memory limit. Called before a script runs.</param>
        internal void AttachScripts(ScriptAccess scripts, Action makeRoom)
        {
            ArgumentNullException.ThrowIfNull(scripts);
            ArgumentNullException.ThrowIfNull(makeRoom);
            _MakeRoom = makeRoom;
            Scripts = scripts;
        }

        #endregion

        #region Private-Methods

        private DataTypeCommand Prepare(CommandRequest request, int index, CommandSourceEnum source, bool ruled)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            string where = index < 0 ? String.Empty : "Commands[" + index + "]: ";
            string text = (request.Command ?? String.Empty).Trim();
            if (text.Length == 0) throw new ArgumentException(where + "Command is required.");
            if (request.ScriptContext != null && (index >= 0 || !ruled)) throw new ArgumentException(where + "ScriptContext belongs to a transaction, or to a command that is sent by itself.");

            bool base64 = ParseArgumentEncoding(request.ArgumentEncoding, where);
            List<byte[]> rest = new List<byte[]>();

            // "XGROUP CREATE" is accepted as the command name and its subcommand.
            string[] words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            bool marked = words.Length > 1 && String.Equals(words[0], ScriptContextCommand, StringComparison.OrdinalIgnoreCase);
            int first = marked ? 1 : 0;
            string name = words[first].ToUpperInvariant();
            for (int i = first + 1; i < words.Length; i++) rest.Add(Encoding.UTF8.GetBytes(words[i]));
            if (marked && !_ScriptSpecs.ContainsKey(name)) throw new ArgumentException(where + ScriptContextCommand + " goes before a script or function call.");
            if (marked && !ruled) throw new ArgumentException(where + ScriptContextCommand + " needs the rules in ScriptContext.");
            if (!marked && ruled && _ScriptSpecs.ContainsKey(name)) throw new ArgumentException(where + name + " needs " + ScriptContextCommand + " before it when the request has a ScriptContext.");

            string? reason;
            if (_NotAllowed.TryGetValue(name, out reason)) throw new CommandNotAllowedException(name, reason);

            DataTypeCommandSpec? script;
            if (_ScriptSpecs.TryGetValue(name, out script)) CheckScriptsAllowed(name, source);

            DataTypeCommandSpec? spec;
            bool known = DataTypeCommandParser.TryGetSpec(name, out spec) && spec != null;
            if (known && spec!.IsBlocking && name != "XREAD" && name != "XREADGROUP")
                throw new CommandNotAllowedException(name, "blocking commands run only over RESP.");

            if (request.Arguments != null)
            {
                for (int i = 0; i < request.Arguments.Count; i++) rest.Add(ArgumentBytes(request.Arguments[i], base64, where, i));
            }

            string? key = RequestKeys.Resolve(request.Key, request.KeyBase64, where);
            if (key != null)
            {
                if (script != null) throw new ArgumentException(where + name + " takes no Key; put the script, the number of keys, the keys, and the other arguments in Arguments.");
                if (IsKeyless(name, spec)) throw new ArgumentException(where + name + " takes no key; send it without one and put any names it needs in Arguments.");
                rest.Insert(KeyIndex(name, spec, rest), RedisKeyCodec.Encode(key));
            }

            List<ReadOnlyMemory<byte>> args = new List<ReadOnlyMemory<byte>>(rest.Count + 1);
            args.Add(Encoding.UTF8.GetBytes(name));
            foreach (byte[] a in rest) args.Add(a);

            if (script != null)
            {
                if (args.Count < 3) throw new CommandException(RedisErrors.WrongArgumentCount(name.ToLowerInvariant()));
                return script.Parse(new CommandArguments(args, true));
            }

            DataTypeCommand command = DataTypeCommandParser.Parse(args);
            if (command.BlockTimeoutSeconds.HasValue)
                throw new CommandNotAllowedException(name, "blocking commands (BLOCK) run only over RESP.");
            return command;
        }

        private async Task<CommandReply> ExecuteAsync(string containerName, CommandRequest request, CommandSourceEnum source, ScriptReplyMemory? memory, CancellationToken token)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            ScriptContext? rules = null;
            if (request.ScriptContext != null)
            {
                rules = ParseRules(request.ScriptContext, source);
                request.ScriptDenials = new ScriptDenials();
            }
            DataTypeCommand command = Prepare(request, -1, source, rules != null);
            if (rules != null && !(command is ScriptCommand)) throw new ArgumentException("ScriptContext is only for a script or function call.");
            DataTypeContext context = await ContextAsync(containerName, true, source, token).ConfigureAwait(false);
            try
            {
                if (!(command is ScriptCommand)) return await command.ExecuteAsync(_Engine, context, token).ConfigureAwait(false);

                AllowScripts(context, rules, request.ScriptDenials, memory, token);
                // Only Closing ends the script when the caller leaves, because Memory mode cannot undo the writes it has made.
                return await command.ExecuteAsync(_Engine, context, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (KeyCommandErrors.IsKeyError(ex))
            {
                // F14, F15: the same Redis error in both modes (Durable reports it from the engine already).
                throw KeyCommandErrors.From(ex)!;
            }
        }

        private async Task<DataTypeTransactionResult> TransactionAsync(string containerName, TransactionRequest request, CommandSourceEnum source, ScriptReplyMemory? memory, CancellationToken token)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (request.Commands == null || request.Commands.Count == 0) throw new ArgumentException("A transaction needs at least one command in Commands.");
            int limit = _Settings.Resp.MaxTransactionCommands;
            if (request.Commands.Count > limit)
                throw new ArgumentException("The transaction has " + request.Commands.Count + " commands; the limit is " + limit + " (Resp.MaxTransactionCommands).");

            ScriptContext? rules = null;
            if (request.ScriptContext != null)
            {
                rules = ParseRules(request.ScriptContext, source);
                request.ScriptDenials = new ScriptDenials();
            }
            List<DataTypeCommand> commands = new List<DataTypeCommand>();
            for (int i = 0; i < request.Commands.Count; i++)
            {
                CommandRequest entry = request.Commands[i] ?? throw new ArgumentException("Commands[" + i + "] is null.");
                try
                {
                    commands.Add(Prepare(entry, i, source, rules != null));
                }
                catch (CommandException ex)
                {
                    DataTypeTelemetry.RecordTransaction(DataTypeTelemetry.OutcomeExecAborted);
                    throw new CommandException("EXECABORT Transaction discarded because of previous errors: Commands[" + i + "] (" + (entry.Command ?? String.Empty) + "): " + ex.Message);
                }
            }

            bool hasScripts = commands.Exists(command => command is ScriptCommand);
            if (rules != null && !hasScripts) throw new ArgumentException("ScriptContext is only for a transaction that calls a script or function.");
            DataTypeContext context = await ContextAsync(containerName, true, source, token).ConfigureAwait(false);
            if (hasScripts) AllowScripts(context, rules, request.ScriptDenials, memory, token);
            DataTypeTransactionRequest transaction = new DataTypeTransactionRequest();
            if (request.Watch != null)
            {
                for (int i = 0; i < request.Watch.Count; i++)
                {
                    TransactionWatch? watch = request.Watch[i];
                    string? watchKey = watch == null ? null : RequestKeys.Resolve(watch.Key, watch.KeyBase64, "Watch[" + i + "].");
                    if (watch == null || watchKey == null) throw new ArgumentException("Watch[" + i + "] needs a Key or KeyBase64 (\"\" is the empty key).");
                    KeyVersionResult expected = new KeyVersionResult { Exists = watch.Version > 0, Version = watch.Version };
                    transaction.Watches.Add(new DataTypeWatch(context.Container, watchKey, expected, false));
                }
            }

            foreach (DataTypeCommand command in commands) transaction.Entries.Add(new DataTypeTransactionEntry(context.Clone(), command));
            if (hasScripts) return await TransactionWithScriptsAsync(context, transaction, commands, token).ConfigureAwait(false);
            return await _Engine.TransactionExecuteAsync(context, transaction, token).ConfigureAwait(false);
        }

        private void CheckScriptsAllowed(string name, CommandSourceEnum source)
        {
            ScriptingSettings settings = _Settings.Resp.Scripting;
            if (Scripts == null) throw new CommandNotAllowedException(name, "this node runs no scripts (Resp.Enabled and Resp.Scripting.Enabled must be true).");
            if (source == CommandSourceEnum.Mcp && !settings.AllowOnMcp) throw new CommandNotAllowedException(name, "scripts are off for MCP (Resp.Scripting.AllowOnMcp).");
            if (source != CommandSourceEnum.Mcp && !settings.AllowOnCommandInterface) throw new CommandNotAllowedException(name, "scripts run only over RESP (Resp.Scripting.AllowOnCommandInterface is false).");
        }

        private ScriptContext ParseRules(string json, CommandSourceEnum source)
        {
            // Its replies have no place for the list of refusals.
            if (source == CommandSourceEnum.Mcp) throw new ArgumentException("ScriptContext is for REST and WebSockets only.");
            CheckScriptsAllowed(ScriptContextCommand, source);
            return ScriptContext.Parse(Encoding.UTF8.GetBytes(json));
        }

        private void AllowScripts(DataTypeContext context, ScriptContext? rules, ScriptDenials? denials, ScriptReplyMemory? memory, CancellationToken token)
        {
            ScriptContainerResolver resolver = new ScriptContainerResolver(context.Container);
            context.Scripts = rules == null ? new ScriptAccess(Scripts!.Service, resolver) : new ScriptAccess(Scripts!.Service, resolver, rules, denials!);
            context.ContainerResolver = resolver;
            context.Closing = token;
            context.ScriptReplies = memory;
            _MakeRoom?.Invoke();
        }

        private async Task<DataTypeTransactionResult> TransactionWithScriptsAsync(DataTypeContext context, DataTypeTransactionRequest transaction, List<DataTypeCommand> commands, CancellationToken token)
        {
            ScriptAccess access = context.Scripts!;
            try
            {
                // One slot and every compiled script first, so that the transaction waits for neither while it holds locks.
                using (ScriptSlot slot = await access.Service.EnterAsync(access, token).ConfigureAwait(false))
                using (ScriptBatch batch = new ScriptBatch(access.Service.Admission))
                {
                    foreach (DataTypeCommand command in commands)
                    {
                        if (!(command is ScriptCommand script)) continue;
                        script.Batch = batch;
                        try
                        {
                            script.Prepared = await access.Service.ResolveAsync(access, script, batch, token).ConfigureAwait(false);
                            batch.Count(script.Prepared.Code);
                        }
                        catch (CommandException e) when (!(e is ScriptBusyException))
                        {
                            // The command answers it in its place.
                            script.PreparationError = e;
                        }
                    }
                    return await _Engine.TransactionExecuteAsync(context, transaction, CancellationToken.None).ConfigureAwait(false);
                }
            }
            catch (Exception e) when (e is ScriptBusyException || e is ScriptLimitException)
            {
                DataTypeTelemetry.RecordTransaction(DataTypeTelemetry.OutcomeExecAborted);
                string reason = e.Message.StartsWith("ERR ", StringComparison.Ordinal) ? e.Message.Substring(4) : e.Message;
                throw new CommandException("EXECABORT Transaction discarded because of: " + reason);
            }
        }

        private static bool ParseArgumentEncoding(string? encoding, string where)
        {
            if (String.IsNullOrEmpty(encoding) || String.Equals(encoding, "Utf8", StringComparison.OrdinalIgnoreCase) || String.Equals(encoding, "UTF-8", StringComparison.OrdinalIgnoreCase)) return false;
            if (String.Equals(encoding, "Base64", StringComparison.OrdinalIgnoreCase)) return true;
            throw new ArgumentException(where + "ArgumentEncoding must be Utf8 or Base64.");
        }

        private static byte[] ArgumentBytes(object? value, bool base64, string where, int index)
        {
            switch (value)
            {
                case null:
                    throw new ArgumentException(where + "Arguments[" + index + "] is null; arguments are strings or numbers.");
                case string s:
                    return StringBytes(s, base64, where, index);
                case byte[] b:
                    return b;
                case JsonElement e:
                    switch (e.ValueKind)
                    {
                        case JsonValueKind.String:
                            return StringBytes(e.GetString() ?? String.Empty, base64, where, index);
                        case JsonValueKind.Number:
                            return Encoding.ASCII.GetBytes(e.GetRawText());
                        default:
                            throw new ArgumentException(where + "Arguments[" + index + "] is a JSON " + e.ValueKind.ToString().ToLowerInvariant() + "; arguments are strings or numbers.");
                    }
                case long l:
                    return Encoding.ASCII.GetBytes(l.ToString(CultureInfo.InvariantCulture));
                case int n:
                    return Encoding.ASCII.GetBytes(n.ToString(CultureInfo.InvariantCulture));
                case short sh:
                    return Encoding.ASCII.GetBytes(sh.ToString(CultureInfo.InvariantCulture));
                case ulong ul:
                    return Encoding.ASCII.GetBytes(ul.ToString(CultureInfo.InvariantCulture));
                case uint ui:
                    return Encoding.ASCII.GetBytes(ui.ToString(CultureInfo.InvariantCulture));
                case double d:
                    return Encoding.ASCII.GetBytes(d.ToString("R", CultureInfo.InvariantCulture));
                case float f:
                    return Encoding.ASCII.GetBytes(f.ToString("R", CultureInfo.InvariantCulture));
                case decimal m:
                    return Encoding.ASCII.GetBytes(m.ToString(CultureInfo.InvariantCulture));
                default:
                    throw new ArgumentException(where + "Arguments[" + index + "] is a " + value.GetType().Name + "; arguments are strings or numbers.");
            }
        }

        private static byte[] StringBytes(string s, bool base64, string where, int index)
        {
            if (!base64) return Encoding.UTF8.GetBytes(s);
            try
            {
                return Convert.FromBase64String(s);
            }
            catch (FormatException)
            {
                throw new ArgumentException(where + "Arguments[" + index + "] is not valid base64 (ArgumentEncoding is Base64).");
            }
        }

        private static bool IsKeyless(string name, DataTypeCommandSpec? spec)
        {
            if (spec != null && spec.IsContainerWide) return true;
            if (name.StartsWith("FT.", StringComparison.Ordinal)) return true;
            return _KeylessCommands.Contains(name);
        }

        private static int KeyIndex(string name, DataTypeCommandSpec? spec, List<byte[]> rest)
        {
            // Positions are in the argument list without the command name.
            int index = 0;
            if (spec != null && spec.Subcommands.Count > 0) index = 1;
            else if (name == "BITOP" || _NumKeysFirst.Contains(name)) index = 1;
            else if (name == "XREAD" || name == "XREADGROUP")
            {
                index = rest.Count;
                for (int i = 0; i < rest.Count; i++)
                {
                    if (String.Equals(Encoding.UTF8.GetString(rest[i]), "STREAMS", StringComparison.OrdinalIgnoreCase))
                    {
                        index = i + 1;
                        break;
                    }
                }
            }
            return Math.Min(index, rest.Count);
        }

        private static Dictionary<string, string> BuildNotAllowed()
        {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.Ordinal);
            const string connection = "connection commands run only over RESP.";
            const string server = "server commands run only over RESP or the admin API.";
            const string transaction = "use the transaction endpoint (POST /transaction) instead of MULTI, EXEC, WATCH, and DISCARD.";
            const string pubsub = "pub/sub runs only over RESP.";
            const string scripting = "SCRIPT and FUNCTION run only over RESP.";
            const string blocking = "blocking commands run only over RESP.";
            foreach (string c in new string[] { "PING", "ECHO", "HELLO", "SELECT", "QUIT", "RESET", "AUTH", "CLIENT", "COMMAND", "READONLY", "READWRITE" }) map[c] = connection;
            foreach (string c in new string[] { "CONFIG", "INFO", "TIME", "LASTSAVE", "FLUSHALL", "SAVE", "BGSAVE", "BGREWRITEAOF", "SHUTDOWN", "DEBUG", "MONITOR", "SWAPDB", "REPLICAOF", "SLAVEOF", "CLUSTER", "FAILOVER", "WAIT", "WAITAOF", "ACL", "MODULE", "SLOWLOG", "LATENCY", "LOLWUT", "ROLE", "SYNC", "PSYNC", "MIGRATE" }) map[c] = server;
            foreach (string c in new string[] { "MULTI", "EXEC", "DISCARD", "WATCH", "UNWATCH" }) map[c] = transaction;
            foreach (string c in new string[] { "SUBSCRIBE", "UNSUBSCRIBE", "PSUBSCRIBE", "PUNSUBSCRIBE", "SSUBSCRIBE", "SUNSUBSCRIBE", "PUBLISH", "SPUBLISH", "PUBSUB" }) map[c] = pubsub;
            foreach (string c in new string[] { "SCRIPT", "FUNCTION" }) map[c] = scripting;
            foreach (string c in new string[] { "BLPOP", "BRPOP", "BLMOVE", "BRPOPLPUSH", "BLMPOP", "BZPOPMIN", "BZPOPMAX", "BZMPOP", "BLMOVEM", "BZMOVE" }) map[c] = blocking;
            return map;
        }

        #endregion

        #region Private-Classes

        /// <summary>
        /// Resolves only the context's own database index, so <c>COPY ... DB</c> and <c>MOVE</c> cannot reach another
        /// container from the command interface.
        /// </summary>
        private sealed class SingleContainerResolver : IDataTypeContainerResolver
        {
            private readonly DataTypeContainer _Container;

            internal SingleContainerResolver(DataTypeContainer container)
            {
                _Container = container;
            }

            public Task<DataTypeContainer?> ResolveDatabaseAsync(int databaseIndex, CancellationToken token = default)
            {
                if (_Container.DatabaseIndex.HasValue && _Container.DatabaseIndex.Value == databaseIndex) return Task.FromResult<DataTypeContainer?>(_Container);
                throw new CommandNotAllowedException("DB " + databaseIndex.ToString(CultureInfo.InvariantCulture), "every key a command reaches must be in the URL's container (" + _Container.Name + ").");
            }
        }

        /// <summary>
        /// The same for a script, which gets an error that it can catch.
        /// </summary>
        private sealed class ScriptContainerResolver : IDataTypeContainerResolver
        {
            private readonly DataTypeContainer _Container;

            internal ScriptContainerResolver(DataTypeContainer container)
            {
                _Container = container;
            }

            public Task<DataTypeContainer?> ResolveDatabaseAsync(int databaseIndex, CancellationToken token = default)
            {
                if (_Container.DatabaseIndex.HasValue && _Container.DatabaseIndex.Value == databaseIndex) return Task.FromResult<DataTypeContainer?>(_Container);
                throw new CommandException("ERR a script on the command interface reaches only the container of its request");
            }
        }

        #endregion
    }
}
