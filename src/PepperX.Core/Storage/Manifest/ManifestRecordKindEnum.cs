namespace PepperX.Core.Storage.Manifest
{
    /// <summary>
    /// What a manifest record says. Persisted by name.
    /// </summary>
    public enum ManifestRecordKindEnum
    {
        /// <summary>
        /// The whole state of one object version: key, attributes, content form, inline bytes or piece list.
        /// </summary>
        Object,

        /// <summary>
        /// The object's current version stopped being current: it was deleted (<see cref="ManifestRecord.Deleted"/>), or a
        /// version its extent header describes replaced it.
        /// </summary>
        Release,

        /// <summary>
        /// A version row was destroyed; a rebuild must not bring it back.
        /// </summary>
        Purge
    }
}
