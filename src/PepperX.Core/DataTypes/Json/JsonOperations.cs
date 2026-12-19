namespace PepperX.Core.DataTypes.Json
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Text;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// The reference implementation of every <c>JSON.*</c> command (RedisJSON 8.12.1 with
    /// <c>json-auto-create-deep-paths</c> at its default, off). Both engines call these: the engine resolves keys
    /// through an <see cref="IJsonDocumentStore"/> while holding the key locks, then stores the documents listed in
    /// <see cref="JsonCommandResult.Changes"/>, recomputes accounting and raises the keyspace events. Errors are
    /// <see cref="CommandException"/> with RedisJSON's exact texts. Like RedisJSON, an operation that throws part way
    /// may already have changed a document in place (for example a later path overflowing in
    /// <c>JSON.NUMINCRBY</c>, or <c>JSON.CLEAR $..*</c> reaching a cleared child); RedisJSON keeps such changes and
    /// raises no event, so on a <see cref="CommandException"/> the engine stores every root it handed out (no
    /// event). <c>JSON.MERGE</c> is the one command that raises its event and then fails: it returns an error
    /// <see cref="JsonCommandResult.Reply"/> together with its change.
    /// </summary>
    public static class JsonOperations
    {
        #region Public-Members

        /// <summary>
        /// The error for a key holding another type (no <c>ERR</c> or <c>WRONGTYPE</c> prefix, as RedisJSON sends it).
        /// </summary>
        public const string WrongTypeError = "Existing key has wrong Redis type";

        /// <summary>
        /// The error for a command that needs an existing key.
        /// </summary>
        public const string NonexistentKeyError = "ERR could not perform this operation on a key that doesn't exist";

        /// <summary>
        /// The error for a missing legacy path.
        /// </summary>
        public const string PathDoesNotExistError = "ERR Path does not exist";

        /// <summary>
        /// The error for a projection given to a command other than <c>JSON.GET</c>, <c>JSON.MGET</c> and
        /// <c>JSON.RESP</c>.
        /// </summary>
        public const string ProjectionReadOnlyError = "ERR computed/projection expressions are only supported by JSON.GET/JSON.MGET/JSON.RESP";

        /// <summary>
        /// The error for exceeding the nesting limit.
        /// </summary>
        public const string RecursionLimitError = "ERR recursion limit exceeded";

        /// <summary>
        /// The error for an operation reaching a typed (homogeneous numeric) array element it cannot change.
        /// </summary>
        public const string BadObjectError = "ERR bad object type";

        /// <summary>
        /// The <c>JSON.GET</c>/<c>JSON.ARRPOP</c> error for <c>FORMAT</c> on RESP2.
        /// </summary>
        public const string FormatOnResp2Error = "ERR FORMAT argument is not supported on RESP2";

        #endregion

        #region Private-Members

        private const int _MaxDepth = 128;

        #endregion

        #region Public-Methods

        /// <summary>
        /// <c>JSON.GET</c>.
        /// </summary>
        /// <param name="store">Document store.</param>
        /// <param name="request">Request.</param>
        /// <param name="protocol">Reply protocol.</param>
        /// <returns>Result.</returns>
        public static JsonCommandResult Get(IJsonDocumentStore store, JsonGetRequest request, ReplyProtocolEnum protocol)
        {
            if (store == null) throw new ArgumentNullException(nameof(store));
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (protocol == ReplyProtocolEnum.Resp2 && request.FormatBeforePath) throw new CommandException(FormatOnResp2Error);
            if (request.DeferredError != null) throw new CommandException(request.DeferredError);
            JsonValue? root = Lookup(store, request.Key);
            if (root == null) return new JsonCommandResult(CommandReply.Nil);
            List<string> paths = request.Paths.Count == 0 ? new List<string> { "." } : request.Paths;
            JsonFormatOptions options = new JsonFormatOptions(request.Indent, request.Newline, request.Space);
            bool resp3Reply = protocol == ReplyProtocolEnum.Resp3 && request.Format != JsonReplyFormatEnum.String && request.Format != JsonReplyFormatEnum.Strings;
            bool allLegacy = true;
            foreach (string p in paths)
            {
                if (JsonPath.IsJsonPathSyntax(p)) allLegacy = false;
            }
            if (resp3Reply)
            {
                List<CommandReply> perPath = new List<CommandReply>();
                foreach (string p in paths)
                {
                    JsonPath q = Compile(p);
                    List<CommandReply> items = new List<CommandReply>();
                    foreach (JsonValue v in q.Evaluate(root)) items.Add(JsonReplies.ToResp3(v, request.Format, options));
                    perPath.Add(CommandReply.Arr(items));
                }
                return new JsonCommandResult(CommandReply.Arr(perPath));
            }
            if (paths.Count > 1)
            {
                JsonValue map = JsonValue.NewObject();
                bool missing = false;
                foreach (string p in paths)
                {
                    JsonPath q;
                    try
                    {
                        q = JsonPath.Compile(p);
                    }
                    catch (JsonPathException)
                    {
                        continue;
                    }
                    JsonValue entry;
                    if (q.IsProjection)
                    {
                        entry = JsonValue.NewPlainArray(q.Evaluate(root));
                    }
                    else
                    {
                        IReadOnlyList<JsonValue> values = q.Evaluate(root);
                        if (allLegacy)
                        {
                            if (values.Count == 0)
                            {
                                missing = true;
                                continue;
                            }
                            entry = values[0];
                        }
                        else
                        {
                            entry = JsonValue.NewPlainArray(values);
                        }
                    }
                    map.Object.Set(q.Original, entry);
                }
                if (missing) throw new CommandException(PathDoesNotExistError);
                return new JsonCommandResult(CommandReply.Bulk(options.Serialize(map)));
            }
            JsonPath single = Compile(paths[0]);
            if (allLegacy)
            {
                if (single.IsProjection) return new JsonCommandResult(CommandReply.Bulk(options.Serialize(JsonValue.NewPlainArray(single.Evaluate(root)))));
                IReadOnlyList<JsonValue> first = single.Evaluate(root);
                if (first.Count == 0) throw new CommandException(PathDoesNotExistError);
                return new JsonCommandResult(CommandReply.Bulk(options.Serialize(first[0])));
            }
            return new JsonCommandResult(CommandReply.Bulk(options.Serialize(JsonValue.NewPlainArray(single.Evaluate(root)))));
        }

        /// <summary>
        /// <c>JSON.MGET</c>: per key, the document's value at the path (STRING format), or nil for a missing key, a
        /// key of another type, a missing legacy path or an invalid path.
        /// </summary>
        /// <param name="store">Document store.</param>
        /// <param name="request">Request.</param>
        /// <param name="protocol">Reply protocol.</param>
        /// <returns>Result.</returns>
        public static JsonCommandResult MGet(IJsonDocumentStore store, JsonMGetRequest request, ReplyProtocolEnum protocol)
        {
            if (store == null) throw new ArgumentNullException(nameof(store));
            if (request == null) throw new ArgumentNullException(nameof(request));
            bool legacy = !JsonPath.IsJsonPathSyntax(request.Path);
            JsonFormatOptions options = JsonFormatOptions.Compact;
            List<CommandReply> items = new List<CommandReply>();
            // A key can be there many times. Its document is written as text once.
            Dictionary<string, CommandReply> known = new Dictionary<string, CommandReply>(StringComparer.Ordinal);
            foreach (string key in request.Keys)
            {
                CommandReply? item;
                if (known.TryGetValue(key, out item))
                {
                    items.Add(item);
                    continue;
                }
                JsonValue? root;
                if (store.TryGet(key, out root) != JsonDocumentStateEnum.Json || root == null)
                {
                    items.Add(CommandReply.Nil);
                    continue;
                }
                JsonPath q;
                try
                {
                    q = JsonPath.Compile(request.Path);
                }
                catch (JsonPathException)
                {
                    items.Add(CommandReply.Nil);
                    continue;
                }
                IReadOnlyList<JsonValue> values = q.Evaluate(root);
                if (legacy && !q.IsProjection)
                {
                    item = values.Count == 0 ? CommandReply.Nil : CommandReply.Bulk(options.Serialize(values[0]));
                }
                else
                {
                    item = CommandReply.Bulk(options.Serialize(JsonValue.NewPlainArray(values)));
                }
                items.Add(item);
                known[key] = item;
            }
            return new JsonCommandResult(CommandReply.Arr(items));
        }

        /// <summary>
        /// <c>JSON.SET</c>.
        /// </summary>
        /// <param name="store">Document store.</param>
        /// <param name="request">Request.</param>
        /// <returns>Result.</returns>
        public static JsonCommandResult Set(IJsonDocumentStore store, JsonSetRequest request)
        {
            if (store == null) throw new ArgumentNullException(nameof(store));
            if (request == null) throw new ArgumentNullException(nameof(request));
            JsonValue? root = Lookup(store, request.Key);
            JsonValue value = ParseValue(request.Value, request.FloatType);
            bool isRoot = IsRootPath(request.Path);
            if (root != null)
            {
                if (isRoot)
                {
                    if (request.Condition == JsonSetConditionEnum.NotExists) return new JsonCommandResult(CommandReply.Nil);
                    return Changed(CommandReply.Ok, request.Key, value, "json.set", false);
                }
                JsonPath q = Compile(request.Path);
                List<Update> updates = FindPaths(root, q, request.Condition == JsonSetConditionEnum.NotExists ? SetModeEnum.NotExists : (request.Condition == JsonSetConditionEnum.AlreadyExists ? SetModeEnum.AlreadyExists : SetModeEnum.None));
                if (updates.Count == 0)
                {
                    if (request.Condition == JsonSetConditionEnum.AlreadyExists) return new JsonCommandResult(CommandReply.Nil);
                    ValidateLegacyCreationPath(q, root);
                    return new JsonCommandResult(CommandReply.Nil);
                }
                BeginCopies(new JsonValue[] { value }, updates.Count);
                JsonValue newRoot = root;
                ApplyOutcomeEnum outcome = ApplyUpdates(ref newRoot, value, updates);
                CommandReply reply = outcome == ApplyOutcomeEnum.All ? CommandReply.Ok : CommandReply.Nil;
                if (outcome != ApplyOutcomeEnum.None) return Changed(reply, request.Key, newRoot, "json.set", false);
                return new JsonCommandResult(reply);
            }
            if (request.Condition == JsonSetConditionEnum.AlreadyExists) return new JsonCommandResult(CommandReply.Nil);
            if (!isRoot) throw new CommandException("ERR new objects must be created at the root");
            return Changed(CommandReply.Ok, request.Key, value, "json.set", true);
        }

        /// <summary>
        /// <c>JSON.MERGE</c> (RFC 7396).
        /// </summary>
        /// <param name="store">Document store.</param>
        /// <param name="request">Request.</param>
        /// <returns>Result.</returns>
        public static JsonCommandResult Merge(IJsonDocumentStore store, JsonMergeRequest request)
        {
            if (store == null) throw new ArgumentNullException(nameof(store));
            if (request == null) throw new ArgumentNullException(nameof(request));
            JsonValue? root = Lookup(store, request.Key);
            JsonValue value = ParseValue(request.Value, null);
            bool isRoot = IsRootPath(request.Path);
            if (root == null)
            {
                if (!isRoot) throw new CommandException("ERR new objects must be created at the root");
                return Changed(CommandReply.Ok, request.Key, value, "json.merge", true);
            }
            if (isRoot)
            {
                CommandBudget.BeginChange();
                JsonValue merged = root;
                if (CanMerge(root, value, 0)) merged = MergeInto(root, value);
                return Changed(CommandReply.Ok, request.Key, merged, "json.merge", false);
            }
            JsonPath q = Compile(request.Path);
            List<Update> updates = FindPaths(root, q, SetModeEnum.Merge);
            if (updates.Count == 0)
            {
                ValidateLegacyCreationPath(q, root);
                return new JsonCommandResult(CommandReply.Nil);
            }
            BeginCopies(new JsonValue[] { value }, updates.Count);
            bool res = false;
            JsonValue current = root;
            CommandException? failure = null;
            for (int i = 0; i < updates.Count; i++)
            {
                JsonValue patch = i == updates.Count - 1 ? value : value.DeepClone();
                try
                {
                    bool applied = updates[i].Key == null ? MergeValue(ref current, updates[i].Path, patch) : DictAdd(current, updates[i].Path, updates[i].Key!, patch);
                    res = applied || res;
                }
                catch (CommandException e)
                {
                    failure = e;
                    break;
                }
            }
            if (failure != null)
            {
                if (res) return Failed(failure, request.Key, current, "json.merge");
                throw failure;
            }
            if (res) return Changed(CommandReply.Ok, request.Key, current, "json.merge", false);
            return new JsonCommandResult(CommandReply.Nil);
        }

        /// <summary>
        /// <c>JSON.MSET</c>: every triplet is validated against the documents as they were before the command (paths
        /// resolved, values parsed), then the triplets are applied in order (D33).
        /// </summary>
        /// <param name="store">Document store.</param>
        /// <param name="request">Request.</param>
        /// <returns>Result.</returns>
        public static JsonCommandResult MSet(IJsonDocumentStore store, JsonMSetRequest request)
        {
            if (store == null) throw new ArgumentNullException(nameof(store));
            if (request == null) throw new ArgumentNullException(nameof(request));
            long parsed = 0;
            List<List<Update>?> plans = new List<List<Update>?>();
            foreach (JsonMSetEntry e in request.Entries)
            {
                JsonValue? root = Lookup(store, e.Key);
                if (IsRootPath(e.Path))
                {
                    plans.Add(null);
                }
                else if (root != null)
                {
                    plans.Add(FindPaths(root, Compile(e.Path), SetModeEnum.None));
                }
                else
                {
                    throw new CommandException("ERR new objects must be created at the root");
                }
                long held = CommandBudget.Held;
                JsonValue value = ParseValue(e.Value, null);
                HoldCopies(new JsonValue[] { value }, plans[plans.Count - 1]?.Count ?? 1);
                parsed += CommandBudget.Held - held;
            }
            if (request.TailKey != null)
            {
                Lookup(store, request.TailKey);
                throw new CommandException(RedisErrorsWrongArity("json.mset"));
            }
            // All of it fits. From here on it is parsed again, and counts itself.
            CommandBudget.Release(parsed);
            CommandBudget.BeginChange();
            Dictionary<string, JsonValue> overlay = new Dictionary<string, JsonValue>(StringComparer.Ordinal);
            Dictionary<string, bool> existed = new Dictionary<string, bool>(StringComparer.Ordinal);
            List<JsonDocumentChange> changes = new List<JsonDocumentChange>();
            bool allUpdated = true;
            for (int i = 0; i < request.Entries.Count; i++)
            {
                JsonMSetEntry e = request.Entries[i];
                JsonValue value = ParseValue(e.Value, null);
                JsonValue? current;
                if (!overlay.TryGetValue(e.Key, out current))
                {
                    current = Lookup(store, e.Key);
                    existed[e.Key] = current != null;
                }
                bool any;
                bool all;
                List<Update>? plan = plans[i];
                if (plan != null && current != null)
                {
                    JsonValue newRoot = current;
                    ApplyOutcomeEnum outcome = ApplyUpdates(ref newRoot, value, plan);
                    current = newRoot;
                    any = outcome != ApplyOutcomeEnum.None;
                    all = outcome == ApplyOutcomeEnum.All;
                }
                else
                {
                    current = value;
                    any = true;
                    all = true;
                }
                overlay[e.Key] = current;
                if (any) changes.Add(new JsonDocumentChange(e.Key, current, "json.mset", !existed[e.Key]));
                allUpdated &= all;
            }
            return new JsonCommandResult(allUpdated ? CommandReply.Ok : CommandReply.Nil, changes);
        }

        /// <summary>
        /// <c>JSON.DEL</c> and <c>JSON.FORGET</c>. Deleting the root, or leaving an empty object or array as the
        /// root, deletes the key (as RedisJSON 8.12 does).
        /// </summary>
        /// <param name="store">Document store.</param>
        /// <param name="request">Request.</param>
        /// <returns>Result.</returns>
        public static JsonCommandResult Del(IJsonDocumentStore store, JsonPathRequest request)
        {
            if (store == null) throw new ArgumentNullException(nameof(store));
            if (request == null) throw new ArgumentNullException(nameof(request));
            string path = request.Path ?? ".";
            JsonValue? root = Lookup(store, request.Key);
            if (root == null) return new JsonCommandResult(CommandReply.Zero);
            bool isRoot = IsRootPath(path);
            long deleted = 1;
            if (!isRoot)
            {
                List<IReadOnlyList<string>> paths = FindPaths(root, path, null);
                PrepareForUpdating(paths);
                CommandBudget.BeginChange();
                deleted = 0;
                foreach (IReadOnlyList<string> p in paths)
                {
                    if (Remove(root, p)) deleted++;
                }
            }
            if (deleted == 0) return new JsonCommandResult(CommandReply.Zero);
            bool empty = (root.Kind == JsonValueKindEnum.Array && root.Array.Count == 0) || (root.Kind == JsonValueKindEnum.Object && root.Object.Count == 0);
            return Changed(CommandReply.Int(deleted), request.Key, (empty || isRoot) ? null : root, "json.del", false);
        }

        /// <summary>
        /// <c>JSON.TYPE</c>.
        /// </summary>
        /// <param name="store">Document store.</param>
        /// <param name="request">Request.</param>
        /// <param name="protocol">Reply protocol.</param>
        /// <returns>Result.</returns>
        public static JsonCommandResult Type(IJsonDocumentStore store, JsonPathRequest request, ReplyProtocolEnum protocol)
        {
            if (store == null) throw new ArgumentNullException(nameof(store));
            if (request == null) throw new ArgumentNullException(nameof(request));
            string path = request.Path ?? ".";
            JsonValue? root = Lookup(store, request.Key);
            CommandReply value;
            if (!JsonPath.IsJsonPathSyntax(path))
            {
                RejectProjectionIfCompiles(path);
                value = CommandReply.Nil;
                if (root != null)
                {
                    try
                    {
                        JsonValue first = GetFirst(root, path);
                        value = CommandReply.Bulk(first.TypeName);
                    }
                    catch (CommandException)
                    {
                        value = CommandReply.Nil;
                    }
                }
            }
            else if (root == null)
            {
                value = CommandReply.Nil;
            }
            else
            {
                List<CommandReply> names = new List<CommandReply>();
                foreach (JsonValue v in GetValues(root, path)) names.Add(CommandReply.Bulk(v.TypeName));
                value = CommandReply.Arr(names);
            }
            return new JsonCommandResult(protocol == ReplyProtocolEnum.Resp3 ? CommandReply.Arr(value) : value);
        }

        /// <summary>
        /// <c>JSON.NUMINCRBY</c>, <c>JSON.NUMMULTBY</c> and <c>JSON.NUMPOWBY</c>.
        /// </summary>
        /// <param name="store">Document store.</param>
        /// <param name="request">Request.</param>
        /// <param name="protocol">Reply protocol.</param>
        /// <returns>Result.</returns>
        public static JsonCommandResult Number(IJsonDocumentStore store, JsonNumberRequest request, ReplyProtocolEnum protocol)
        {
            if (store == null) throw new ArgumentNullException(nameof(store));
            if (request == null) throw new ArgumentNullException(nameof(request));
            string eventName = request.Operation == JsonNumberOpEnum.IncrBy ? "json.numincrby" : (request.Operation == JsonNumberOpEnum.MultBy ? "json.nummultby" : "json.numpowby");
            JsonValue root = RequireRoot(store, request.Key);
            List<IReadOnlyList<string>?> paths = FindAllPaths(root, request.Path, v => v.IsNumber);
            CommandBudget.BeginChange();
            bool legacy = !JsonPath.IsJsonPathSyntax(request.Path);
            if (protocol == ReplyProtocolEnum.Resp3 || !legacy)
            {
                List<JsonValue?> results = new List<JsonValue?>();
                bool any = false;
                foreach (IReadOnlyList<string>? p in paths)
                {
                    if (p == null)
                    {
                        results.Add(null);
                        continue;
                    }
                    any = true;
                    results.Add(NumberOp(root, p, request.Operand, request.Operation));
                }
                CommandReply reply;
                if (protocol == ReplyProtocolEnum.Resp3)
                {
                    List<CommandReply> items = new List<CommandReply>();
                    foreach (JsonValue? r in results) items.Add(r == null ? CommandReply.Nil : (r.Kind == JsonValueKindEnum.Integer ? CommandReply.Int(r.Integer) : CommandReply.Dbl(r.ToDouble())));
                    reply = CommandReply.Arr(items);
                }
                else
                {
                    reply = CommandReply.Bulk(JsonFormatter.SerializeList(results));
                }
                return any ? Changed(reply, request.Key, root, eventName, false) : new JsonCommandResult(reply);
            }
            List<IReadOnlyList<string>> found = Flatten(paths);
            if (found.Count == 0) throw new CommandException("ERR Path does not exist or does not contains a number");
            JsonValue last = JsonValue.Null();
            foreach (IReadOnlyList<string> p in found) last = NumberOp(root, p, request.Operand, request.Operation);
            return Changed(CommandReply.Bulk(JsonFormatter.FormatNumber(last)), request.Key, root, eventName, false);
        }

        /// <summary>
        /// <c>JSON.TOGGLE</c>.
        /// </summary>
        /// <param name="store">Document store.</param>
        /// <param name="request">Request.</param>
        /// <returns>Result.</returns>
        public static JsonCommandResult Toggle(IJsonDocumentStore store, JsonPathRequest request)
        {
            if (store == null) throw new ArgumentNullException(nameof(store));
            if (request == null) throw new ArgumentNullException(nameof(request));
            string path = request.Path ?? ".";
            JsonValue root = RequireRoot(store, request.Key);
            if (JsonPath.IsJsonPathSyntax(path))
            {
                List<IReadOnlyList<string>?> paths = FindAllPaths(root, path, v => v.Kind == JsonValueKindEnum.Boolean);
                CommandBudget.BeginChange();
                List<CommandReply> items = new List<CommandReply>();
                bool any = false;
                foreach (IReadOnlyList<string>? p in paths)
                {
                    if (p == null)
                    {
                        items.Add(CommandReply.Nil);
                        continue;
                    }
                    any = true;
                    items.Add(CommandReply.Int(ToggleAt(root, p) ? 1 : 0));
                }
                CommandReply reply = CommandReply.Arr(items);
                return any ? Changed(reply, request.Key, root, "json.toggle", false) : new JsonCommandResult(reply);
            }
            List<IReadOnlyList<string>> found = FindPaths(root, path, v => v.Kind == JsonValueKindEnum.Boolean);
            if (found.Count == 0) throw new CommandException("ERR Path does not exist or not a bool");
            CommandBudget.BeginChange();
            bool last = false;
            foreach (IReadOnlyList<string> p in found) last = ToggleAt(root, p);
            return Changed(CommandReply.Bulk(last ? "true" : "false"), request.Key, root, "json.toggle", false);
        }

        /// <summary>
        /// <c>JSON.STRAPPEND</c>.
        /// </summary>
        /// <param name="store">Document store.</param>
        /// <param name="request">Request.</param>
        /// <returns>Result.</returns>
        public static JsonCommandResult StrAppend(IJsonDocumentStore store, JsonStrAppendRequest request)
        {
            if (store == null) throw new ArgumentNullException(nameof(store));
            if (request == null) throw new ArgumentNullException(nameof(request));
            string path = request.Path ?? ".";
            JsonValue root = RequireRoot(store, request.Key);
            List<IReadOnlyList<string>?> paths = FindAllPaths(root, path, v => v.Kind == JsonValueKindEnum.String);
            CommandBudget.Hold(2L * request.Value.Length * paths.Count);
            CommandBudget.BeginChange();
            if (JsonPath.IsJsonPathSyntax(path))
            {
                List<CommandReply> items = new List<CommandReply>();
                bool any = false;
                foreach (IReadOnlyList<string>? p in paths)
                {
                    if (p == null)
                    {
                        items.Add(CommandReply.Nil);
                        continue;
                    }
                    any = true;
                    items.Add(CommandReply.Int(StrAppendAt(root, p, request.Value)));
                }
                CommandReply reply = CommandReply.Arr(items);
                return any ? Changed(reply, request.Key, root, "json.strappend", false) : new JsonCommandResult(reply);
            }
            List<IReadOnlyList<string>> found = Flatten(paths);
            if (found.Count == 0) throw new CommandException("ERR Path does not exist or not a string");
            long last = 0;
            foreach (IReadOnlyList<string> p in found) last = StrAppendAt(root, p, request.Value);
            return Changed(CommandReply.Int(last), request.Key, root, "json.strappend", false);
        }

        /// <summary>
        /// <c>JSON.STRLEN</c> (lengths in UTF-8 bytes).
        /// </summary>
        /// <param name="store">Document store.</param>
        /// <param name="request">Request.</param>
        /// <returns>Result.</returns>
        public static JsonCommandResult StrLen(IJsonDocumentStore store, JsonPathRequest request)
        {
            if (store == null) throw new ArgumentNullException(nameof(store));
            if (request == null) throw new ArgumentNullException(nameof(request));
            string path = request.Path ?? ".";
            JsonValue? root = Lookup(store, request.Key);
            if (!JsonPath.IsJsonPathSyntax(path))
            {
                if (root == null) return new JsonCommandResult(CommandReply.Nil);
                JsonValue first = GetFirst(root, path);
                if (first.Kind != JsonValueKindEnum.String) throw new CommandException(ExpectedError("string"));
                return new JsonCommandResult(CommandReply.Int(Encoding.UTF8.GetByteCount(first.String)));
            }
            if (root == null) throw new CommandException(NonexistentKeyError);
            List<CommandReply> items = new List<CommandReply>();
            foreach (JsonValue? v in FindAllValues(root, path, x => x.Kind == JsonValueKindEnum.String))
            {
                items.Add(v == null ? CommandReply.Nil : CommandReply.Int(Encoding.UTF8.GetByteCount(v.String)));
            }
            return new JsonCommandResult(CommandReply.Arr(items));
        }

        /// <summary>
        /// <c>JSON.ARRAPPEND</c>.
        /// </summary>
        /// <param name="store">Document store.</param>
        /// <param name="request">Request.</param>
        /// <returns>Result.</returns>
        public static JsonCommandResult ArrAppend(IJsonDocumentStore store, JsonArrAppendRequest request)
        {
            if (store == null) throw new ArgumentNullException(nameof(store));
            if (request == null) throw new ArgumentNullException(nameof(request));
            List<JsonValue> values = new List<JsonValue>();
            foreach (byte[] v in request.Values) values.Add(ParseValue(v, null));
            JsonValue root = RequireRoot(store, request.Key);
            List<IReadOnlyList<string>?> paths = FindAllPaths(root, request.Path, v => v.Kind == JsonValueKindEnum.Array);
            BeginCopies(values, paths.Count);
            if (JsonPath.IsJsonPathSyntax(request.Path))
            {
                List<CommandReply> items = new List<CommandReply>();
                bool any = false;
                foreach (IReadOnlyList<string>? p in paths)
                {
                    if (p == null)
                    {
                        items.Add(CommandReply.Nil);
                        continue;
                    }
                    any = true;
                    items.Add(CommandReply.Int(ArrAppendAt(root, p, values)));
                }
                CommandReply reply = CommandReply.Arr(items);
                return any ? Changed(reply, request.Key, root, "json.arrappend", false) : new JsonCommandResult(reply);
            }
            List<IReadOnlyList<string>> found = Flatten(paths);
            if (found.Count == 0) throw new CommandException("ERR Path does not exist or not an array");
            long last = 0;
            foreach (IReadOnlyList<string> p in found) last = ArrAppendAt(root, p, values);
            return Changed(CommandReply.Int(last), request.Key, root, "json.arrappend", false);
        }

        /// <summary>
        /// <c>JSON.ARRINDEX</c>.
        /// </summary>
        /// <param name="store">Document store.</param>
        /// <param name="request">Request.</param>
        /// <returns>Result.</returns>
        public static JsonCommandResult ArrIndex(IJsonDocumentStore store, JsonArrIndexRequest request)
        {
            if (store == null) throw new ArgumentNullException(nameof(store));
            if (request == null) throw new ArgumentNullException(nameof(request));
            JsonValue? root = Lookup(store, request.Key);
            JsonValue needle = ParseOperand(request.Value);
            if (root == null) throw new CommandException(PathDoesNotExistError);
            if (!JsonPath.IsJsonPathSyntax(request.Path))
            {
                JsonValue arr = GetFirst(root, request.Path);
                long? found = FirstIndex(arr, needle, request.Start, request.Stop);
                if (found == null) throw new CommandException(ExpectedError("array"));
                return new JsonCommandResult(CommandReply.Int(found.Value));
            }
            List<CommandReply> items = new List<CommandReply>();
            foreach (JsonValue v in GetValues(root, request.Path))
            {
                long? found = FirstIndex(v, needle, request.Start, request.Stop);
                items.Add(found == null ? CommandReply.Nil : CommandReply.Int(found.Value));
            }
            return new JsonCommandResult(CommandReply.Arr(items));
        }

        /// <summary>
        /// <c>JSON.ARRINSERT</c>.
        /// </summary>
        /// <param name="store">Document store.</param>
        /// <param name="request">Request.</param>
        /// <returns>Result.</returns>
        public static JsonCommandResult ArrInsert(IJsonDocumentStore store, JsonArrInsertRequest request)
        {
            if (store == null) throw new ArgumentNullException(nameof(store));
            if (request == null) throw new ArgumentNullException(nameof(request));
            List<JsonValue> values = new List<JsonValue>();
            foreach (byte[] v in request.Values) values.Add(ParseValue(v, null));
            JsonValue root = RequireRoot(store, request.Key);
            int operandDepth = 0;
            foreach (JsonValue v in values) operandDepth = Math.Max(operandDepth, v.Depth());
            List<IReadOnlyList<string>?> paths = new List<IReadOnlyList<string>?>();
            foreach (JsonPathMatch m in SelectForWrite(root, request.Path))
            {
                if (m.Value.Kind != JsonValueKindEnum.Array)
                {
                    paths.Add(null);
                    continue;
                }
                InsertionIndex(request.Index, m.Value.Array.Count);
                if (m.Path.Count + 1 + operandDepth >= _MaxDepth) throw new CommandException(RecursionLimitError);
                paths.Add(m.Path);
            }
            BeginCopies(values, paths.Count);
            if (JsonPath.IsJsonPathSyntax(request.Path))
            {
                CommandReply[] items = new CommandReply[paths.Count];
                for (int i = 0; i < items.Length; i++) items[i] = CommandReply.Nil;
                bool any = false;
                foreach (int i in SortedIndexes(paths))
                {
                    any = true;
                    items[i] = CommandReply.Int(ArrInsertAt(root, paths[i]!, values, request.Index, operandDepth));
                }
                CommandReply reply = CommandReply.Arr(items);
                return any ? Changed(reply, request.Key, root, "json.arrinsert", false) : new JsonCommandResult(reply);
            }
            List<IReadOnlyList<string>> found = SortForMutation(Flatten(paths));
            if (found.Count == 0) throw new CommandException("ERR Path does not exist or not an array");
            long last = 0;
            foreach (IReadOnlyList<string> p in found) last = ArrInsertAt(root, p, values, request.Index, operandDepth);
            return Changed(CommandReply.Int(last), request.Key, root, "json.arrinsert", false);
        }

        /// <summary>
        /// <c>JSON.ARRLEN</c>.
        /// </summary>
        /// <param name="store">Document store.</param>
        /// <param name="request">Request.</param>
        /// <returns>Result.</returns>
        public static JsonCommandResult ArrLen(IJsonDocumentStore store, JsonPathRequest request)
        {
            if (store == null) throw new ArgumentNullException(nameof(store));
            if (request == null) throw new ArgumentNullException(nameof(request));
            string path = request.Path ?? ".";
            bool legacy = !JsonPath.IsJsonPathSyntax(path);
            JsonValue? root = Lookup(store, request.Key);
            if (root == null)
            {
                if (legacy) return new JsonCommandResult(CommandReply.Nil);
                throw new CommandException(NonexistentKeyError);
            }
            List<JsonValue?> values = FindAllValues(root, path, v => v.Kind == JsonValueKindEnum.Array);
            if (legacy)
            {
                if (values.Count == 0) throw new CommandException(PathDoesNotExistError);
                if (values[0] == null) throw new CommandException("ERR Path does not exist or not an array");
                return new JsonCommandResult(CommandReply.Int(values[0]!.Array.Count));
            }
            List<CommandReply> items = new List<CommandReply>();
            foreach (JsonValue? v in values) items.Add(v == null ? CommandReply.Nil : CommandReply.Int(v.Array.Count));
            return new JsonCommandResult(CommandReply.Arr(items));
        }

        /// <summary>
        /// <c>JSON.ARRPOP</c>.
        /// </summary>
        /// <param name="store">Document store.</param>
        /// <param name="request">Request.</param>
        /// <param name="protocol">Reply protocol.</param>
        /// <returns>Result.</returns>
        public static JsonCommandResult ArrPop(IJsonDocumentStore store, JsonArrPopRequest request, ReplyProtocolEnum protocol)
        {
            if (store == null) throw new ArgumentNullException(nameof(store));
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (request.FormatGiven && protocol == ReplyProtocolEnum.Resp2) throw new CommandException(FormatOnResp2Error);
            string path = request.Path ?? ".";
            long index = request.Path == null ? Int64.MaxValue : request.Index;
            JsonValue? maybeRoot = Lookup(store, request.Key);
            if (!JsonPath.IsJsonPathSyntax(path))
            {
                if (request.Format != JsonReplyFormatEnum.Strings) throw new CommandException("Legacy paths are supported only with FORMAT STRINGS");
                if (maybeRoot == null) throw new CommandException(NonexistentKeyError);
                List<IReadOnlyList<string>> found = SortForMutation(FindPaths(maybeRoot, path, v => v.Kind == JsonValueKindEnum.Array));
                if (found.Count == 0) throw new CommandException("ERR Path does not exist or not an array");
                CommandBudget.BeginChange();
                CommandReply last = CommandReply.Nil;
                foreach (IReadOnlyList<string> p in found)
                {
                    JsonValue? popped = ArrPopAt(maybeRoot, p, index);
                    last = popped == null ? CommandReply.Nil : CommandReply.Bulk(JsonFormatter.Serialize(popped));
                }
                return Changed(last, request.Key, maybeRoot, "json.arrpop", false);
            }
            if (maybeRoot == null) throw new CommandException(NonexistentKeyError);
            JsonValue root = maybeRoot;
            List<IReadOnlyList<string>?> paths = FindAllPaths(root, path, v => v.Kind == JsonValueKindEnum.Array);
            CommandBudget.BeginChange();
            CommandReply[] items = new CommandReply[paths.Count];
            for (int i = 0; i < items.Length; i++) items[i] = CommandReply.Nil;
            bool any = false;
            bool resp3Reply = protocol == ReplyProtocolEnum.Resp3 && request.Format != JsonReplyFormatEnum.String && request.Format != JsonReplyFormatEnum.Strings;
            foreach (int i in SortedIndexes(paths))
            {
                JsonValue? popped = ArrPopAt(root, paths[i]!, index);
                if (popped == null) continue;
                any = true;
                items[i] = resp3Reply ? JsonReplies.ToResp3(popped, request.Format, JsonFormatOptions.Compact) : CommandReply.Bulk(JsonFormatter.Serialize(popped));
            }
            CommandReply reply = CommandReply.Arr(items);
            return any ? Changed(reply, request.Key, root, "json.arrpop", false) : new JsonCommandResult(reply);
        }

        /// <summary>
        /// <c>JSON.ARRTRIM</c>.
        /// </summary>
        /// <param name="store">Document store.</param>
        /// <param name="request">Request.</param>
        /// <returns>Result.</returns>
        public static JsonCommandResult ArrTrim(IJsonDocumentStore store, JsonArrTrimRequest request)
        {
            if (store == null) throw new ArgumentNullException(nameof(store));
            if (request == null) throw new ArgumentNullException(nameof(request));
            JsonValue root = RequireRoot(store, request.Key);
            if (JsonPath.IsJsonPathSyntax(request.Path))
            {
                List<IReadOnlyList<string>?> paths = FindAllPaths(root, request.Path, v => v.Kind == JsonValueKindEnum.Array);
                CommandBudget.BeginChange();
                CommandReply[] items = new CommandReply[paths.Count];
                for (int i = 0; i < items.Length; i++) items[i] = CommandReply.Nil;
                bool any = false;
                foreach (int i in SortedIndexes(paths))
                {
                    any = true;
                    items[i] = CommandReply.Int(ArrTrimAt(root, paths[i]!, request.Start, request.Stop));
                }
                CommandReply reply = CommandReply.Arr(items);
                return any ? Changed(reply, request.Key, root, "json.arrtrim", false) : new JsonCommandResult(reply);
            }
            List<IReadOnlyList<string>> found = SortForMutation(FindPaths(root, request.Path, v => v.Kind == JsonValueKindEnum.Array));
            if (found.Count == 0) throw new CommandException("ERR Path does not exist or not an array");
            CommandBudget.BeginChange();
            long last = 0;
            foreach (IReadOnlyList<string> p in found) last = ArrTrimAt(root, p, request.Start, request.Stop);
            return Changed(CommandReply.Int(last), request.Key, root, "json.arrtrim", false);
        }

        /// <summary>
        /// <c>JSON.OBJKEYS</c>.
        /// </summary>
        /// <param name="store">Document store.</param>
        /// <param name="request">Request.</param>
        /// <returns>Result.</returns>
        public static JsonCommandResult ObjKeys(IJsonDocumentStore store, JsonPathRequest request)
        {
            if (store == null) throw new ArgumentNullException(nameof(store));
            if (request == null) throw new ArgumentNullException(nameof(request));
            string path = request.Path ?? ".";
            JsonValue? root = Lookup(store, request.Key);
            if (!JsonPath.IsJsonPathSyntax(path))
            {
                RejectProjectionIfCompiles(path);
                if (root == null) return new JsonCommandResult(CommandReply.Nil);
                JsonValue first;
                try
                {
                    first = GetFirst(root, path);
                }
                catch (CommandException)
                {
                    return new JsonCommandResult(CommandReply.Nil);
                }
                if (first.Kind != JsonValueKindEnum.Object) throw new CommandException("ERR Path does not exist or not an object");
                return new JsonCommandResult(KeysReply(first));
            }
            if (root == null) throw new CommandException(NonexistentKeyError);
            List<CommandReply> items = new List<CommandReply>();
            foreach (JsonValue? v in FindAllValues(root, path, x => x.Kind == JsonValueKindEnum.Object)) items.Add(v == null ? CommandReply.Nil : KeysReply(v));
            return new JsonCommandResult(CommandReply.Arr(items));
        }

        /// <summary>
        /// <c>JSON.OBJLEN</c>.
        /// </summary>
        /// <param name="store">Document store.</param>
        /// <param name="request">Request.</param>
        /// <returns>Result.</returns>
        public static JsonCommandResult ObjLen(IJsonDocumentStore store, JsonPathRequest request)
        {
            if (store == null) throw new ArgumentNullException(nameof(store));
            if (request == null) throw new ArgumentNullException(nameof(request));
            string path = request.Path ?? ".";
            JsonValue? root = Lookup(store, request.Key);
            if (!JsonPath.IsJsonPathSyntax(path))
            {
                if (root == null) return new JsonCommandResult(CommandReply.Nil);
                RejectProjectionIfCompiles(path);
                JsonValue first;
                try
                {
                    first = GetFirst(root, path);
                }
                catch (CommandException)
                {
                    return new JsonCommandResult(CommandReply.Nil);
                }
                if (first.Kind != JsonValueKindEnum.Object) throw new CommandException(ExpectedError("object"));
                return new JsonCommandResult(CommandReply.Int(first.Object.Count));
            }
            if (root == null) throw new CommandException("ERR Path does not exist or not an object");
            List<CommandReply> items = new List<CommandReply>();
            foreach (JsonValue? v in FindAllValues(root, path, x => x.Kind == JsonValueKindEnum.Object)) items.Add(v == null ? CommandReply.Nil : CommandReply.Int(v.Object.Count));
            return new JsonCommandResult(CommandReply.Arr(items));
        }

        /// <summary>
        /// <c>JSON.CLEAR</c>: empties objects and arrays and sets numbers to 0.
        /// </summary>
        /// <param name="store">Document store.</param>
        /// <param name="request">Request.</param>
        /// <returns>Result.</returns>
        public static JsonCommandResult Clear(IJsonDocumentStore store, JsonPathRequest request)
        {
            if (store == null) throw new ArgumentNullException(nameof(store));
            if (request == null) throw new ArgumentNullException(nameof(request));
            string path = request.Path ?? ".";
            JsonValue root = RequireRoot(store, request.Key);
            List<IReadOnlyList<string>> paths = FindPaths(root, path, v =>
            {
                switch (v.Kind)
                {
                    case JsonValueKindEnum.Array: return v.Array.Count > 0;
                    case JsonValueKindEnum.Object: return v.Object.Count > 0;
                    case JsonValueKindEnum.Integer: return v.Integer != 0;
                    case JsonValueKindEnum.Unsigned: return v.Unsigned != 0;
                    case JsonValueKindEnum.Double: return v.Double != 0.0;
                    default: return false;
                }
            });
            CommandBudget.BeginChange();
            long cleared = 0;
            foreach (IReadOnlyList<string> p in paths) cleared += ClearAt(root, p);
            CommandReply reply = CommandReply.Int(cleared);
            return cleared > 0 ? Changed(reply, request.Key, root, "json.clear", false) : new JsonCommandResult(reply);
        }

        /// <summary>
        /// <c>JSON.DEBUG MEMORY</c>: PepperX reports the §3.3 accounting estimate of each value
        /// (<see cref="JsonDocumentCodec.EstimateBytes(JsonValue)"/>), not allocator bytes.
        /// </summary>
        /// <param name="store">Document store.</param>
        /// <param name="request">Request.</param>
        /// <returns>Result.</returns>
        public static JsonCommandResult DebugMemory(IJsonDocumentStore store, JsonPathRequest request)
        {
            if (store == null) throw new ArgumentNullException(nameof(store));
            if (request == null) throw new ArgumentNullException(nameof(request));
            string path = request.Path ?? ".";
            JsonValue? root = Lookup(store, request.Key);
            if (!JsonPath.IsJsonPathSyntax(path))
            {
                if (root == null) return new JsonCommandResult(CommandReply.Zero);
                return new JsonCommandResult(CommandReply.Int(JsonDocumentCodec.EstimateBytes(GetFirst(root, path))));
            }
            if (root == null) return new JsonCommandResult(CommandReply.EmptyArray);
            List<CommandReply> items = new List<CommandReply>();
            foreach (JsonValue v in GetValues(root, path)) items.Add(CommandReply.Int(JsonDocumentCodec.EstimateBytes(v)));
            return new JsonCommandResult(CommandReply.Arr(items));
        }

        /// <summary>
        /// <c>JSON.RESP</c>.
        /// </summary>
        /// <param name="store">Document store.</param>
        /// <param name="request">Request.</param>
        /// <returns>Result.</returns>
        public static JsonCommandResult Resp(IJsonDocumentStore store, JsonPathRequest request)
        {
            if (store == null) throw new ArgumentNullException(nameof(store));
            if (request == null) throw new ArgumentNullException(nameof(request));
            string path = request.Path ?? ".";
            JsonValue? root = Lookup(store, request.Key);
            if (root == null) return new JsonCommandResult(CommandReply.Nil);
            JsonPath q = Compile(path);
            IReadOnlyList<JsonValue> values = q.Evaluate(root);
            if (!q.IsProjection && q.IsLegacy)
            {
                if (values.Count == 0) throw new CommandException(PathDoesNotExistError);
                return new JsonCommandResult(JsonReplies.RespSerialize(values[0]));
            }
            List<CommandReply> items = new List<CommandReply>();
            foreach (JsonValue v in values) items.Add(JsonReplies.RespSerialize(v));
            return new JsonCommandResult(CommandReply.Arr(items));
        }

        #endregion

        #region Private-Methods

        private static string RedisErrorsWrongArity(string command)
        {
            return "ERR wrong number of arguments for '" + command + "' command";
        }

        private static string ExpectedError(string type)
        {
            return "WRONGTYPE wrong type of path value - expected " + type;
        }

        private static JsonCommandResult Changed(CommandReply reply, string key, JsonValue? root, string eventName, bool created)
        {
            return new JsonCommandResult(reply, new JsonDocumentChange[] { new JsonDocumentChange(key, root, eventName, created) });
        }

        private static JsonCommandResult Failed(CommandException error, string key, JsonValue root, string eventName)
        {
            return new JsonCommandResult(CommandReply.Error(error.Message), new JsonDocumentChange[] { new JsonDocumentChange(key, root, eventName, false) });
        }

        private static JsonValue? Lookup(IJsonDocumentStore store, string key)
        {
            JsonValue? root;
            JsonDocumentStateEnum state = store.TryGet(key, out root);
            if (state == JsonDocumentStateEnum.WrongType) throw new CommandException(WrongTypeError);
            return state == JsonDocumentStateEnum.Json ? root : null;
        }

        private static JsonValue RequireRoot(IJsonDocumentStore store, string key)
        {
            JsonValue? root = Lookup(store, key);
            if (root == null) throw new CommandException(NonexistentKeyError);
            return root;
        }

        private static JsonPath Compile(string path)
        {
            try
            {
                return JsonPath.Compile(path);
            }
            catch (JsonPathException e)
            {
                throw new CommandException(e.Message);
            }
        }

        private static void RejectProjectionIfCompiles(string path)
        {
            JsonPath? q = null;
            try
            {
                q = JsonPath.Compile(path);
            }
            catch (JsonPathException)
            {
                q = null;
            }
            if (q != null && q.IsProjection) throw new CommandException(ProjectionReadOnlyError);
        }

        private static string FixedPath(string path)
        {
            if (JsonPath.IsJsonPathSyntax(path)) return path;
            if (path == ".") return "$";
            if (path.StartsWith(".", StringComparison.Ordinal)) return "$" + path;
            return "$." + path;
        }

        private static bool IsRootPath(string path)
        {
            return FixedPath(path) == "$";
        }

        private static JsonValue ParseValue(byte[] text, JsonFloatTypeEnum? floatType)
        {
            try
            {
                return JsonParser.Parse(text, floatType);
            }
            catch (JsonParseException e)
            {
                throw new CommandException(e.Message);
            }
        }

        private static JsonValue ParseOperand(byte[] text)
        {
            try
            {
                return JsonParser.Parse(text);
            }
            catch (JsonParseException e)
            {
                throw new CommandException("ERR " + e.Message);
            }
        }

        private static IReadOnlyList<JsonPathMatch> SelectForWrite(JsonValue root, string path)
        {
            JsonPath q = Compile(path);
            if (q.IsProjection) throw new CommandException(ProjectionReadOnlyError);
            return q.Select(root);
        }

        private static IReadOnlyList<JsonValue> GetValues(JsonValue root, string path)
        {
            JsonPath q = Compile(path);
            if (q.IsProjection) throw new CommandException(ProjectionReadOnlyError);
            return q.Evaluate(root);
        }

        private static JsonValue GetFirst(JsonValue root, string path)
        {
            IReadOnlyList<JsonValue> values = GetValues(root, path);
            if (values.Count == 0) throw new CommandException(PathDoesNotExistError);
            return values[0];
        }

        private static List<IReadOnlyList<string>> FindPaths(JsonValue root, string path, Func<JsonValue, bool>? predicate)
        {
            List<IReadOnlyList<string>> result = new List<IReadOnlyList<string>>();
            foreach (JsonPathMatch m in SelectForWrite(root, path))
            {
                if (predicate == null || predicate(m.Value)) result.Add(m.Path);
            }
            return result;
        }

        private static List<IReadOnlyList<string>?> FindAllPaths(JsonValue root, string path, Func<JsonValue, bool> predicate)
        {
            List<IReadOnlyList<string>?> result = new List<IReadOnlyList<string>?>();
            foreach (JsonPathMatch m in SelectForWrite(root, path)) result.Add(predicate(m.Value) ? m.Path : null);
            return result;
        }

        private static List<JsonValue?> FindAllValues(JsonValue root, string path, Func<JsonValue, bool> predicate)
        {
            List<JsonValue?> result = new List<JsonValue?>();
            foreach (JsonPathMatch m in SelectForWrite(root, path)) result.Add(predicate(m.Value) ? m.Value : null);
            return result;
        }

        private static List<IReadOnlyList<string>> Flatten(List<IReadOnlyList<string>?> paths)
        {
            List<IReadOnlyList<string>> result = new List<IReadOnlyList<string>>();
            foreach (IReadOnlyList<string>? p in paths)
            {
                if (p != null) result.Add(p);
            }
            return result;
        }

        private static CommandReply KeysReply(JsonValue obj)
        {
            List<CommandReply> keys = new List<CommandReply>();
            for (int i = 0; i < obj.Object.Count; i++) keys.Add(CommandReply.Bulk(obj.Object.KeyAt(i)));
            return CommandReply.Arr(keys);
        }

        private static bool TryParseUsize(string s, out int value)
        {
            value = 0;
            int i = 0;
            if (s.Length > 0 && s[0] == '+') i = 1;
            if (i >= s.Length) return false;
            ulong acc = 0;
            for (; i < s.Length; i++)
            {
                char c = s[i];
                if (c < '0' || c > '9') return false;
                ulong next = acc * 10 + (ulong)(c - '0');
                if (acc > (UInt64.MaxValue - (ulong)(c - '0')) / 10) return false;
                acc = next;
            }
            value = acc > Int32.MaxValue ? Int32.MaxValue : (int)acc;
            return true;
        }

        private static Located? Follow(JsonValue root, IReadOnlyList<string> path)
        {
            JsonValue current = root;
            JsonArray? typedParent = null;
            int typedIndex = 0;
            for (int i = 0; i < path.Count; i++)
            {
                if (typedParent != null) return null;
                if (current.Kind == JsonValueKindEnum.Object)
                {
                    JsonValue? next = current.Object.Get(path[i]);
                    if (next == null) return null;
                    current = next;
                }
                else if (current.Kind == JsonValueKindEnum.Array)
                {
                    int index;
                    if (!TryParseUsize(path[i], out index) || index >= current.Array.Count) return null;
                    JsonArray arr = current.Array;
                    if (arr.Tag != JsonArrayTagEnum.Heterogeneous)
                    {
                        typedParent = arr;
                        typedIndex = index;
                    }
                    current = arr[index];
                }
                else
                {
                    return null;
                }
            }
            return new Located(current, typedParent, typedIndex, path.Count);
        }

        private static Located FollowOrFail(JsonValue root, IReadOnlyList<string> path)
        {
            Located? loc = Follow(root, path);
            if (loc == null) throw new CommandException(PathDoesNotExistError);
            return loc;
        }

        private static Located FollowPlain(JsonValue root, IReadOnlyList<string> path)
        {
            Located loc = FollowOrFail(root, path);
            if (loc.TypedParent != null) throw new CommandException(BadObjectError);
            return loc;
        }

        private static bool Remove(JsonValue root, IReadOnlyList<string> path)
        {
            if (path.Count == 0) return false;
            List<string> parentPath = new List<string>(path);
            string token = parentPath[parentPath.Count - 1];
            parentPath.RemoveAt(parentPath.Count - 1);
            Located? parent = Follow(root, parentPath);
            if (parent == null || parent.TypedParent != null) return false;
            if (parent.Node.Kind == JsonValueKindEnum.Object) return parent.Node.Object.Remove(token) != null;
            if (parent.Node.Kind == JsonValueKindEnum.Array)
            {
                int index;
                if (!TryParseUsize(token, out index) || index >= parent.Node.Array.Count) return false;
                parent.Node.Array.RemoveAt(index);
                return true;
            }
            return false;
        }

        private static bool SetValueAt(ref JsonValue root, IReadOnlyList<string> path, JsonValue value)
        {
            if (path.Count == 0)
            {
                root = value;
                return true;
            }
            Located? loc = Follow(root, path);
            if (loc == null) return false;
            if (loc.Depth + value.Depth() >= _MaxDepth) return false;
            if (loc.TypedParent != null) loc.TypedParent.Replace(loc.Index, value);
            else loc.Node.Assign(value);
            return true;
        }

        private static bool DictAdd(JsonValue root, IReadOnlyList<string> path, string key, JsonValue value)
        {
            Located loc = FollowPlain(root, path);
            if (loc.Depth + 1 + value.Depth() >= _MaxDepth) throw new CommandException(RecursionLimitError);
            if (loc.Node.Kind != JsonValueKindEnum.Object) return false;
            if (loc.Node.Object.ContainsKey(key)) return false;
            loc.Node.Object.Set(key, value);
            return true;
        }

        private static bool MergeValue(ref JsonValue root, IReadOnlyList<string> path, JsonValue patch)
        {
            Located? loc = Follow(root, path);
            if (loc == null) return false;
            if (loc.TypedParent != null) throw new CommandException(BadObjectError);
            if (!CanMerge(loc.Node, patch, loc.Depth)) return false;
            JsonValue merged = MergeInto(loc.Node, patch);
            if (path.Count == 0) root = merged;
            return true;
        }

        private static bool CanMerge(JsonValue doc, JsonValue patch, int depth)
        {
            if (depth >= _MaxDepth) return false;
            if (patch.Kind != JsonValueKindEnum.Object || doc.Kind != JsonValueKindEnum.Object) return depth + patch.Depth() < _MaxDepth;
            for (int i = 0; i < patch.Object.Count; i++)
            {
                JsonValue v = patch.Object.ValueAt(i);
                if (v.Kind == JsonValueKindEnum.Null) continue;
                JsonValue child = doc.Object.Get(patch.Object.KeyAt(i)) ?? JsonValue.Null();
                if (!CanMerge(child, v, depth + 1)) return false;
            }
            return true;
        }

        private static JsonValue MergeInto(JsonValue doc, JsonValue patch)
        {
            if (patch.Kind != JsonValueKindEnum.Object)
            {
                doc.Assign(patch);
                return doc;
            }
            if (doc.Kind != JsonValueKindEnum.Object) doc.Assign(JsonValue.NewObject());
            for (int i = 0; i < patch.Object.Count; i++)
            {
                string key = patch.Object.KeyAt(i);
                JsonValue v = patch.Object.ValueAt(i);
                if (v.Kind == JsonValueKindEnum.Null)
                {
                    doc.Object.Remove(key);
                    continue;
                }
                JsonValue? child = doc.Object.Get(key);
                if (child == null)
                {
                    child = JsonValue.Null();
                    doc.Object.Set(key, child);
                }
                MergeInto(child, v);
            }
            return doc;
        }

        private static List<Update> FindPaths(JsonValue root, JsonPath q, SetModeEnum mode)
        {
            if (q.IsProjection) throw new CommandException(ProjectionReadOnlyError);
            List<Update> updates = new List<Update>();
            if (mode != SetModeEnum.NotExists)
            {
                List<IReadOnlyList<string>> paths = new List<IReadOnlyList<string>>();
                foreach (JsonPathMatch m in q.Select(root)) paths.Add(m.Path);
                if (mode != SetModeEnum.Merge) PrepareForUpdating(paths);
                foreach (IReadOnlyList<string> p in paths) updates.Add(new Update(p, null));
            }
            if (mode == SetModeEnum.AlreadyExists || updates.Count > 0) return updates;
            ValidateLegacyCreationPath(q, root);
            string? key;
            JsonPath? parent = q.WithoutLastObjectKey(out key);
            if (parent != null && key != null)
            {
                foreach (JsonPathMatch m in parent.Select(root)) updates.Add(new Update(m.Path, key));
            }
            return updates;
        }

        private static void ValidateLegacyCreationPath(JsonPath q, JsonValue root)
        {
            if (q.IsProjection) throw new CommandException(ProjectionReadOnlyError);
            if (!q.IsStatic) throw new CommandException("ERR wrong static path");
            if (q.Size < 1) throw new CommandException("ERR path must end with object key to set");
            if (q.LastIsIndex() && q.Select(root).Count == 0) throw new CommandException("ERR array index out of range");
        }

        // Every place that a path selects gets a copy of its own.
        private static void HoldCopies(IReadOnlyList<JsonValue> values, int places)
        {
            if (places < 2 || CommandBudget.Current == null) return;
            foreach (JsonValue value in values) CommandBudget.Hold(JsonDocumentCodec.EstimateBytes(value) * places);
        }

        private static void BeginCopies(IReadOnlyList<JsonValue> values, int places)
        {
            // They count themselves once they are made.
            long held = CommandBudget.Held;
            HoldCopies(values, places);
            CommandBudget.ReleaseTo(held);
            CommandBudget.BeginChange();
        }

        private static ApplyOutcomeEnum ApplyUpdates(ref JsonValue root, JsonValue value, List<Update> updates)
        {
            bool any = false;
            bool all = true;
            for (int i = 0; i < updates.Count; i++)
            {
                JsonValue v = i == updates.Count - 1 ? value : value.DeepClone();
                bool ok;
                try
                {
                    ok = updates[i].Key == null ? SetValueAt(ref root, updates[i].Path, v) : DictAdd(root, updates[i].Path, updates[i].Key!, v);
                }
                catch (CommandException)
                {
                    ok = false;
                }
                any |= ok;
                all &= ok;
            }
            if (!any) return ApplyOutcomeEnum.None;
            return all ? ApplyOutcomeEnum.All : ApplyOutcomeEnum.Some;
        }

        private static int ComparePathsForMutation(IReadOnlyList<string> a, IReadOnlyList<string> b)
        {
            int n = Math.Max(a.Count, b.Count);
            for (int i = 0; i < n; i++)
            {
                if (i >= b.Count) return -1;
                if (i >= a.Count) return 1;
                int ia;
                int ib;
                bool na = TryParseUsizeExact(a[i], out ia);
                bool nb = TryParseUsizeExact(b[i], out ib);
                if (!na && !nb)
                {
                    int c = CompareUtf8(a[i], b[i]);
                    if (c != 0) return c;
                    continue;
                }
                if (na && !nb) return 1;
                if (!na && nb) return -1;
                if (ia != ib) return ib.CompareTo(ia);
            }
            return 0;
        }

        private static bool TryParseUsizeExact(string s, out int value)
        {
            return TryParseUsize(s, out value);
        }

        private static int CompareUtf8(string a, string b)
        {
            byte[] x = Encoding.UTF8.GetBytes(a);
            byte[] y = Encoding.UTF8.GetBytes(b);
            int n = Math.Min(x.Length, y.Length);
            for (int i = 0; i < n; i++)
            {
                if (x[i] != y[i]) return x[i] < y[i] ? -1 : 1;
            }
            return x.Length.CompareTo(y.Length);
        }

        private static List<IReadOnlyList<string>> SortForMutation(List<IReadOnlyList<string>> paths)
        {
            if (paths.Count < 2) return paths;
            return paths.OrderBy(p => p, Comparer<IReadOnlyList<string>>.Create(ComparePathsForMutation)).ToList();
        }

        private static List<int> SortedIndexes(List<IReadOnlyList<string>?> paths)
        {
            List<int> indexes = new List<int>();
            for (int i = 0; i < paths.Count; i++)
            {
                if (paths[i] != null) indexes.Add(i);
            }
            if (indexes.Count < 2) return indexes;
            return indexes.OrderBy(i => paths[i]!, Comparer<IReadOnlyList<string>>.Create(ComparePathsForMutation)).ToList();
        }

        private static void PrepareForUpdating(List<IReadOnlyList<string>> paths)
        {
            if (paths.Count < 2) return;
            List<IReadOnlyList<string>> sorted = SortForMutation(paths);
            paths.Clear();
            paths.AddRange(sorted);
            List<string> joined = paths.Select(p => String.Join(",", p)).ToList();
            joined = joined.OrderBy(s => s, Comparer<string>.Create((a, b) =>
            {
                int ia;
                int ib;
                if (TryParseUsize(a, out ia) && TryParseUsize(b, out ib)) return ia.CompareTo(ib);
                return CompareUtf8(a, b);
            })).ToList();
            List<IReadOnlyList<string>> kept = new List<IReadOnlyList<string>>();
            foreach (IReadOnlyList<string> v in paths)
            {
                string path = String.Join(",", v);
                string? found = null;
                foreach (string p in joined)
                {
                    bool prefix = path.StartsWith(p, StringComparison.Ordinal) && (path.Length == p.Length || path[p.Length] == ',');
                    if (prefix)
                    {
                        found = p;
                        break;
                    }
                }
                if (found != null && found == path) kept.Add(v);
            }
            paths.Clear();
            paths.AddRange(kept);
        }

        private static JsonValue NumberOp(JsonValue root, IReadOnlyList<string> path, byte[] operandText, JsonNumberOpEnum op)
        {
            JsonValue operand = ParseOperand(operandText);
            if (!operand.IsNumber) throw new CommandException("bad input number");
            double operandFloat = operand.ToDouble();
            Located loc = FollowOrFail(root, path);
            if (loc.TypedParent == null)
            {
                JsonValue result = NumberOpResult(loc.Node, operand, op);
                loc.Node.Assign(result.DeepClone());
                return result;
            }
            JsonArray arr = loc.TypedParent;
            int index = loc.Index;
            JsonValue current = arr[index];
            JsonArrayTagEnum tag = arr.Tag;
            if (JsonArray.IsInteger(tag))
            {
                bool operandIsInt = operand.Kind == JsonValueKindEnum.Integer || operand.Kind == JsonValueKindEnum.Unsigned;
                if (operandIsInt)
                {
                    Int128 a = current.Kind == JsonValueKindEnum.Unsigned ? (Int128)current.Unsigned : (Int128)current.Integer;
                    Int128 b = operand.Kind == JsonValueKindEnum.Unsigned ? (Int128)operand.Unsigned : (Int128)operand.Integer;
                    Int128? r = IntOp(a, b, op);
                    if (r == null) throw new CommandException("ERR numeric overflow");
                    JsonValue resultValue;
                    if (r.Value >= Int64.MinValue && r.Value <= Int64.MaxValue) resultValue = JsonValue.FromInteger((long)r.Value);
                    else if (r.Value >= 0 && r.Value <= UInt64.MaxValue) resultValue = JsonValue.FromUnsigned((ulong)r.Value);
                    else throw new CommandException("ERR numeric overflow");
                    arr.Replace(index, resultValue.DeepClone());
                    return resultValue;
                }
                double f = FloatOp(current.ToDouble(), operandFloat, op);
                arr.RemoveAt(index);
                if (!Double.IsFinite(f))
                {
                    arr.Insert(index, JsonValue.Null());
                    throw new CommandException("ERR result is not a number");
                }
                arr.Insert(index, JsonValue.FromDouble(f));
                return JsonValue.FromDouble(f);
            }
            double value = FloatOp(current.ToDouble(), operandFloat, op);
            bool half = tag == JsonArrayTagEnum.F16 || tag == JsonArrayTagEnum.BF16;
            if (!Double.IsFinite(value)) throw new CommandException(half ? "ERR result is not a number" : "ERR numeric overflow");
            double narrowed;
            if (tag == JsonArrayTagEnum.F16) narrowed = JsonNumbers.HalfFromDouble(value);
            else if (tag == JsonArrayTagEnum.BF16) narrowed = JsonNumbers.BFloat16FromDouble(value);
            else if (tag == JsonArrayTagEnum.F32) narrowed = (double)(float)value;
            else narrowed = value;
            if (Double.IsFinite(narrowed))
            {
                arr.StoreTypedDouble(index, narrowed);
                return JsonValue.FromDouble(narrowed);
            }
            arr.RemoveAt(index);
            arr.Insert(index, JsonValue.FromDouble(value));
            return JsonValue.FromDouble(value);
        }

        private static JsonValue NumberOpResult(JsonValue value, JsonValue operand, JsonNumberOpEnum op)
        {
            if (value.Kind == JsonValueKindEnum.Integer && operand.Kind == JsonValueKindEnum.Integer)
            {
                Int128? r = IntOp(value.Integer, operand.Integer, op);
                if (r == null || r.Value < Int64.MinValue || r.Value > Int64.MaxValue) throw new CommandException("ERR numeric overflow");
                return JsonValue.FromInteger((long)r.Value);
            }
            double f = FloatOp(value.ToDouble(), operand.ToDouble(), op);
            if (!Double.IsFinite(f)) throw new CommandException("ERR result is not a number");
            return JsonValue.FromDouble(f);
        }

        private static Int128? IntOp(Int128 a, Int128 b, JsonNumberOpEnum op)
        {
            try
            {
                switch (op)
                {
                    case JsonNumberOpEnum.IncrBy: return checked(a + b);
                    case JsonNumberOpEnum.MultBy: return checked(a * b);
                    default:
                        if (b < 0 || b > UInt32.MaxValue) return null;
                        Int128 result = 1;
                        Int128 baseValue = a;
                        uint exp = (uint)b;
                        while (exp > 0)
                        {
                            if ((exp & 1) != 0) result = checked(result * baseValue);
                            exp >>= 1;
                            if (exp > 0) baseValue = checked(baseValue * baseValue);
                        }
                        return result;
                }
            }
            catch (OverflowException)
            {
                return null;
            }
        }

        private static double FloatOp(double a, double b, JsonNumberOpEnum op)
        {
            switch (op)
            {
                case JsonNumberOpEnum.IncrBy: return a + b;
                case JsonNumberOpEnum.MultBy: return a * b;
                default: return Math.Pow(a, b);
            }
        }

        private static bool ToggleAt(JsonValue root, IReadOnlyList<string> path)
        {
            Located loc = FollowPlain(root, path);
            if (loc.Node.Kind != JsonValueKindEnum.Boolean) throw new CommandException(ExpectedError("bool"));
            bool value = !loc.Node.Boolean;
            loc.Node.Assign(JsonValue.FromBoolean(value));
            return value;
        }

        private static long StrAppendAt(JsonValue root, IReadOnlyList<string> path, byte[] suffixText)
        {
            JsonValue suffix = ParseOperand(suffixText);
            if (suffix.Kind != JsonValueKindEnum.String) throw new CommandException(ExpectedError("string"));
            Located loc = FollowPlain(root, path);
            if (loc.Node.Kind != JsonValueKindEnum.String) throw new CommandException(ExpectedError("string"));
            string combined = loc.Node.String + suffix.String;
            loc.Node.Assign(JsonValue.FromString(combined));
            return Encoding.UTF8.GetByteCount(combined);
        }

        private static long ArrAppendAt(JsonValue root, IReadOnlyList<string> path, List<JsonValue> values)
        {
            Located loc = FollowPlain(root, path);
            if (loc.Node.Kind != JsonValueKindEnum.Array) throw new CommandException(ExpectedError("array"));
            foreach (JsonValue v in values)
            {
                if (loc.Depth + 1 + v.Depth() >= _MaxDepth) throw new CommandException(RecursionLimitError);
            }
            foreach (JsonValue v in values) loc.Node.Array.Add(v.DeepClone());
            return loc.Node.Array.Count;
        }

        private static int InsertionIndex(long index, int length)
        {
            long i = index < 0 ? length + index : index;
            if (i < 0 || i > length) throw new CommandException("ERR index out of bounds");
            return (int)i;
        }

        private static long ArrInsertAt(JsonValue root, IReadOnlyList<string> path, List<JsonValue> values, long index, int operandDepth)
        {
            Located loc = FollowPlain(root, path);
            if (loc.Node.Kind != JsonValueKindEnum.Array) throw new CommandException(ExpectedError("array"));
            int at = InsertionIndex(index, loc.Node.Array.Count);
            if (loc.Depth + 1 + operandDepth >= _MaxDepth) throw new CommandException(RecursionLimitError);
            for (int i = 0; i < values.Count; i++) loc.Node.Array.Insert(at + i, values[i].DeepClone());
            return loc.Node.Array.Count;
        }

        private static JsonValue? ArrPopAt(JsonValue root, IReadOnlyList<string> path, long index)
        {
            Located loc = FollowPlain(root, path);
            if (loc.Node.Kind != JsonValueKindEnum.Array) throw new CommandException(ExpectedError("array"));
            JsonArray arr = loc.Node.Array;
            if (arr.Count == 0) return null;
            long len = arr.Count;
            long at = index < 0 ? Math.Max(0, len + index) : Math.Min(index, len - 1);
            return arr.RemoveAt((int)at);
        }

        private static long Normalize(long value, long length)
        {
            if (value < 0) return length - Math.Min(length, value == Int64.MinValue ? Int64.MaxValue : -value);
            if (length > 0) return Math.Min(length - 1, value);
            return 0;
        }

        private static long ArrTrimAt(JsonValue root, IReadOnlyList<string> path, long start, long stop)
        {
            Located loc = FollowPlain(root, path);
            if (loc.Node.Kind != JsonValueKindEnum.Array) throw new CommandException(ExpectedError("array"));
            JsonArray arr = loc.Node.Array;
            long len = arr.Count;
            long normStop = Normalize(stop, len);
            long normStart = (start < 0 || start < len) ? Normalize(start, len) : normStop + 1;
            if (normStart > normStop || len == 0) arr.Keep(0, 0);
            else arr.Keep((int)normStart, (int)(normStop - normStart + 1));
            return arr.Count;
        }

        private static long ClearAt(JsonValue root, IReadOnlyList<string> path)
        {
            Located loc = FollowPlain(root, path);
            switch (loc.Node.Kind)
            {
                case JsonValueKindEnum.Object:
                    loc.Node.Object.Clear();
                    return 1;
                case JsonValueKindEnum.Array:
                    loc.Node.Array.Clear();
                    return 1;
                case JsonValueKindEnum.Integer:
                case JsonValueKindEnum.Unsigned:
                case JsonValueKindEnum.Double:
                    loc.Node.Assign(JsonValue.FromInteger(0));
                    return 1;
                default:
                    return 0;
            }
        }

        private static long? FirstIndex(JsonValue arr, JsonValue needle, long start, long end)
        {
            if (arr.Kind != JsonValueKindEnum.Array) return null;
            long len = arr.Array.Count;
            if (len == 0) return -1;
            long s = start < 0 ? Math.Max(0, len + start) : Math.Min(start, len - 1);
            long e;
            if (end == 0) e = len;
            else if (end < 0) e = Math.Max(0, len + end);
            else e = Math.Min(end, len);
            if (e < s) return -1;
            for (long i = s; i < e; i++)
            {
                if (JsonPathEvaluator.IsEqual(arr.Array[(int)i], needle)) return i;
            }
            return -1;
        }

        #endregion

        #region Private-Classes

        private enum SetModeEnum
        {
            None,
            NotExists,
            AlreadyExists,
            Merge
        }

        private enum ApplyOutcomeEnum
        {
            None,
            Some,
            All
        }

        private sealed class Update
        {
            public IReadOnlyList<string> Path { get; }

            public string? Key { get; }

            public Update(IReadOnlyList<string> path, string? key)
            {
                Path = path;
                Key = key;
            }
        }

        private sealed class Located
        {
            public JsonValue Node { get; }

            public JsonArray? TypedParent { get; }

            public int Index { get; }

            public int Depth { get; }

            public Located(JsonValue node, JsonArray? typedParent, int index, int depth)
            {
                Node = node;
                TypedParent = typedParent;
                Index = index;
                Depth = depth;
            }
        }

        #endregion
    }
}
