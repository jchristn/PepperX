namespace PepperX.Core.Enums
{
    /// <summary>
    /// How an object version's content is stored (archive/FILE_PROTOCOLS_PLAN.md, "Unified storage model"). Persisted as its number
    /// in <c>extents.content_form</c>; new members are appended.
    /// </summary>
    public enum ContentFormEnum
    {
        /// <summary>
        /// One whole extent: the row's own file (<c>storage_location</c>), or the file it shares (<c>file_extent_id</c>).
        /// Every object written before 0.7.0, and every whole-object write. No piece rows.
        /// </summary>
        Extent = 0,

        /// <summary>
        /// The bytes are in the row (<c>inline_content</c>), at most <c>Files.InlineMaxBytes</c>. No file, no piece rows.
        /// </summary>
        Inline = 1,

        /// <summary>
        /// An ordered list of pieces over immutable extents (<c>content_pieces</c>). The row has no file of its own; a gap
        /// between pieces is a hole and reads as zeros.
        /// </summary>
        Pieces = 2,

        /// <summary>
        /// No content (a directory, FP3).
        /// </summary>
        None = 3
    }
}
