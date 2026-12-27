namespace PepperX.Core.Models
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// What became of one open file or lock an administrator released.
    /// </summary>
    public class FileHoldReleaseItem
    {
        #region Public-Members

        /// <summary>
        /// What was held, as it was before the release.
        /// </summary>
        public FileHold Hold
        {
            get
            {
                return _Hold;
            }
            set
            {
                _Hold = value ?? throw new ArgumentNullException(nameof(Hold));
            }
        }

        /// <summary>
        /// Outcome.
        /// </summary>
        public FileHoldReleaseOutcomeEnum Outcome { get; set; } = FileHoldReleaseOutcomeEnum.Pending;

        /// <summary>
        /// Why it is not released; null when it is.
        /// </summary>
        public string? Message { get; set; } = null;

        #endregion

        #region Private-Members

        private FileHold _Hold = new FileHold();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileHoldReleaseItem()
        {
        }

        #endregion
    }
}
