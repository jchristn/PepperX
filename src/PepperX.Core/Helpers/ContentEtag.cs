namespace PepperX.Core.Helpers
{
    using System;
    using System.Globalization;

    /// <summary>
    /// The entity tag of content that has no whole-object digest (a piece list): the object ID and the change counter, each
    /// as 16 hexadecimal digits, and <c>-0</c>, so that S3 clients do not take it for an MD5 (design/files/
    /// docs/MULTIPROTOCOL_STORAGE_LAYOUT.md 4.3, "Entity tag"). Thread safe (stateless).
    /// </summary>
    public static class ContentEtag
    {
        #region Public-Methods

        /// <summary>
        /// The entity tag of an object version.
        /// </summary>
        /// <param name="objectId">Object ID.</param>
        /// <param name="changeCounter">Change counter.</param>
        /// <returns>Entity tag, without quotes.</returns>
        public static string For(long objectId, long changeCounter)
        {
            return objectId.ToString("x16", CultureInfo.InvariantCulture) + changeCounter.ToString("x16", CultureInfo.InvariantCulture) + "-0";
        }

        #endregion
    }
}
