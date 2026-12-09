namespace PepperX.Server.Api.Resp
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Metadata of a PepperX command that Redis does not ship (<c>PEPPERX.SELECT</c>): arity, flags, ACL
    /// categories, and the text <c>COMMAND DOCS</c> reports. The command table builds the command's
    /// <c>COMMAND INFO</c> and <c>COMMAND DOCS</c> entries from it. Immutable.
    /// </summary>
    public sealed class RespExtensionCommand
    {
        #region Public-Members

        /// <summary>
        /// Lower-case name (<c>pepperx.select</c>).
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// Redis arity (positive: exact count including the name; negative: at least the absolute value).
        /// </summary>
        public int Arity { get; }

        /// <summary>
        /// Command flags (<c>fast</c>, <c>loading</c>, <c>stale</c>, ...). Never null.
        /// </summary>
        public IReadOnlyList<string> Flags { get; }

        /// <summary>
        /// ACL categories (<c>@fast</c>, <c>@connection</c>, ...). Never null.
        /// </summary>
        public IReadOnlyList<string> AclCategories { get; }

        /// <summary>
        /// One-line summary for <c>COMMAND DOCS</c>.
        /// </summary>
        public string Summary { get; }

        /// <summary>
        /// Command group for <c>COMMAND DOCS</c> (<c>connection</c>, <c>server</c>, ...).
        /// </summary>
        public string Group { get; }

        /// <summary>
        /// Time complexity for <c>COMMAND DOCS</c>.
        /// </summary>
        public string Complexity { get; }

        /// <summary>
        /// Argument names, in order, each a string argument in <c>COMMAND DOCS</c>. Never null.
        /// </summary>
        public IReadOnlyList<string> Arguments { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="name">Lower-case name.</param>
        /// <param name="arity">Arity.</param>
        /// <param name="flags">Flags, or null for none.</param>
        /// <param name="aclCategories">ACL categories, or null for none.</param>
        /// <param name="summary">Summary.</param>
        /// <param name="group">Group.</param>
        /// <param name="complexity">Complexity.</param>
        /// <param name="arguments">Argument names, or null for none.</param>
        /// <exception cref="ArgumentNullException"><paramref name="name"/> is null or empty.</exception>
        public RespExtensionCommand(string name, int arity, IReadOnlyList<string>? flags, IReadOnlyList<string>? aclCategories, string summary, string group, string complexity, IReadOnlyList<string>? arguments)
        {
            if (String.IsNullOrEmpty(name)) throw new ArgumentNullException(nameof(name));
            Name = name.ToLowerInvariant();
            Arity = arity;
            Flags = flags ?? Array.Empty<string>();
            AclCategories = aclCategories ?? Array.Empty<string>();
            Summary = summary ?? String.Empty;
            Group = group ?? String.Empty;
            Complexity = complexity ?? String.Empty;
            Arguments = arguments ?? Array.Empty<string>();
        }

        #endregion
    }
}
