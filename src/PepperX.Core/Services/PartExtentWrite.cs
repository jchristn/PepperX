namespace PepperX.Core.Services
{
    using System.Collections.Generic;
    using PepperX.Core.Models;

    /// <summary>
    /// A multipart part written as a data extent (archive/FILE_PROTOCOLS_PLAN.md FP2.6): the extent (an intent until the part row is
    /// recorded) and the CRC-32C of each of its pieces.
    /// </summary>
    internal sealed class PartExtentWrite
    {
        #region Internal-Members

        /// <summary>
        /// The data extent: identifier, location, size, and digests.
        /// </summary>
        internal Extent Data { get; }

        /// <summary>
        /// CRC-32C of each piece, cut every container piece size from the part's start.
        /// </summary>
        internal List<uint> Crcs { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="data">The data extent.</param>
        /// <param name="crcs">Piece checksums.</param>
        internal PartExtentWrite(Extent data, List<uint> crcs)
        {
            Data = data;
            Crcs = crcs;
        }

        #endregion
    }
}
