namespace PepperX.Core.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// A container's clone lineage: where it was cloned from, and the clones made from it.
    /// </summary>
    public class ContainerLineage
    {
        #region Public-Members

        /// <summary>
        /// The container.
        /// </summary>
        public string ContainerName { get; set; } = String.Empty;

        /// <summary>
        /// Where this container was cloned from, or null when it is not a clone.
        /// </summary>
        public CloneRecord? ClonedFrom { get; set; } = null;

        /// <summary>
        /// Clones made from this container, newest first (at most 1000).
        /// </summary>
        public List<CloneRecord> Clones
        {
            get
            {
                return _Clones;
            }
            set
            {
                _Clones = value ?? new List<CloneRecord>();
            }
        }

        #endregion

        #region Private-Members

        private List<CloneRecord> _Clones = new List<CloneRecord>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ContainerLineage()
        {
        }

        #endregion
    }
}
