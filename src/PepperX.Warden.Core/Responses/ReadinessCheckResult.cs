namespace PepperX.Warden.Core.Responses
{
    using System;

    /// <summary>
    /// The outcome of one readiness check.
    /// </summary>
    public class ReadinessCheckResult
    {
        /// <summary>
        /// Name of the check. Default empty.
        /// </summary>
        public string Name
        {
            get
            {
                return _Name;
            }
            set
            {
                _Name = value ?? "";
            }
        }

        /// <summary>
        /// Whether the condition holds. Default false.
        /// </summary>
        public bool Ready { get; set; } = false;

        /// <summary>
        /// A short explanation, such as "1 of 2 nodes healthy". Null when there is nothing to add.
        /// </summary>
        public string? Detail { get; set; } = null;

        /// <summary>
        /// Whether the component works in a reduced mode (still ready), such as the shared state store falling back to
        /// per-replica state.
        /// </summary>
        public bool Degraded { get; set; } = false;

        /// <summary>
        /// How long the check took, in milliseconds. Minimum 0.
        /// </summary>
        public double DurationMs
        {
            get
            {
                return _DurationMs;
            }
            set
            {
                _DurationMs = value < 0 ? 0 : value;
            }
        }

        private string _Name = "";
        private double _DurationMs = 0;

        /// <summary>
        /// Instantiate an empty result.
        /// </summary>
        public ReadinessCheckResult()
        {
        }

        /// <summary>
        /// Instantiate a result.
        /// </summary>
        /// <param name="name">Name of the check.</param>
        /// <param name="ready">Whether the condition holds.</param>
        /// <param name="detail">Optional explanation.</param>
        /// <exception cref="ArgumentNullException"><paramref name="name"/> is null or empty.</exception>
        public ReadinessCheckResult(string name, bool ready, string? detail)
        {
            if (String.IsNullOrEmpty(name)) throw new ArgumentNullException(nameof(name));
            _Name = name;
            Ready = ready;
            Detail = detail;
        }
    }
}
