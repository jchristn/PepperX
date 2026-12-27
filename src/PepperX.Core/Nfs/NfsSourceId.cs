namespace PepperX.Core.Nfs
{
    using System;
    using System.Globalization;

    /// <summary>
    /// The opaque source identifiers the NFS frontend hands OpenNFS (its <c>INfsObjectIdentity</c> contract). An object is
    /// named within the export it was reached through, <c>o:{exportId}:{objectId}</c>, so every request says which export's
    /// client networks, squash, and read-only flag apply. A folder of the NFSv4 pseudo-root that joins export names is
    /// <c>p:{path}</c> (<c>p:</c> for the root). Identifiers never change while the object lives, renames included.
    /// </summary>
    internal sealed class NfsSourceId
    {
        #region Internal-Members

        /// <summary>
        /// Prefix of an object identifier.
        /// </summary>
        internal const string ObjectPrefix = "o:";

        /// <summary>
        /// Prefix of a pseudo-root folder identifier.
        /// </summary>
        internal const string PseudoPrefix = "p:";

        /// <summary>
        /// The pseudo-root folder.
        /// </summary>
        internal const string PseudoRoot = PseudoPrefix;

        /// <summary>
        /// True for a pseudo-root folder.
        /// </summary>
        internal bool IsPseudo { get; }

        /// <summary>
        /// Pseudo folder path (export name parts joined by '/'), empty for the pseudo root.
        /// </summary>
        internal string PseudoPath { get; } = String.Empty;

        /// <summary>
        /// Export ID of an object identifier.
        /// </summary>
        internal string ExportId { get; } = String.Empty;

        /// <summary>
        /// Object ID of an object identifier.
        /// </summary>
        internal long ObjectId { get; }

        #endregion

        #region Constructors-and-Factories

        private NfsSourceId(bool pseudo, string pseudoPath, string exportId, long objectId)
        {
            IsPseudo = pseudo;
            PseudoPath = pseudoPath;
            ExportId = exportId;
            ObjectId = objectId;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The identifier of an object reached through an export.
        /// </summary>
        /// <param name="exportId">Export ID.</param>
        /// <param name="objectId">Object ID.</param>
        /// <returns>Identifier.</returns>
        internal static string ForObject(string exportId, long objectId)
        {
            return ObjectPrefix + exportId + ":" + objectId.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// The identifier of a pseudo-root folder.
        /// </summary>
        /// <param name="path">Path, empty for the root.</param>
        /// <returns>Identifier.</returns>
        internal static string ForPseudo(string path)
        {
            return PseudoPrefix + (path ?? String.Empty);
        }

        /// <summary>
        /// Parse an identifier.
        /// </summary>
        /// <param name="text">Identifier.</param>
        /// <param name="id">Parsed identifier.</param>
        /// <returns>True when it is one this frontend issued.</returns>
        internal static bool TryParse(string? text, out NfsSourceId id)
        {
            id = new NfsSourceId(true, String.Empty, String.Empty, 0);
            if (String.IsNullOrEmpty(text)) return false;
            if (text.StartsWith(PseudoPrefix, StringComparison.Ordinal))
            {
                id = new NfsSourceId(true, text.Substring(PseudoPrefix.Length), String.Empty, 0);
                return true;
            }
            if (!text.StartsWith(ObjectPrefix, StringComparison.Ordinal)) return false;
            int separator = text.LastIndexOf(':');
            if (separator <= ObjectPrefix.Length) return false;
            string exportId = text.Substring(ObjectPrefix.Length, separator - ObjectPrefix.Length);
            if (!Int64.TryParse(text.AsSpan(separator + 1), NumberStyles.None, CultureInfo.InvariantCulture, out long objectId) || objectId <= 0) return false;
            id = new NfsSourceId(false, String.Empty, exportId, objectId);
            return true;
        }

        #endregion
    }
}
