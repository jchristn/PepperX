namespace PepperX.Core.Responses
{
    using System.Collections.Generic;

    /// <summary>
    /// The function libraries of a node (<c>GET /v1.0/admin/functions</c>).
    /// </summary>
    public class FunctionListResponse
    {
        #region Public-Members

        /// <summary>
        /// Whether this node runs scripts (<c>Resp.Enabled</c> and <c>Resp.Scripting.Enabled</c>). When false, the list is empty
        /// although libraries may be stored.
        /// </summary>
        public bool Enabled { get; set; } = false;

        /// <summary>
        /// Libraries by name. Never null.
        /// </summary>
        public List<FunctionLibraryEntry> Libraries
        {
            get
            {
                return _Libraries;
            }
            set
            {
                _Libraries = value ?? new List<FunctionLibraryEntry>();
            }
        }

        #endregion

        #region Private-Members

        private List<FunctionLibraryEntry> _Libraries = new List<FunctionLibraryEntry>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FunctionListResponse()
        {
        }

        #endregion
    }
}
