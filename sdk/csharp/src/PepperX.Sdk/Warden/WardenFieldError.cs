namespace PepperX.Sdk.Warden
{
    using System;

    /// <summary>
    /// One invalid field of a refused settings update (<c>400 InvalidSettings</c>), from the error's <c>details</c>; read
    /// with <see cref="WardenException.FieldErrors"/>.
    /// </summary>
    public class WardenFieldError
    {
        #region Public-Members

        /// <summary>
        /// The field, named in full, for example <c>DataPlane.S3Protocol.BaseDomains</c>.
        /// </summary>
        public string Field { get; set; } = String.Empty;

        /// <summary>
        /// Why the value was refused.
        /// </summary>
        public string Message { get; set; } = String.Empty;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenFieldError()
        {
        }

        #endregion
    }
}
