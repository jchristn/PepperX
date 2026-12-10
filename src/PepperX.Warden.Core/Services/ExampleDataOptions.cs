namespace PepperX.Warden.Core.Services
{
    using System;

    /// <summary>
    /// How <see cref="ExampleDataSeeder"/> retries and what the example object says.
    /// </summary>
    public class ExampleDataOptions
    {
        /// <summary>
        /// Delay before the second attempt, doubled after each attempt up to <see cref="MaxDelayMs"/>. Default 1000,
        /// minimum 10.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is below 10.</exception>
        public int InitialDelayMs
        {
            get
            {
                return _InitialDelayMs;
            }
            set
            {
                if (value < 10) throw new ArgumentOutOfRangeException(nameof(InitialDelayMs), "InitialDelayMs must be at least 10.");
                _InitialDelayMs = value;
            }
        }

        /// <summary>
        /// Longest delay between attempts. Default 30000, minimum 10.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is below 10.</exception>
        public int MaxDelayMs
        {
            get
            {
                return _MaxDelayMs;
            }
            set
            {
                if (value < 10) throw new ArgumentOutOfRangeException(nameof(MaxDelayMs), "MaxDelayMs must be at least 10.");
                _MaxDelayMs = value;
            }
        }

        /// <summary>
        /// Attempts before giving up with a warning. Default 60 (about half an hour with the default delays), minimum 1.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is below 1.</exception>
        public int MaxAttempts
        {
            get
            {
                return _MaxAttempts;
            }
            set
            {
                if (value < 1) throw new ArgumentOutOfRangeException(nameof(MaxAttempts), "MaxAttempts must be at least 1.");
                _MaxAttempts = value;
            }
        }

        /// <summary>
        /// How long the replica doing the work holds <see cref="ExampleDataSeeder.LockLeaseName"/>; if it stops
        /// mid-way, another replica takes over after this. Default 300 seconds, minimum 1.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is below 1.</exception>
        public int LockSeconds
        {
            get
            {
                return _LockSeconds;
            }
            set
            {
                if (value < 1) throw new ArgumentOutOfRangeException(nameof(LockSeconds), "LockSeconds must be at least 1.");
                _LockSeconds = value;
            }
        }

        /// <summary>
        /// The administrator email the example object's instructions sign in with. Default <c>admin@pepperx</c>.
        /// </summary>
        public string AdministratorEmail { get; set; } = FirstRunOptions.DefaultAdministratorEmail;

        /// <summary>
        /// The REST data plane port the example object's instructions use. Default 8000.
        /// </summary>
        public int RestPort { get; set; } = 8000;

        /// <summary>
        /// The S3 data plane port the example object's instructions use. Default 8001.
        /// </summary>
        public int S3Port { get; set; } = 8001;

        /// <summary>
        /// The S3 signing region the example object's instructions use. Default <c>us-west-1</c>.
        /// </summary>
        public string S3Region { get; set; } = "us-west-1";

        private int _InitialDelayMs = 1000;
        private int _MaxDelayMs = 30000;
        private int _MaxAttempts = 60;
        private int _LockSeconds = 300;
    }
}
