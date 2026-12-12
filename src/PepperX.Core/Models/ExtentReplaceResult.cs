namespace PepperX.Core.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// What an atomic replace (<see cref="Database.Interfaces.IExtentMethods.ReplaceWithResultAsync(Extent, System.Threading.CancellationToken)"/>) did to the key's
    /// prior rows: in an unversioned container the prior current row is tombstoned (<c>Deleting</c>) and must be
    /// finished by the caller; in a versioned container a prior current string becomes <c>Noncurrent</c> and is kept,
    /// and only rows the write replaces outright (a structured value, a <c>null</c> version in a suspended container)
    /// are tombstoned. Not thread-safe.
    /// </summary>
    public class ExtentReplaceResult
    {
        #region Public-Members

        /// <summary>
        /// True when the key had a current (<c>Active</c>) row, live or expired, which the write superseded. Default false.
        /// </summary>
        public bool Replaced { get; set; } = false;

        /// <summary>
        /// Identifiers of rows the write moved to <c>Deleting</c>; the caller reclaims them. Never null.
        /// </summary>
        public List<string> ReclaimedIds
        {
            get
            {
                return _ReclaimedIds;
            }
            set
            {
                _ReclaimedIds = value ?? new List<string>();
            }
        }

        /// <summary>
        /// The prior current row when it became <c>Noncurrent</c> (versioned containers only), or null.
        /// </summary>
        public Extent? Noncurrent { get; set; } = null;

        #endregion

        #region Private-Members

        private List<string> _ReclaimedIds = new List<string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty result.
        /// </summary>
        public ExtentReplaceResult()
        {
        }

        #endregion
    }
}
