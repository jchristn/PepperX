namespace PepperX.Core.Enums
{
    /// <summary>
    /// What a write exceeded the limit of (<c>ObjectTooLargeException.Limit</c>).
    /// </summary>
    public enum SizeLimitEnum
    {
        /// <summary>The payload, a value envelope, labels, or the metadata object.</summary>
        Content,

        /// <summary>The key (<c>Storage.MaxKeyBytes</c>).</summary>
        Key,

        /// <summary>The number of tags (<c>Storage.MaxTags</c>).</summary>
        Tags
    }
}
