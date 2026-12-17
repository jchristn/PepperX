namespace PepperX.Core.Responses
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One function of a library.
    /// </summary>
    public class FunctionEntry
    {
        #region Public-Members

        /// <summary>
        /// Name, as <c>FCALL</c> takes it.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// Description, or null.
        /// </summary>
        public string? Description { get; set; } = null;

        /// <summary>
        /// Flags by their Redis names, for example <c>no-writes</c>. Never null.
        /// </summary>
        public List<string> Flags
        {
            get
            {
                return _Flags;
            }
            set
            {
                _Flags = value ?? new List<string>();
            }
        }

        #endregion

        #region Private-Members

        private List<string> _Flags = new List<string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FunctionEntry()
        {
        }

        #endregion
    }
}
