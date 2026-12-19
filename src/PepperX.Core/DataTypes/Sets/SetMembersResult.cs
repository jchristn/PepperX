namespace PepperX.Core.DataTypes.Sets
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Set members.
    /// </summary>
    public sealed class SetMembersResult
    {
        #region Public-Members

        /// <summary>
        /// Members, in no contractual order.
        /// </summary>
        public List<byte[]> Members
        {
            get
            {
                if (_Members == null) _Members = Draws == null ? new List<byte[]>() : Draws.ToList();
                return _Members;
            }
            set
            {
                _Members = value;
            }
        }

        #endregion

        #region Internal-Members

        /// <summary>
        /// For a negative count, what was drawn. <see cref="Members"/> then takes its items from here.
        /// </summary>
        internal RandomDraws<byte[]>? Draws { get; set; } = null;

        #endregion

        #region Private-Members

        private List<byte[]>? _Members = null;

        #endregion
    }
}
