namespace PepperX.Core.Resp
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;

    /// <summary>
    /// One command in the RESP command table: Redis's metadata for it (arity, flags, key positions, ACL categories,
    /// key specs, and the exact <c>COMMAND INFO</c> and <c>COMMAND DOCS</c> replies of the pinned Redis), its
    /// implemented subcommands, and how PepperX runs it: through the shared data-type parser and the engine
    /// (<see cref="DataTypeSpec"/>), or in the RESP layer as a connection or server command.
    /// Immutable once the table is built.
    /// </summary>
    public sealed class RespCommandSpec
    {
        #region Public-Members

        /// <summary>
        /// Lower-case name as Redis reports it (<c>get</c>, <c>client|info</c>, <c>json.set</c>).
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// The name exactly as Redis reports it in <c>COMMAND INFO</c>, <c>COMMAND DOCS</c>, and <c>COMMAND LIST</c>:
        /// lower case for core and most module commands, upper case for the vector-set commands (<c>VADD</c>).
        /// </summary>
        public string RedisName { get; }

        /// <summary>
        /// Analytics operation id (M25.3), assigned when analytics is attached to the handler; -1 until then.
        /// </summary>
        public int AnalyticsOperationId { get; internal set; } = -1;

        /// <summary>
        /// Redis arity (positive: exact count including the name; negative: at least the absolute value).
        /// </summary>
        public int Arity { get; }

        /// <summary>
        /// Command flags (<c>write</c>, <c>denyoom</c>, <c>readonly</c>, <c>fast</c>, ...).
        /// </summary>
        public IReadOnlyList<string> Flags { get; }

        /// <summary>
        /// ACL categories (<c>@read</c>, <c>@string</c>, ...).
        /// </summary>
        public IReadOnlyList<string> AclCategories { get; }

        /// <summary>
        /// Key specifications.
        /// </summary>
        public IReadOnlyList<RespKeySpec> KeySpecs { get; }

        /// <summary>
        /// Implemented subcommands (for container commands such as <c>CLIENT</c>, <c>OBJECT</c>, <c>XGROUP</c>).
        /// </summary>
        public IReadOnlyList<RespCommandSpec> Subcommands { get; }

        /// <summary>
        /// The <c>COMMAND INFO</c> entry, as the pinned Redis sends it (subcommands limited to the implemented ones).
        /// </summary>
        public CommandReply Info { get; }

        /// <summary>
        /// The <c>COMMAND DOCS</c> entry (a map), or null when Redis has none.
        /// </summary>
        public CommandReply? Docs { get; }

        /// <summary>
        /// The shared data-type command (parsed by <see cref="DataTypeCommandParser"/> and run on the engine), or
        /// null for a command the RESP layer answers itself.
        /// </summary>
        public DataTypeCommandSpec? DataTypeSpec { get; }

        /// <summary>
        /// Whether the RESP layer answers the command itself (connection and server commands).
        /// </summary>
        public bool IsServerCommand => DataTypeSpec == null;

        /// <summary>
        /// Whether the metadata came from the pinned Redis (false for a command Redis does not ship, whose entry is
        /// generated from the data-type table).
        /// </summary>
        public bool FromRedis { get; }

        /// <summary>
        /// The module that provides the command in Redis (<c>ReJSON</c>, <c>bf</c>, ...), or null for core commands.
        /// </summary>
        public string? Module { get; }

        /// <summary>
        /// Whether Redis refuses the command when memory is over the limit (the <c>denyoom</c> flag).
        /// </summary>
        public bool IsDenyOom => HasFlag("denyoom");

        /// <summary>
        /// Whether the command may write.
        /// </summary>
        public bool IsWrite => HasFlag("write");

        /// <summary>
        /// Whether the command never modifies data (the <c>readonly</c> flag).
        /// </summary>
        public bool IsReadOnly => HasFlag("readonly");

        /// <summary>
        /// The command's properties as PepperX classifies them: the data-type table's flags
        /// (<see cref="DataTypeCommandSpec.Flags"/>, which carry <see cref="DataTypeCommandFlagsEnum.ContainerWide"/>)
        /// for a data-type command, or the pinned Redis's flags mapped onto <see cref="DataTypeCommandFlagsEnum"/>
        /// (<c>write</c>, <c>readonly</c>, <c>denyoom</c>, <c>blocking</c>, <c>fast</c>, <c>movablekeys</c>) for a
        /// connection or server command. A connection command such as <c>PING</c> has neither
        /// <see cref="DataTypeCommandFlagsEnum.Write"/> nor <see cref="DataTypeCommandFlagsEnum.ReadOnly"/>.
        /// </summary>
        public DataTypeCommandFlagsEnum CommandFlags { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="name">Lower-case name.</param>
        /// <param name="arity">Arity.</param>
        /// <param name="flags">Flags.</param>
        /// <param name="aclCategories">ACL categories.</param>
        /// <param name="keySpecs">Key specs.</param>
        /// <param name="subcommands">Implemented subcommands.</param>
        /// <param name="info">The <c>COMMAND INFO</c> entry.</param>
        /// <param name="docs">The <c>COMMAND DOCS</c> entry, or null.</param>
        /// <param name="dataTypeSpec">Data-type table entry, or null for a server command.</param>
        /// <param name="fromRedis">Whether the metadata came from Redis.</param>
        /// <param name="module">Module name, or null.</param>
        public RespCommandSpec(string name, int arity, IReadOnlyList<string> flags, IReadOnlyList<string> aclCategories, IReadOnlyList<RespKeySpec> keySpecs, IReadOnlyList<RespCommandSpec> subcommands, CommandReply info, CommandReply? docs, DataTypeCommandSpec? dataTypeSpec, bool fromRedis, string? module)
        {
            if (String.IsNullOrEmpty(name)) throw new ArgumentNullException(nameof(name));
            Name = name;
            string? reported = info?.Items != null && info.Items.Count > 0 ? info.Items[0].AsString() : null;
            RedisName = String.Equals(reported, name, StringComparison.OrdinalIgnoreCase) ? reported! : name;
            Arity = arity;
            Flags = flags ?? Array.Empty<string>();
            AclCategories = aclCategories ?? Array.Empty<string>();
            KeySpecs = keySpecs ?? Array.Empty<RespKeySpec>();
            Subcommands = subcommands ?? Array.Empty<RespCommandSpec>();
            Info = info ?? throw new ArgumentNullException(nameof(info));
            Docs = docs;
            DataTypeSpec = dataTypeSpec;
            FromRedis = fromRedis;
            Module = module;
            CommandFlags = dataTypeSpec != null ? dataTypeSpec.Flags : MapFlags(Flags);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether the command carries a flag.
        /// </summary>
        /// <param name="flag">Flag.</param>
        /// <returns>True when present.</returns>
        public bool HasFlag(string flag)
        {
            foreach (string f in Flags)
            {
                if (String.Equals(f, flag, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>
        /// Whether an argument count (including the name, and for a subcommand including the parent) satisfies
        /// the arity.
        /// </summary>
        /// <param name="count">Argument count.</param>
        /// <returns>True when acceptable.</returns>
        public bool AcceptsArgumentCount(int count)
        {
            return Arity > 0 ? count == Arity : count >= -Arity;
        }

        /// <summary>
        /// Find an implemented subcommand by its short name (<c>info</c> for <c>client|info</c>), ignoring case.
        /// </summary>
        /// <param name="shortName">Subcommand name.</param>
        /// <returns>The subcommand, or null.</returns>
        public RespCommandSpec? FindSubcommand(string shortName)
        {
            string full = Name + "|" + shortName;
            foreach (RespCommandSpec sub in Subcommands)
            {
                if (String.Equals(sub.Name, full, StringComparison.OrdinalIgnoreCase)) return sub;
            }
            return null;
        }

        /// <inheritdoc/>
        public override string ToString()
        {
            return Name;
        }

        #endregion

        #region Private-Methods

        private static DataTypeCommandFlagsEnum MapFlags(IReadOnlyList<string> flags)
        {
            DataTypeCommandFlagsEnum mapped = DataTypeCommandFlagsEnum.None;
            foreach (string f in flags)
            {
                if (String.Equals(f, "write", StringComparison.OrdinalIgnoreCase)) mapped |= DataTypeCommandFlagsEnum.Write;
                else if (String.Equals(f, "readonly", StringComparison.OrdinalIgnoreCase)) mapped |= DataTypeCommandFlagsEnum.ReadOnly;
                else if (String.Equals(f, "denyoom", StringComparison.OrdinalIgnoreCase)) mapped |= DataTypeCommandFlagsEnum.DenyOom;
                else if (String.Equals(f, "blocking", StringComparison.OrdinalIgnoreCase)) mapped |= DataTypeCommandFlagsEnum.Blocking;
                else if (String.Equals(f, "fast", StringComparison.OrdinalIgnoreCase)) mapped |= DataTypeCommandFlagsEnum.Fast;
                else if (String.Equals(f, "movablekeys", StringComparison.OrdinalIgnoreCase)) mapped |= DataTypeCommandFlagsEnum.MovableKeys;
            }
            return mapped;
        }

        #endregion
    }
}
