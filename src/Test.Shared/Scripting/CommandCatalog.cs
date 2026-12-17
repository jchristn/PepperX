namespace Test.Shared.Scripting
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Text;
    using System.Threading.Tasks;
    using Test.Shared;

    /// <summary>
    /// The commands a server lists in <c>COMMAND</c>, with their flags and arity. Subcommands are named as in Redis:
    /// <c>config|get</c>. Names are in lowercase.
    /// </summary>
    internal sealed class CommandCatalog
    {
        #region Internal-Members

        /// <summary>
        /// Commands that are not containers of subcommands, and subcommands, in alphabetical order.
        /// </summary>
        internal IReadOnlyList<string> Names { get; }

        #endregion

        #region Private-Members

        private readonly Dictionary<string, int> _Arities = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly HashSet<string> _Refused = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> _Blocking = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> _Containers = new HashSet<string>(StringComparer.Ordinal);

        #endregion

        #region Constructors-and-Factories

        private CommandCatalog(RespWireNode commands)
        {
            foreach (RespWireNode command in commands.Children)
            {
                Add(command);
                if (command.Children.Count < 10 || command.Children[9].Children.Count == 0) continue;
                _Containers.Add(command.Children[0].Text.ToLowerInvariant());
                foreach (RespWireNode subcommand in command.Children[9].Children) Add(subcommand);
            }
            Names = _Arities.Keys.Where(n => !_Containers.Contains(n)).OrderBy(n => n, StringComparer.Ordinal).ToList();
        }

        /// <summary>
        /// Read a server's catalog.
        /// </summary>
        /// <param name="client">Connection.</param>
        /// <returns>Catalog.</returns>
        internal static async Task<CommandCatalog> ReadAsync(RawResp client)
        {
            ArgumentNullException.ThrowIfNull(client);
            return new CommandCatalog(RespWireNode.Parse(await client.CommandAsync("COMMAND").ConfigureAwait(false)));
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The catalog's name for a command line, or null when the catalog does not have it.
        /// </summary>
        /// <param name="args">Command and arguments.</param>
        /// <returns>Name.</returns>
        internal string? NameOf(IReadOnlyList<byte[]> args)
        {
            ArgumentNullException.ThrowIfNull(args);
            string name = Encoding.Latin1.GetString(args[0]).ToLowerInvariant();
            if (_Containers.Contains(name))
            {
                if (args.Count < 2) return null;
                name += "|" + Encoding.Latin1.GetString(args[1]).ToLowerInvariant();
            }
            return _Arities.ContainsKey(name) ? name : null;
        }

        /// <summary>
        /// Whether the catalog has a name.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <returns>True when it has.</returns>
        internal bool Contains(string name)
        {
            return _Arities.ContainsKey(name);
        }

        /// <summary>
        /// Whether a command has the flag <c>noscript</c>.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <returns>True when scripts may not call it.</returns>
        internal bool IsRefused(string name)
        {
            return _Refused.Contains(name);
        }

        /// <summary>
        /// Whether a command can wait for data.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <returns>True when it has the flag <c>blocking</c>.</returns>
        internal bool IsBlocking(string name)
        {
            return _Blocking.Contains(name);
        }

        /// <summary>
        /// A command line with a given number of arguments, all of them <c>x</c>.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <param name="count">Length, the command's name included.</param>
        /// <returns>Command and arguments.</returns>
        internal string[] Line(string name, int count)
        {
            List<string> line = new List<string>(name.Split('|'));
            while (line.Count < count) line.Add("x");
            return line.ToArray();
        }

        /// <summary>
        /// The arity, negative when more arguments are allowed.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <returns>Arity, with the command's name counted.</returns>
        internal int Arity(string name)
        {
            return _Arities[name];
        }

        #endregion

        #region Private-Methods

        private void Add(RespWireNode command)
        {
            string name = command.Children[0].Text.ToLowerInvariant();
            _Arities[name] = Int32.Parse(command.Children[1].Text, CultureInfo.InvariantCulture);
            if (command.Children[2].Children.Any(f => f.Text == "noscript")) _Refused.Add(name);
            if (command.Children[2].Children.Any(f => f.Text == "blocking")) _Blocking.Add(name);
        }

        #endregion
    }
}
