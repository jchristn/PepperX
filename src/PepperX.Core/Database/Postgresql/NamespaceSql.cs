namespace PepperX.Core.Database.Postgresql
{
    /// <summary>
    /// SQL fragments that name an object by key through the entry tree (FILE_PROTOCOLS_PLAN.md FP3.1, FP3.2). A key is never
    /// matched against <c>extents.object_key</c>, which holds the key a row was written under (OQ3): it is resolved to an object
    /// ID, and the object's rows are found by ID. Thread safe (constants only).
    /// </summary>
    internal static class NamespaceSql
    {
        #region Internal-Members

        /// <summary>
        /// The live object named by <c>@key</c> in <c>@cid</c>: a file or structured value, or a folder for a key ending in '/'.
        /// </summary>
        internal const string LiveObject = "(SELECT pepperx_resolve(@cid, @key, 0::smallint, false))";

        /// <summary>
        /// The object whose version history <c>@key</c> names in <c>@cid</c>: its live entry, else its delete-marker entry.
        /// </summary>
        /// <summary>
        /// <see cref="LiveObject"/> through the entry cache (FP3.2): <c>@coid</c> while the container's namespace generation is still
        /// <c>@cgen</c> and that object is current, else a full resolution.
        /// </summary>
        internal const string LiveObjectCached = "(SELECT COALESCE(pepperx_cached_object(@cid, @coid, @cgen), pepperx_resolve(@cid, @key, 0::smallint, false)))";

        /// <summary>
        /// The container's namespace generation, read in the statement's snapshot.
        /// </summary>
        internal const string Generation = "(SELECT g.ns_generation FROM containers g WHERE g.id = @cid)";

        internal const string HistoryObject = "(SELECT pepperx_resolve(@cid, @key, 1::smallint, false))";

        /// <summary>
        /// The object a write to <c>@key</c> in <c>@cid</c> continues, or null for a new object. Share-locks the key's folders
        /// until the transaction ends, so no folder rename moves the key between the write's statements.
        /// </summary>
        internal const string WriteObjectLocked = "(SELECT pepperx_resolve(@cid, @key, 2::smallint, true))";

        /// <summary>
        /// The object a write to <c>@key</c> in <c>@cid</c> continues, or null for a new object (no locks; the write took them
        /// with <see cref="WriteObjectLocked"/>).
        /// </summary>
        internal const string WriteObject = "(SELECT pepperx_resolve(@cid, @key, 2::smallint, false))";

        /// <summary>
        /// Predicate on <c>extents</c> (no alias): the rows of the live object <c>@key</c> names in <c>@cid</c>.
        /// </summary>
        internal const string LiveKey = "container_id = @cid AND object_id = " + LiveObject;

        /// <summary>
        /// Predicate on <c>extents</c> (no alias): the rows of the object whose history <c>@key</c> names in <c>@cid</c>.
        /// </summary>
        internal const string HistoryKey = "container_id = @cid AND object_id = " + HistoryObject;

        /// <summary>
        /// Predicate on <c>extents</c> (no alias): the rows of the object a write to <c>@key</c> in <c>@cid</c> continues.
        /// </summary>
        internal const string WriteKey = "container_id = @cid AND object_id = " + WriteObject;

        /// <summary>
        /// Predicate on <c>extents e</c>: the rows of the live object <c>@key</c> names in <c>@cid</c>.
        /// </summary>
        internal const string LiveKeyE = "e.container_id = @cid AND e.object_id = " + LiveObject;

        /// <summary>
        /// Predicate on <c>extents e</c>: the rows of the object whose history <c>@key</c> names in <c>@cid</c>.
        /// </summary>
        internal const string HistoryKeyE = "e.container_id = @cid AND e.object_id = " + HistoryObject;

        /// <summary>
        /// The object IDs of the live objects the keys <c>@keys</c> (bytea[]) name in <c>@cid</c>, as an array expression.
        /// </summary>
        internal const string LiveObjects = "ARRAY(SELECT pepperx_resolve(@cid, k, 0::smallint, false) FROM unnest(@keys::bytea[]) k)";

        /// <summary>
        /// The current key of the row's object (<c>extents</c> with no alias), or the key it was written under when it has no
        /// entry.
        /// </summary>
        internal const string CurrentKey = "COALESCE(pepperx_object_path(object_id, true), object_key)";

        /// <summary>
        /// The current key of the row's object for <c>extents e</c>.
        /// </summary>
        internal const string CurrentKeyE = "COALESCE(pepperx_object_path(e.object_id, true), e.object_key)";

        #endregion
    }
}
