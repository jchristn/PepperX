namespace PepperX.Warden.Server.DataPlane.Resp
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Security.Cryptography;
    using System.Text;
    using PepperX.Warden.Core.Security;

    /// <summary>
    /// Who sent a script or function command, and what the audit record says about it. Holds the script's SHA1 or the
    /// library's name and the size, never the arguments of a call. Immutable.
    /// </summary>
    public sealed class RespScriptRecord
    {
        /// <summary>
        /// The caller when the command arrived, with the command's scope. Never null.
        /// </summary>
        public RequestContext Context { get; }

        /// <summary>
        /// What the command did, under 256 characters, or null for a script whose refused commands are asked for.
        /// </summary>
        public string? Description { get; }

        /// <summary>
        /// Source of the library, or null when it is not to be stored.
        /// </summary>
        public string? Source { get; }

        private const int _MaxName = 64;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="context">Caller.</param>
        /// <param name="description">Description, or null.</param>
        /// <param name="source">Library source to store, or null.</param>
        /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
        public RespScriptRecord(RequestContext context, string? description, string? source)
        {
            Context = context ?? throw new ArgumentNullException(nameof(context));
            Description = description;
            Source = source;
        }

        /// <summary>
        /// Describe a <c>SCRIPT</c> or <c>FUNCTION</c> command that changes or stops something.
        /// </summary>
        /// <param name="args">Command and arguments.</param>
        /// <returns>The description, or null for a command that is not recorded (<c>SCRIPT EXISTS</c>,
        /// <c>FUNCTION LIST</c>).</returns>
        /// <exception cref="ArgumentNullException"><paramref name="args"/> is null.</exception>
        public static string? Describe(IReadOnlyList<byte[]> args)
        {
            ArgumentNullException.ThrowIfNull(args);
            if (args.Count < 2) return null;
            byte[] sub = args[1];
            if (RespAscii.Is(args[0], "script"))
            {
                if (RespAscii.Is(sub, "load") && args.Count > 2) return "script " + Sha1(args[2]) + " loaded, " + Size(args[2]);
                if (RespAscii.Is(sub, "flush")) return "every script of the tenant removed";
                if (RespAscii.Is(sub, "kill")) return "running script stopped";
                return null;
            }

            if (RespAscii.Is(sub, "load") && args.Count > 2)
            {
                byte[] code = args[args.Count - 1];
                return "library " + LibraryName(code) + (args.Count > 3 ? " loaded or replaced, " : " loaded, ") + Size(code);
            }

            if (RespAscii.Is(sub, "delete") && args.Count > 2) return "library " + Name(args[2]) + " deleted";
            if (RespAscii.Is(sub, "restore") && args.Count > 2) return "libraries restored from a dump, " + Size(args[2]);
            if (RespAscii.Is(sub, "flush")) return "every library of the tenant removed";
            if (RespAscii.Is(sub, "kill")) return "running function stopped";
            return null;
        }

        /// <summary>
        /// The source a <c>FUNCTION LOAD</c> carries.
        /// </summary>
        /// <param name="args">Command and arguments.</param>
        /// <returns>The source, or null for any other command.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="args"/> is null.</exception>
        public static string? SourceOf(IReadOnlyList<byte[]> args)
        {
            ArgumentNullException.ThrowIfNull(args);
            if (args.Count < 3 || !RespAscii.Is(args[0], "function") || !RespAscii.Is(args[1], "load")) return null;

            // A zero byte is not valid in a text column of every database.
            return RespAscii.Text(args[args.Count - 1]).Replace('\0', ' ');
        }

        private static string LibraryName(byte[] code)
        {
            string text = Encoding.UTF8.GetString(code, 0, Math.Min(code.Length, 512));
            int end = text.IndexOf('\n', StringComparison.Ordinal);
            string first = end < 0 ? text : text.Substring(0, end);
            foreach (string part in first.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (part.StartsWith("name=", StringComparison.OrdinalIgnoreCase)) return Name(Encoding.UTF8.GetBytes(part.Substring(5)));
            }

            return "without a name";
        }

        private static string Name(byte[] name)
        {
            return RespAscii.Printable(name, _MaxName);
        }

        private static string Size(byte[] value)
        {
            return value.Length.ToString(CultureInfo.InvariantCulture) + " bytes";
        }

        private static string Sha1(byte[] value)
        {
            // The name Redis gives a script, not a security measure.
            return Convert.ToHexString(SHA1.HashData(value)).ToLowerInvariant();
        }
    }
}
