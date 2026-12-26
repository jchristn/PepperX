namespace PepperX.Core.FileState
{
    using System;

    /// <summary>
    /// A guarded change was not applied; nothing changed.
    /// </summary>
    public sealed class FileStateRefusedException : Exception
    {
        #region Public-Members

        /// <summary>
        /// Why.
        /// </summary>
        public FileStateRefusalEnum Reason { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="reason">Why.</param>
        public FileStateRefusedException(FileStateRefusalEnum reason) : base("The change of file protocol state was refused: " + reason + ".")
        {
            Reason = reason;
        }

        #endregion
    }
}
