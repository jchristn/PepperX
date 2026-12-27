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
        Purge,

        /// <summary>
        /// The object took another key in its container (archive/FILE_PROTOCOLS_PLAN.md FP3.12: a rename, a move, a RENAME command, or a
        /// rename job rewriting the stored key of a name under a moved folder). <see cref="ManifestRecord.KeyBase64"/> is the new
        /// key; a rebuild gives the object that key unless a later record of the object names one.
        /// </summary>
        Rename,

        /// <summary>
        /// Every name of an object that has, or had, more than one (hard links, archive/FILE_PROTOCOLS_PLAN.md FP4.10), in
        /// <see cref="ManifestRecord.NamesBase64"/>. The last record of an object wins: a rebuild gives the object exactly those
        /// names. Manifests written before 0.7.0 have none, and a rebuild from them restores one name.
        /// </summary>
        Links
    }
}
