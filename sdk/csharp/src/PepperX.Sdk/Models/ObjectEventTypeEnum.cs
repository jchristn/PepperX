namespace PepperX.Sdk.Models
{
    /// <summary>
    /// Kind of change described by an <see cref="ObjectEvent"/>.
    /// </summary>
    public enum ObjectEventTypeEnum
    {
        /// <summary>An object was created or overwritten.</summary>
        Written,

        /// <summary>An object's metadata was updated.</summary>
        MetadataUpdated,

        /// <summary>An object was deleted.</summary>
        Deleted,

        /// <summary>An object's expiry was set, changed, or cleared.</summary>
        ExpiryChanged,

        /// <summary>An object reached its expiry and was removed.</summary>
        Expired,

        /// <summary>A structured value was changed in place by a command, for example HSET or XADD.</summary>
        Modified,

        /// <summary>An event type this version of the SDK does not recognize.</summary>
        Unknown
    }
}
