namespace PepperX.Core.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// A stored function library (<c>FUNCTION LOAD</c>).
    /// </summary>
    public class FunctionLibraryRecord
    {
        #region Public-Members

        /// <summary>
        /// Library name. Never null.
        /// </summary>
        public string Name
        {
            get
            {
                return _Name;
            }
            set
            {
                _Name = value ?? String.Empty;
            }
        }

        /// <summary>
        /// Names of the functions that it registers. Never null.
        /// </summary>
        public List<string> Functions
        {
            get
            {
                return _Functions;
            }
            set
            {
                _Functions = value ?? new List<string>();
            }
        }

        /// <summary>
        /// Source, with its first line. Never null.
        /// </summary>
        public byte[] Code
        {
            get
            {
                return _Code;
            }
            set
            {
                _Code = value ?? Array.Empty<byte>();
            }
        }

        #endregion

        #region Private-Members

        private string _Name = String.Empty;
        private List<string> _Functions = new List<string>();
        private byte[] _Code = Array.Empty<byte>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FunctionLibraryRecord()
        {
        }

        #endregion
    }
}
