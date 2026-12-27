namespace PepperX.Core.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// What a delete without a version ID (<see cref="Database.Interfaces.IExtentMethods.DeleteCurrentAsync(string, string, bool, bool, System.Threading.CancellationToken)"/>) did to a
    /// key. In an unversioned container the current row is tombstoned (<c>Deleting</c>, listed in
    /// <see cref="Reclaimed"/>). In a versioned container (D2) a current string becomes <c>Noncurrent</c>
    /// (<see cref="Noncurrent"/>), a current structured value and any replaced <c>null</c> version are tombstoned, and a
    /// delete marker is added (<see cref="Marker"/>). Not thread-safe.
    /// </summary>
    public class ExtentCurrentDeleteResult
    {
        #region Public-Members

        /// <summary>
        /// True when the key had a current object the delete removed (a live one, or an expired one when the delete
        /// was not restricted to live objects). Default false.
        /// </summary>
        public bool Found { get; set; } = false;

        /// <summary>
        /// True when the current row was not tombstoned because a file client holds the object open (archive/FILE_PROTOCOLS_PLAN.md
        /// F26): the name is gone and the object waits, unlinked, for its last close. <see cref="Found"/> is true too.
        /// </summary>
        public bool Deferred { get; set; } = false;

        /// <summary>
        /// The prior current row when it became <c>Noncurrent</c>, or null.
        /// </summary>
        public Extent? Noncurrent { get; set; } = null;

        /// <summary>
        /// Rows the delete moved to <c>Deleting</c>; the caller reclaims them (drain, then the reclaimer). Never null.
        /// </summary>
        public List<Extent> Reclaimed
        {
            get
            {
                return _Reclaimed;
            }
            set
            {
                _Reclaimed = value ?? new List<Extent>();
            }
        }

        /// <summary>
        /// The delete marker the delete added, or null (unversioned containers, or no marker was needed).
        /// </summary>
        public Extent? Marker { get; set; } = null;

        #endregion

        #region Private-Members

        private List<Extent> _Reclaimed = new List<Extent>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty result.
        /// </summary>
        public ExtentCurrentDeleteResult()
        {
        }

        #endregion
    }
}
