namespace PepperX.Core.Scripting.Cache
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The scripts of one scope, guarded by the lock of the <see cref="ScriptCache"/>.
    /// </summary>
    internal sealed class ScriptCacheScope
    {
        #region Internal-Members

        /// <summary>Scripts by SHA-1. Each is in <see cref="Unused"/> too when the cache may drop it.</summary>
        internal Dictionary<string, LinkedListNode<CachedScript>> Scripts { get; } = new Dictionary<string, LinkedListNode<CachedScript>>(StringComparer.Ordinal);

        /// <summary>Scripts that may be dropped, the one unused for longest first.</summary>
        internal LinkedList<CachedScript> Unused { get; } = new LinkedList<CachedScript>();

        /// <summary>Memory of all scripts, in bytes.</summary>
        internal long Bytes { get; set; } = 0;

        /// <summary>Memory of the scripts that stay until a flush, in bytes.</summary>
        internal long KeptBytes { get; set; } = 0;

        #endregion
    }
}
