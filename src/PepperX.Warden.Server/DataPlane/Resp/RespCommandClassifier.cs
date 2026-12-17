namespace PepperX.Warden.Server.DataPlane.Resp
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Resp;
    using PepperX.Warden.Core.Security;

    /// <summary>
    /// Classifies RESP commands straight from their wire bytes through <see cref="OperationScopeMap.ClassifyResp"/>
    /// (P3, W5.6), with a process-wide cache so the hot path allocates nothing (W12.8): the lowercase name, or
    /// <c>name|subcommand</c> for commands with subcommands, is looked up as a span. Each distinct classification is one
    /// shared <see cref="OperationScope"/> instance, so callers can key their own caches by reference. Unknown names
    /// are cached only while the cache is small, so garbage cannot grow it without bound. Thread-safe.
    /// </summary>
    public static class RespCommandClassifier
    {
        /// <summary>
        /// Longest command or subcommand name classified; longer names are <see cref="OperationScopeMap.Unmapped"/>.
        /// </summary>
        public const int MaxNameLength = 64;

        private const int _UnmappedCacheLimit = 4096;
        private static readonly ConcurrentDictionary<string, OperationScope> _Scopes = new ConcurrentDictionary<string, OperationScope>(StringComparer.Ordinal);
        private static readonly ConcurrentDictionary<string, OperationScope>.AlternateLookup<ReadOnlySpan<char>> _ScopeLookup = _Scopes.GetAlternateLookup<ReadOnlySpan<char>>();
        private static readonly ConcurrentDictionary<string, bool> _HasSubcommands = new ConcurrentDictionary<string, bool>(StringComparer.Ordinal);
        private static readonly ConcurrentDictionary<string, bool>.AlternateLookup<ReadOnlySpan<char>> _SubLookup = _HasSubcommands.GetAlternateLookup<ReadOnlySpan<char>>();

        /// <summary>
        /// Classify a command.
        /// </summary>
        /// <param name="name">Command name bytes, any case.</param>
        /// <param name="subcommand">The second argument, or empty. Used only by commands with subcommands.</param>
        /// <returns>The scope. Never null.</returns>
        public static OperationScope Classify(ReadOnlySpan<byte> name, ReadOnlySpan<byte> subcommand)
        {
            if (name.Length == 0 || name.Length > MaxNameLength) return OperationScopeMap.Unmapped;
            Span<char> key = stackalloc char[MaxNameLength * 2 + 1];
            if (!Lower(name, key)) return OperationScopeMap.Unmapped;
            ReadOnlySpan<char> plain = key.Slice(0, name.Length);
            int length = name.Length;
            if (HasSubcommands(plain) && subcommand.Length > 0 && subcommand.Length <= MaxNameLength)
            {
                key[name.Length] = '|';
                if (!Lower(subcommand, key.Slice(name.Length + 1))) return OperationScopeMap.Unmapped;
                length = name.Length + 1 + subcommand.Length;
            }

            ReadOnlySpan<char> lookup = key.Slice(0, length);
            OperationScope? cached;
            if (_ScopeLookup.TryGetValue(lookup, out cached)) return cached;

            string full = new string(lookup);
            string? sub = null;
            string command = full;
            int bar = length > name.Length ? name.Length : -1;
            if (bar > 0)
            {
                command = full.Substring(0, bar);
                sub = full.Substring(bar + 1);
            }

            OperationScope scope = OperationScopeMap.ClassifyResp(command, sub);
            if (!scope.IsMapped && _Scopes.Count >= _UnmappedCacheLimit) return scope;
            return _Scopes.GetOrAdd(full, scope);
        }

        /// <summary>
        /// Classify a parsed command.
        /// </summary>
        /// <param name="args">Command and arguments.</param>
        /// <returns>The scope. Never null.</returns>
        public static OperationScope Classify(IReadOnlyList<byte[]> args)
        {
            if (args == null || args.Count == 0) return OperationScopeMap.Unmapped;
            return Classify(args[0], args.Count > 1 ? args[1] : ReadOnlySpan<byte>.Empty);
        }

        /// <summary>
        /// Whether a command is <c>EVAL</c>, <c>EVALSHA</c>, <c>FCALL</c>, one of their read-only forms, <c>SCRIPT</c>, or
        /// <c>FUNCTION</c>.
        /// </summary>
        /// <param name="name">Command name bytes, any case.</param>
        /// <returns>True when it is.</returns>
        public static bool IsScript(ReadOnlySpan<byte> name)
        {
            if (name.Length < 4 || name.Length > 10) return false;
            int first = name[0] | 0x20;
            if (first == 'e') return RespAscii.Is(name, "evalsha") || RespAscii.Is(name, "eval") || RespAscii.Is(name, "evalsha_ro") || RespAscii.Is(name, "eval_ro");
            if (first == 'f') return RespAscii.Is(name, "fcall") || RespAscii.Is(name, "fcall_ro") || RespAscii.Is(name, "function");
            return first == 's' && RespAscii.Is(name, "script");
        }

        /// <summary>
        /// Classify a script or function command for a connection on which scripting is enabled
        /// (<see cref="OperationScopeMap.ClassifyScript"/>).
        /// </summary>
        /// <param name="args">Command and arguments.</param>
        /// <returns>The scope; <see cref="OperationScopeMap.Unmapped"/> for any other command. Never null.</returns>
        public static OperationScope ClassifyScript(IReadOnlyList<byte[]> args)
        {
            if (args == null || args.Count == 0 || !IsScript(args[0])) return OperationScopeMap.Unmapped;
            return OperationScopeMap.ClassifyScript(RespAscii.Text(args[0]), args.Count > 1 && args[1].Length <= MaxNameLength ? RespAscii.Text(args[1]) : null);
        }

        private static bool HasSubcommands(ReadOnlySpan<char> name)
        {
            bool known;
            if (_SubLookup.TryGetValue(name, out known)) return known;
            string text = new string(name);
            bool has = false;
            RespCommandSpec? spec;
            bool inCatalog = DataTypeCommandCatalog.TryGet(text, out spec) && spec != null;
            if (inCatalog && spec!.Subcommands.Count > 0) has = true;
            string prefix = text + "|";
            foreach (string key in OperationScopeMap.RespServerCommands.Keys)
            {
                if (key.StartsWith(prefix, StringComparison.Ordinal))
                {
                    has = true;
                    break;
                }
            }

            if (inCatalog || has || _HasSubcommands.Count < _UnmappedCacheLimit) _HasSubcommands.TryAdd(text, has);
            return has;
        }

        private static bool Lower(ReadOnlySpan<byte> bytes, Span<char> destination)
        {
            for (int i = 0; i < bytes.Length; i++)
            {
                int b = bytes[i];
                if (b > 126 || b < 33) return false;
                if (b >= 'A' && b <= 'Z') b += 32;
                destination[i] = (char)b;
            }

            return true;
        }
    }
}
