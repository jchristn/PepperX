namespace PepperX.Core.Responses
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One function library.
    /// </summary>
    public class FunctionLibraryEntry
    {
        #region Public-Members

        /// <summary>
        /// Name.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// Engine, always <c>LUA</c>.
        /// </summary>
        public string Engine { get; set; } = "LUA";

        /// <summary>
        /// Size of the source, in bytes.
        /// </summary>
        public long SizeBytes { get; set; } = 0;

        /// <summary>
        /// The source with its <c>#!lua</c> line, or null when the request did not ask for it. Bytes that are not valid UTF-8 are
        /// shown as replacement characters; <c>FUNCTION LIST WITHCODE</c> returns the exact bytes.
        /// </summary>
        public string? Code { get; set; } = null;

        /// <summary>
        /// Functions by name. Never null.
        /// </summary>
        public List<FunctionEntry> Functions
        {
            get
            {
                return _Functions;
            }
            set
            {
                _Functions = value ?? new List<FunctionEntry>();
            }
        }

        #endregion

        #region Private-Members

        private List<FunctionEntry> _Functions = new List<FunctionEntry>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FunctionLibraryEntry()
        {
        }

        #endregion
    }
}
