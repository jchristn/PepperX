namespace PepperX.Server.Api
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json;
    using PepperX.Core.Scripting.Host;

    /// <summary>
    /// A command that the rules of a request refused to its scripts (<c>ScriptContext</c>): an element of the response header
    /// <see cref="Header"/> on REST, and of <c>ScriptDenials</c> on WebSockets.
    /// </summary>
    public sealed class ScriptDenialEntry
    {
        #region Public-Members

        /// <summary>
        /// Response header with a JSON array of entries. Present, if only as <c>[]</c>, whenever the node accepted the rules of a
        /// request, so that the proxy that sent them can tell.
        /// </summary>
        public const string Header = "x-pepperx-script-denials";

        /// <summary>
        /// Command name in lower case.
        /// </summary>
        public string Command { get; set; } = String.Empty;

        /// <summary>
        /// SHA-1 of the script, or the name of the function, cut to 64 characters.
        /// </summary>
        public string Script { get; set; } = String.Empty;

        /// <summary>
        /// How often the script tried.
        /// </summary>
        public long Count { get; set; } = 0;

        #endregion

        #region Private-Members

        // At most ScriptDenials.Max entries of this length fit in a header.
        private const int _MaxNameLength = 64;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty entry.
        /// </summary>
        public ScriptDenialEntry()
        {
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Take the refusals so far.
        /// </summary>
        /// <param name="denials">Refusals, or null.</param>
        /// <returns>Entries, or null for null.</returns>
        internal static List<ScriptDenialEntry>? Take(ScriptDenials? denials)
        {
            if (denials == null) return null;
            List<ScriptDenialEntry> entries = new List<ScriptDenialEntry>();
            foreach (ScriptDenial denial in denials.Take()) entries.Add(new ScriptDenialEntry { Command = Cut(denial.Command), Script = Cut(denial.Script), Count = denial.Count });
            return entries;
        }

        /// <summary>
        /// Take the refusals so far as the value of <see cref="Header"/>.
        /// </summary>
        /// <param name="denials">Refusals.</param>
        /// <returns>A JSON array in ASCII.</returns>
        internal static string TakeJson(ScriptDenials denials)
        {
            ArgumentNullException.ThrowIfNull(denials);
            return JsonSerializer.Serialize(Take(denials));
        }

        #endregion

        #region Private-Methods

        private static string Cut(string name)
        {
            return name.Length <= _MaxNameLength ? name : name.Substring(0, _MaxNameLength);
        }

        #endregion
    }
}
