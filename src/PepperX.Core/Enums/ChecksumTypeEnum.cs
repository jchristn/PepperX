namespace PepperX.Core.Enums
{
    /// <summary>
    /// How an object's stored checksum was computed, as Amazon S3's <c>x-amz-checksum-type</c> reports it. Persisted
    /// by name; new members are appended.
    /// </summary>
    public enum ChecksumTypeEnum
    {
        /// <summary>
        /// The checksum of the whole object's bytes (<c>FULL_OBJECT</c>): every single-request upload, and a multipart
        /// upload whose parts' CRCs were combined.
        /// </summary>
        FullObject,

        /// <summary>
        /// The checksum of the concatenated part checksums with a <c>-N</c> part count suffix (<c>COMPOSITE</c>). Only a
        /// multipart object has one, and it describes the object's part layout: a copy that does not keep the layout
        /// does not keep a composite checksum.
        /// </summary>
        Composite
    }
}
