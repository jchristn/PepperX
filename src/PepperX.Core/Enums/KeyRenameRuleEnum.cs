namespace PepperX.Core.Enums
{
    /// <summary>
    /// Why the 0.7.0 migration renamed a key (archive/FILE_PROTOCOLS_PLAN.md F20). The rule reported is the first that applied.
    /// </summary>
    public enum KeyRenameRuleEnum
    {
        /// <summary>
        /// An empty part between two slashes became '_'.
        /// </summary>
        EmptySegment,

        /// <summary>
        /// A leading '/' became '_/'.
        /// </summary>
        LeadingSlash,

        /// <summary>
        /// A '.' or '..' part became '%2E' or '%2E%2E'.
        /// </summary>
        DotSegment,

        /// <summary>
        /// A NUL byte became '%00'.
        /// </summary>
        NulByte,

        /// <summary>
        /// A part over 255 bytes was cut and given a hash of the whole part.
        /// </summary>
        LongComponent,

        /// <summary>
        /// A key that other keys use as a folder became 'name.file'.
        /// </summary>
        FileDirectoryClash,

        /// <summary>
        /// The renamed key already existed, so '~' and the first 8 hex digits of the old key's SHA-256 went before the
        /// extension.
        /// </summary>
        TargetTaken
    }
}
