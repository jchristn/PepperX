namespace PepperX.Core.Scripting.Host
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;
    using PepperX.Core.Resp;

    /// <summary>
    /// What the scripts of a connection may do, as a proxy such as PepperX.Warden sets it with <c>PEPPERX.SCRIPTCONTEXT</c>: their
    /// containers, the commands allowed in each, and limits. Whatever it does not name is refused. Immutable.
    /// </summary>
    internal sealed class ScriptContext : IScriptCommandPolicy
    {
        #region Internal-Members

        /// <summary>Largest document, in bytes.</summary>
        internal const int MaxBytes = 1024 * 1024;

        /// <summary>Script scope.</summary>
        internal string Scope { get; }

        /// <summary>What to put before channel names. Empty for nothing.</summary>
        internal byte[] ChannelPrefix { get; }

        /// <summary>Container names by database number, or null when scripts use the databases of the server.</summary>
        internal IReadOnlyDictionary<int, string>? Databases => _Databases;

        /// <summary>Whether <c>redis.log</c> writes to the server's log.</summary>
        internal bool AllowLog { get; }

        /// <summary>Longest time a script may run, or null for the server's limit.</summary>
        internal TimeSpan? MaxDuration { get; }

        /// <summary>Most scripts of the scope at once, or 0 for the server's limit.</summary>
        internal int MaxConcurrent { get; }

        #endregion

        #region Private-Members

        private const int _MaxScopeLength = 256;

        private static readonly JsonSerializerOptions _Options = new JsonSerializerOptions { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, MaxDepth = 8 };

        private readonly Dictionary<string, HashSet<string>> _Commands = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        private readonly Dictionary<int, string>? _Databases = null;
        private readonly HashSet<string>? _Everywhere = null;
        private readonly bool _AllowCrossDatabase;

        #endregion

        #region Constructors-and-Factories

        private ScriptContext(ScriptContextDocument document)
        {
            Scope = document.Scope ?? throw Invalid("Scope is missing");
            if (Scope.Length > _MaxScopeLength) throw Invalid("Scope is longer than " + _MaxScopeLength + " characters");
            ChannelPrefix = Encoding.UTF8.GetBytes(document.ChannelPrefix ?? String.Empty);
            AllowLog = document.AllowLog;
            _AllowCrossDatabase = document.AllowCrossDatabase;
            if (document.MaxDurationMs < 0) throw Invalid("MaxDurationMs is negative");
            if (document.MaxDurationMs > 0) MaxDuration = TimeSpan.FromMilliseconds(document.MaxDurationMs);
            if (document.MaxConcurrent < 0) throw Invalid("MaxConcurrent is negative");
            MaxConcurrent = document.MaxConcurrent;

            List<HashSet<string>> sets = new List<HashSet<string>>();
            foreach (List<string?>? names in document.CommandSets ?? throw Invalid("CommandSets is missing"))
            {
                HashSet<string> set = new HashSet<string>(StringComparer.Ordinal);
                foreach (string? name in names ?? throw Invalid("a command set is null")) set.Add(name ?? throw Invalid("a command name is null"));
                sets.Add(set);
            }

            if ((document.Containers == null) == (document.AnyDatabase == null)) throw Invalid("it needs either Containers or AnyDatabase");
            if (document.AnyDatabase != null)
            {
                _Everywhere = SetAt(sets, document.AnyDatabase.Value);
                return;
            }

            _Databases = new Dictionary<int, string>();
            foreach (ScriptContextContainer? container in document.Containers!)
            {
                if (container == null || !Container.IsValidName(container.Name)) throw Invalid("a container has no valid name");
                HashSet<string> commands = SetAt(sets, container.Commands);

                // Two database numbers may select one container, but it has one set of rules.
                if (!_Commands.TryAdd(container.Name!, commands) && (container.Database == null || !ReferenceEquals(_Commands[container.Name!], commands)))
                    throw Invalid("a container is listed twice without a Database of its own, or with different Commands");
                if (container.Database == null) continue;
                if (container.Database < 0 || !_Databases.TryAdd(container.Database.Value, container.Name!)) throw Invalid("a database number is negative or listed twice");
            }
        }

        /// <summary>
        /// Read a context.
        /// </summary>
        /// <param name="json">JSON of a <see cref="ScriptContextDocument"/>.</param>
        /// <returns>The context.</returns>
        /// <exception cref="CommandException">The document is not valid. A property that is not known makes it so, because it could be
        /// a restriction of a later version.</exception>
        internal static ScriptContext Parse(byte[] json)
        {
            ArgumentNullException.ThrowIfNull(json);
            if (json.Length > MaxBytes) throw Invalid("it has more than " + MaxBytes + " bytes");
            try
            {
                return new ScriptContext(JsonSerializer.Deserialize<ScriptContextDocument>(json, _Options) ?? throw Invalid("it is null"));
            }
            catch (JsonException)
            {
                throw Invalid("the JSON is malformed or has a property that this version does not know");
            }
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public bool Allows(RespCommandSpec spec, IReadOnlyList<byte[]> args, DataTypeContainer container)
        {
            ArgumentNullException.ThrowIfNull(spec);
            ArgumentNullException.ThrowIfNull(args);
            ArgumentNullException.ThrowIfNull(container);
            if (!AllowsIn(container.Name, spec.Name)) return false;
            switch (spec.Name)
            {
                case "select":
                    return args.Count < 2 || AllowsTarget(args[1], spec.Name);
                case "move":
                    return _AllowCrossDatabase && (args.Count < 3 || AllowsTarget(args[2], spec.Name));
                case "copy":
                    for (int i = 3; i < args.Count; i++)
                    {
                        if (!String.Equals(Encoding.Latin1.GetString(args[i]), "db", StringComparison.OrdinalIgnoreCase)) continue;
                        if (!_AllowCrossDatabase) return false;
                        if (++i < args.Count && !AllowsTarget(args[i], spec.Name)) return false;
                    }
                    return true;
                case "flushall":
                    if (_Databases == null) return true;
                    foreach (string name in _Databases.Values)
                    {
                        if (!AllowsIn(name, spec.Name)) return false;
                    }
                    return true;
                default:
                    return true;
            }
        }

        #endregion

        #region Private-Methods

        private static CommandException Invalid(string problem)
        {
            return new CommandException("ERR invalid script context: " + problem);
        }

        private static HashSet<string> SetAt(List<HashSet<string>> sets, int position)
        {
            if (position < 0 || position >= sets.Count) throw Invalid("there is no command set " + position.ToString(CultureInfo.InvariantCulture));
            return sets[position];
        }

        private bool AllowsIn(string container, string command)
        {
            HashSet<string>? commands = _Everywhere;
            if (commands == null && !_Commands.TryGetValue(container, out commands)) return false;
            return commands.Contains(command);
        }

        private bool AllowsTarget(byte[] argument, string command)
        {
            // Text that is not a number gets the command's own error.
            if (_Databases == null) return true;
            if (!Int64.TryParse(Encoding.UTF8.GetString(argument), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long index) || index < 0) return true;
            return index <= Int32.MaxValue && _Databases.TryGetValue((int)index, out string? name) && AllowsIn(name, command);
        }

        #endregion
    }
}
