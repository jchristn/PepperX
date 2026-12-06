namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Json;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Runs <c>JSON.*</c> commands through <see cref="JsonCommandParser"/> and <see cref="JsonOperations"/> over an
    /// in-memory document map, the way an engine does (without locking or storage), and renders the wire reply. Also
    /// handles <c>SET</c>, <c>DEL</c> and <c>EXISTS</c> for the vectors that need a key of another type.
    /// </summary>
    public sealed class JsonReferenceHarness : IJsonDocumentStore
    {
        #region Public-Members

        /// <summary>
        /// The changes the last command produced.
        /// </summary>
        public IReadOnlyList<JsonDocumentChange> LastChanges { get; private set; } = Array.Empty<JsonDocumentChange>();

        #endregion

        #region Private-Members

        private readonly Dictionary<string, JsonValue> _Documents = new Dictionary<string, JsonValue>(StringComparer.Ordinal);
        private readonly HashSet<string> _Strings = new HashSet<string>(StringComparer.Ordinal);

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public JsonDocumentStateEnum TryGet(string key, out JsonValue? root)
        {
            root = null;
            if (_Strings.Contains(key)) return JsonDocumentStateEnum.WrongType;
            JsonValue? doc;
            if (_Documents.TryGetValue(key, out doc))
            {
                root = doc;
                return JsonDocumentStateEnum.Json;
            }
            return JsonDocumentStateEnum.Missing;
        }

        /// <summary>
        /// The document of a key, or null.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <returns>Root.</returns>
        public JsonValue? Document(string key)
        {
            JsonValue? doc;
            return _Documents.TryGetValue(key, out doc) ? doc : null;
        }

        /// <summary>
        /// Run a command and return its wire reply.
        /// </summary>
        /// <param name="protocol">Protocol.</param>
        /// <param name="args">Arguments.</param>
        /// <returns>Wire text (Latin-1 rendering of the bytes).</returns>
        public string Run(ReplyProtocolEnum protocol, params string[] args)
        {
            return CommandReplyWire.Render(Execute(protocol, args), protocol);
        }

        /// <summary>
        /// Run a command and return its reply.
        /// </summary>
        /// <param name="protocol">Protocol.</param>
        /// <param name="args">Arguments.</param>
        /// <returns>Reply.</returns>
        public CommandReply Execute(ReplyProtocolEnum protocol, params string[] args)
        {
            LastChanges = Array.Empty<JsonDocumentChange>();
            string name = args[0].ToUpperInvariant();
            if (name == "SET")
            {
                _Documents.Remove(args[1]);
                _Strings.Add(args[1]);
                return CommandReply.Ok;
            }
            if (name == "EXISTS" || name == "DEL")
            {
                long n = 0;
                for (int i = 1; i < args.Length; i++)
                {
                    bool had = _Documents.ContainsKey(args[i]) || _Strings.Contains(args[i]);
                    if (had) n++;
                    if (name == "DEL")
                    {
                        _Documents.Remove(args[i]);
                        _Strings.Remove(args[i]);
                    }
                }
                return CommandReply.Int(n);
            }
            if (name == "SELECT") return CommandReply.Ok;
            try
            {
                DataTypeCommand? command;
                if (!JsonCommandParser.TryParse(CommandArguments.FromStrings(args), out command) || command == null) throw new InvalidOperationException("Not a JSON command: " + args[0]);
                if (command.Request is EmptyRequest)
                {
                    return ((DataTypeCommand<EmptyRequest, OkResult>)command).MapReply(new OkResult(), protocol);
                }
                JsonCommandResult result = Dispatch(command, protocol);
                foreach (JsonDocumentChange change in result.Changes)
                {
                    if (change.Root == null) _Documents.Remove(change.Key);
                    else _Documents[change.Key] = change.Root;
                }
                LastChanges = result.Changes;
                return result.Reply;
            }
            catch (CommandException e)
            {
                return CommandReply.Error(e.Message);
            }
        }

        #endregion

        #region Private-Methods

        private JsonCommandResult Dispatch(DataTypeCommand command, ReplyProtocolEnum p)
        {
            DataTypeRequest r = command.Request;
            switch (command.Name)
            {
                case "JSON.GET": return JsonOperations.Get(this, (JsonGetRequest)r, p);
                case "JSON.MGET": return JsonOperations.MGet(this, (JsonMGetRequest)r, p);
                case "JSON.SET": return JsonOperations.Set(this, (JsonSetRequest)r);
                case "JSON.MERGE": return JsonOperations.Merge(this, (JsonMergeRequest)r);
                case "JSON.MSET": return JsonOperations.MSet(this, (JsonMSetRequest)r);
                case "JSON.DEL":
                case "JSON.FORGET": return JsonOperations.Del(this, (JsonPathRequest)r);
                case "JSON.TYPE": return JsonOperations.Type(this, (JsonPathRequest)r, p);
                case "JSON.NUMINCRBY":
                case "JSON.NUMMULTBY":
                case "JSON.NUMPOWBY": return JsonOperations.Number(this, (JsonNumberRequest)r, p);
                case "JSON.TOGGLE": return JsonOperations.Toggle(this, (JsonPathRequest)r);
                case "JSON.STRAPPEND": return JsonOperations.StrAppend(this, (JsonStrAppendRequest)r);
                case "JSON.STRLEN": return JsonOperations.StrLen(this, (JsonPathRequest)r);
                case "JSON.ARRAPPEND": return JsonOperations.ArrAppend(this, (JsonArrAppendRequest)r);
                case "JSON.ARRINDEX": return JsonOperations.ArrIndex(this, (JsonArrIndexRequest)r);
                case "JSON.ARRINSERT": return JsonOperations.ArrInsert(this, (JsonArrInsertRequest)r);
                case "JSON.ARRLEN": return JsonOperations.ArrLen(this, (JsonPathRequest)r);
                case "JSON.ARRPOP": return JsonOperations.ArrPop(this, (JsonArrPopRequest)r, p);
                case "JSON.ARRTRIM": return JsonOperations.ArrTrim(this, (JsonArrTrimRequest)r);
                case "JSON.OBJKEYS": return JsonOperations.ObjKeys(this, (JsonPathRequest)r);
                case "JSON.OBJLEN": return JsonOperations.ObjLen(this, (JsonPathRequest)r);
                case "JSON.CLEAR": return JsonOperations.Clear(this, (JsonPathRequest)r);
                case "JSON.DEBUG": return JsonOperations.DebugMemory(this, (JsonPathRequest)r);
                case "JSON.RESP": return JsonOperations.Resp(this, (JsonPathRequest)r);
                default: throw new InvalidOperationException("Unhandled " + command.Name);
            }
        }

        #endregion
    }
}
