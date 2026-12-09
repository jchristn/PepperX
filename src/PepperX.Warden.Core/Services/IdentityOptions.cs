namespace PepperX.Warden.Core.Services
{
    using System;
    using PepperX.Warden.Core.Security;

    /// <summary>
    /// Options shared by the identity services.
    /// </summary>
    public class IdentityOptions
    {
        /// <summary>
        /// PBKDF2 iterations for new password hashes. Default <see cref="PasswordHasher.Iterations"/> (600,000);
        /// minimum 1. Lower values are for tests only; verification always uses the count stored with each hash.
        /// </summary>
        public int PasswordIterations
        {
            get
            {
                return _PasswordIterations;
            }
            set
            {
                ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
                _PasswordIterations = value;
            }
        }

        /// <summary>
        /// Minimum password length. Default 8; minimum 1.
        /// </summary>
        public int MinimumPasswordLength
        {
            get
            {
                return _MinimumPasswordLength;
            }
            set
            {
                ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
                _MinimumPasswordLength = value;
            }
        }

        private int _PasswordIterations = PasswordHasher.Iterations;
        private int _MinimumPasswordLength = 8;
    }
}
