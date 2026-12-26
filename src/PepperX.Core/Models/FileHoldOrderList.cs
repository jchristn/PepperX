namespace PepperX.Core.Models
{
    using System.Collections.Generic;

    /// <summary>
    /// The orders an instance has not answered.
    /// </summary>
    public class FileHoldOrderList
    {
        #region Public-Members

        /// <summary>
        /// Orders, oldest first.
        /// </summary>
        public List<FileHoldOrder> Orders
        {
            get
            {
                return _Orders;
            }
            set
            {
                _Orders = value ?? new List<FileHoldOrder>();
            }
        }

        #endregion

        #region Private-Members

        private List<FileHoldOrder> _Orders = new List<FileHoldOrder>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileHoldOrderList()
        {
        }

        #endregion
    }
}
