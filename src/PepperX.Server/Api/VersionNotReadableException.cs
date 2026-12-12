namespace PepperX.Server.Api
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Responses;
    using PepperX.Core.Serialization;
    using PepperX.Core.Services;

    /// <summary>
    /// A version that cannot be read: unknown (404 <c>NoSuchVersion</c>) or a delete marker (405
    /// <c>MethodNotAllowed</c>, with <c>x-pepperx-delete-marker: true</c> on REST).
    /// </summary>
    public sealed class VersionNotReadableException : PepperXException
    {
        #region Public-Members

        /// <summary>
        /// True when the version is a delete marker.
        /// </summary>
        public bool IsDeleteMarker { get; }

        /// <summary>
        /// The version ID asked for.
        /// </summary>
        public string VersionId { get; }

        #endregion

        #region Constructors-and-Factories

        private VersionNotReadableException(ApiErrorEnum error, int status, string message, bool isDeleteMarker, string versionId)
            : base(error, status, message)
        {
            IsDeleteMarker = isDeleteMarker;
            VersionId = versionId;
        }

        /// <summary>
        /// The key has no version with the ID.
        /// </summary>
        /// <param name="key">Object key.</param>
        /// <param name="versionId">Version ID.</param>
        /// <returns>The exception.</returns>
        public static VersionNotReadableException Unknown(string key, string versionId)
        {
            return new VersionNotReadableException(ApiErrorEnum.NoSuchVersion, 404, "Object '" + Display(key) + "' has no version '" + versionId + "'.", false, versionId);
        }

        /// <summary>
        /// The version is a delete marker, which has no content.
        /// </summary>
        /// <param name="key">Object key.</param>
        /// <param name="versionId">Version ID.</param>
        /// <returns>The exception.</returns>
        public static VersionNotReadableException Marker(string key, string versionId)
        {
            return new VersionNotReadableException(ApiErrorEnum.MethodNotAllowed, 405, "Version '" + versionId + "' of object '" + Display(key) + "' is a delete marker and has no content.", true, versionId);
        }

        #endregion

        #region Private-Methods

        private static string Display(string key)
        {
            return PepperX.Core.DataTypes.RedisKeyCodec.IsText(key) ? key : "base64:" + PepperX.Core.DataTypes.RedisKeyCodec.ToBase64(key);
        }

        #endregion
    }
}
