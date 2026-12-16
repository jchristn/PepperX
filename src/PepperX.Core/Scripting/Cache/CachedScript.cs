namespace PepperX.Core.Scripting.Cache
{
    using System;
    using PepperX.Core.Scripting.Host;

    /// <summary>
    /// A compiled script in a <see cref="ScriptCache"/>. The cache's lock guards the members that change.
    /// </summary>
    internal sealed class CachedScript
    {
        #region Internal-Members

        /// <summary>The script.</summary>
        internal ScriptDefinition Definition { get; }

        /// <summary>Memory that the cache counts for it, in bytes.</summary>
        internal long Bytes { get; }

        /// <summary>Whether it came from <c>SCRIPT LOAD</c>.</summary>
        internal bool Loaded { get; set; }

        /// <summary>When the shared store last knew that this script is in use, as a <see cref="System.Diagnostics.Stopwatch"/> timestamp.</summary>
        internal long StoredTimestamp { get; set; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="definition">Script.</param>
        /// <param name="loaded">Whether it came from <c>SCRIPT LOAD</c>.</param>
        /// <param name="timestamp">Now, as a <see cref="System.Diagnostics.Stopwatch"/> timestamp.</param>
        internal CachedScript(ScriptDefinition definition, bool loaded, long timestamp)
        {
            Definition = definition ?? throw new ArgumentNullException(nameof(definition));
            // The entry itself, its dictionary and list nodes, and the SHA.
            Bytes = definition.Code.Size + 512;
            Loaded = loaded;
            StoredTimestamp = timestamp;
        }

        #endregion
    }
}
