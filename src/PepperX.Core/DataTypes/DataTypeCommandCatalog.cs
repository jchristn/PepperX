namespace PepperX.Core.DataTypes
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Resp;
    using PepperX.Core.Scripting;

    /// <summary>
    /// Every command PepperX accepts over RESP, with its metadata, available without PepperX.Server: the data-type
    /// commands (<see cref="DataTypeCommandParser.Specs"/>) and the connection and server commands
    /// (<see cref="RespServerCommandNames.All"/>), each with its arity, flags, ACL categories, key specs, and
    /// implemented subcommands from the pinned Redis's <c>COMMAND INFO</c>. It lists the same commands as the RESP
    /// command table a PepperX node builds, so a proxy (Warden) can classify any command from it alone: read-only
    /// or write (<see cref="RespCommandSpec.CommandFlags"/>, <see cref="RespCommandSpec.IsReadOnly"/>,
    /// <see cref="RespCommandSpec.IsWrite"/>), container-wide (<see cref="DataTypeCommandFlagsEnum.ContainerWide"/>),
    /// key positions (<see cref="RespCommandSpec.KeySpecs"/> and <see cref="RespKeySpec.TryFindKeys"/>), and
    /// whether the node answers it in the RESP layer (<see cref="RespCommandSpec.IsServerCommand"/>).
    /// <para>
    /// The catalog is built on first use and shared. Lookups ignore case and do not allocate (the byte overloads
    /// do not allocate for ASCII names of up to 64 bytes). A PepperX node builds its own table from the same
    /// sources, so per-node state such as analytics operation ids is never written to the catalog's entries.
    /// </para>
    /// Thread safety: safe for concurrent use; the entries are immutable.
    /// </summary>
    public static class DataTypeCommandCatalog
    {
        #region Public-Members

        /// <summary>
        /// Every top-level command, in the order <c>COMMAND</c> lists them. Never null.
        /// </summary>
        public static IReadOnlyList<RespCommandSpec> All => _Table.Value.Commands;

        /// <summary>
        /// Every top-level command followed by its implemented subcommands (<c>client|info</c>), as
        /// <c>COMMAND LIST</c> names them. Never null.
        /// </summary>
        public static IReadOnlyList<RespCommandSpec> AllWithSubcommands => _AllWithSubcommands.Value;

        /// <summary>
        /// The underlying table (the same type a PepperX node uses). Never null.
        /// </summary>
        public static RespCommandTable Table => _Table.Value;

        #endregion

        #region Private-Members

        private static readonly Lazy<RespCommandTable> _Table = new Lazy<RespCommandTable>(() => new RespCommandTable(RespServerCommandNames.All, Specs(), null, RespServerCommandNames.Extensions));
        private static readonly Lazy<IReadOnlyList<RespCommandSpec>> _AllWithSubcommands = new Lazy<IReadOnlyList<RespCommandSpec>>(() => _Table.Value.AllWithSubcommands());

        #endregion

        #region Public-Methods

        /// <summary>
        /// Find a command or a subcommand (<c>client|info</c>, <c>xgroup|create</c>), ignoring case.
        /// </summary>
        /// <param name="name">Name. Null or empty finds nothing.</param>
        /// <param name="spec">The command's metadata, or null when PepperX does not accept it.</param>
        /// <returns>True when found.</returns>
        public static bool TryGet(string name, out RespCommandSpec? spec)
        {
            spec = String.IsNullOrEmpty(name) ? null : _Table.Value.Find(name);
            return spec != null;
        }

        /// <summary>
        /// Find a command or a subcommand by its name's bytes (as a RESP request carries it), ignoring case.
        /// </summary>
        /// <param name="name">Name bytes.</param>
        /// <param name="spec">The command's metadata, or null when PepperX does not accept it.</param>
        /// <returns>True when found.</returns>
        public static bool TryGet(ReadOnlySpan<byte> name, out RespCommandSpec? spec)
        {
            spec = _Table.Value.Find(name);
            return spec != null;
        }

        /// <summary>
        /// Find the data-type table entry of a command or subcommand, ignoring case. Connection and server
        /// commands (<c>PING</c>, <c>CLIENT</c>, <c>MULTI</c>, ...) have none; use
        /// <see cref="TryGet(string, out RespCommandSpec?)"/> for every command.
        /// </summary>
        /// <param name="name">Name. Null or empty finds nothing.</param>
        /// <param name="spec">The data-type command, or null when the name is not a data-type command.</param>
        /// <returns>True when found.</returns>
        public static bool TryGet(string name, out DataTypeCommandSpec? spec)
        {
            spec = null;
            if (!TryGet(name, out RespCommandSpec? entry)) return false;
            spec = entry!.DataTypeSpec;
            return spec != null;
        }

        /// <summary>
        /// Resolve the spec a request runs under: the top-level command, or its subcommand when the command has
        /// subcommands and the second argument names an implemented one (<c>CLIENT INFO</c> resolves to
        /// <c>client|info</c>). Arity is not checked.
        /// </summary>
        /// <param name="command">Command name bytes.</param>
        /// <param name="subcommand">Second argument bytes, or empty when the request has one argument.</param>
        /// <param name="spec">The command or subcommand, or null when PepperX does not accept the command.</param>
        /// <returns>True when the command is found.</returns>
        public static bool TryResolve(ReadOnlySpan<byte> command, ReadOnlySpan<byte> subcommand, out RespCommandSpec? spec)
        {
            spec = _Table.Value.Find(command);
            if (spec == null) return false;
            if (spec.Subcommands.Count == 0 || subcommand.Length == 0) return true;
            IReadOnlyList<RespCommandSpec> subs = spec.Subcommands;
            for (int s = 0; s < subs.Count; s++)
            {
                string full = subs[s].Name;
                int bar = full.IndexOf('|');
                if (bar < 0 || full.Length - bar - 1 != subcommand.Length) continue;
                bool match = true;
                for (int i = 0; i < subcommand.Length; i++)
                {
                    if (LowerAscii(subcommand[i]) != LowerAscii(full[bar + 1 + i]))
                    {
                        match = false;
                        break;
                    }
                }
                if (match)
                {
                    spec = subs[s];
                    return true;
                }
            }
            return true;
        }

        #endregion

        #region Private-Methods

        private static List<DataTypeCommandSpec> Specs()
        {
            List<DataTypeCommandSpec> specs = new List<DataTypeCommandSpec>(DataTypeCommandParser.Specs);
            specs.AddRange(ScriptCommandParser.Specs);
            return specs;
        }

        private static int LowerAscii(int c)
        {
            return c >= 'A' && c <= 'Z' ? c + 32 : c;
        }

        #endregion
    }
}
