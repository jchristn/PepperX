namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// The probabilistic commands (<c>BF.*</c>, <c>CF.*</c>, <c>CMS.*</c>, <c>TOPK.*</c>, <c>TDIGEST.*</c>). Their
    /// specs are part of the central <see cref="DataTypeCommandParser"/> table (M11B-03); this entry point parses
    /// only these families, checking arity as <see cref="DataTypeCommandParser"/> does (Redis's generic error with
    /// the lowercase name), then running the family parser.
    /// </summary>
    public static class ProbabilisticCommandParser
    {
        #region Public-Members

        /// <summary>
        /// Every probabilistic command table entry, by family.
        /// </summary>
        public static IReadOnlyList<DataTypeCommandSpec> Specs => _Specs;

        #endregion

        #region Private-Members

        private static readonly List<DataTypeCommandSpec> _Specs = Build();
        private static readonly Dictionary<string, DataTypeCommandSpec> _ByName = Index(_Specs);

        #endregion

        #region Public-Methods

        /// <summary>
        /// Find a command's entry (case-insensitive).
        /// </summary>
        /// <param name="name">Command name.</param>
        /// <param name="spec">Entry.</param>
        /// <returns>True when found.</returns>
        public static bool TryGetSpec(string name, out DataTypeCommandSpec? spec)
        {
            spec = null;
            if (name == null) return false;
            DataTypeCommandSpec? found;
            if (!_ByName.TryGetValue(name.ToUpperInvariant(), out found)) return false;
            spec = found;
            return true;
        }

        /// <summary>
        /// Parse a probabilistic command.
        /// </summary>
        /// <param name="args">Arguments, index 0 being the command name.</param>
        /// <returns>The command.</returns>
        /// <exception cref="CommandException">Unknown command, wrong arity, or invalid arguments.</exception>
        public static DataTypeCommand Parse(CommandArguments args)
        {
            if (args == null) throw new ArgumentNullException(nameof(args));
            if (args.Count == 0) throw new ArgumentException("A command needs a name.", nameof(args));
            DataTypeCommandSpec? spec;
            if (!TryGetSpec(args.Text(0), out spec) || spec == null)
            {
                List<string> rest = new List<string>();
                for (int i = 1; i < args.Count; i++) rest.Add(args.Text(i));
                throw new CommandException(RedisErrors.UnknownCommand(args.Text(0), rest));
            }
            if (!spec.AcceptsArgumentCount(args.Count)) throw new CommandException(RedisErrors.WrongArgumentCount(spec.Name));
            return spec.Parse(args);
        }

        /// <summary>
        /// Parse a command given as raw arguments.
        /// </summary>
        /// <param name="args">Arguments.</param>
        /// <param name="keyEncoding">Key encoding, or null for UTF-8.</param>
        /// <returns>The command.</returns>
        public static DataTypeCommand Parse(IReadOnlyList<ReadOnlyMemory<byte>> args, Encoding? keyEncoding = null)
        {
            return Parse(new CommandArguments(args, keyEncoding));
        }

        /// <summary>
        /// Parse a command given as text arguments (UTF-8).
        /// </summary>
        /// <param name="args">Arguments.</param>
        /// <returns>The command.</returns>
        public static DataTypeCommand Parse(params string[] args)
        {
            return Parse(CommandArguments.FromStrings(args));
        }

        /// <summary>
        /// The Redis <c>TYPE</c> reply for a probabilistic value type (the module type names).
        /// </summary>
        /// <param name="type">Value type.</param>
        /// <returns>Type name, or null for other types.</returns>
        public static string? TypeName(ValueTypeEnum type)
        {
            switch (type)
            {
                case ValueTypeEnum.BloomFilter: return "MBbloom--";
                case ValueTypeEnum.CuckooFilter: return "MBbloomCF";
                case ValueTypeEnum.CountMinSketch: return "CMSk-TYPE";
                case ValueTypeEnum.TopK: return "TopK-TYPE";
                case ValueTypeEnum.TDigest: return "TDIS-TYPE";
                default: return null;
            }
        }

        #endregion

        #region Private-Methods

        private static List<DataTypeCommandSpec> Build()
        {
            List<DataTypeCommandSpec> all = new List<DataTypeCommandSpec>();
            all.AddRange(BloomCommandParser.Specs);
            all.AddRange(CuckooCommandParser.Specs);
            all.AddRange(CountMinCommandParser.Specs);
            all.AddRange(TopKCommandParser.Specs);
            all.AddRange(TDigestCommandParser.Specs);
            return all;
        }

        private static Dictionary<string, DataTypeCommandSpec> Index(List<DataTypeCommandSpec> specs)
        {
            Dictionary<string, DataTypeCommandSpec> map = new Dictionary<string, DataTypeCommandSpec>(StringComparer.Ordinal);
            foreach (DataTypeCommandSpec s in specs) map[s.Name] = s;
            return map;
        }

        #endregion
    }
}
