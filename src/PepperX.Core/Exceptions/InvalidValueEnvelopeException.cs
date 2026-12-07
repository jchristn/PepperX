namespace PepperX.Core.Exceptions
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// A structured-value JSON envelope was malformed. Maps to HTTP 400. The message names the problem and
    /// <see cref="JsonPath"/> names where it is.
    /// </summary>
    public class InvalidValueEnvelopeException : PepperXException
    {
        #region Public-Members

        /// <summary>
        /// JSON path of the offending element, for example <c>$.Value[3].Score</c>.
        /// </summary>
        public string JsonPath { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="jsonPath">JSON path of the offending element.</param>
        /// <param name="problem">What is wrong.</param>
        public InvalidValueEnvelopeException(string jsonPath, string problem)
            : base(ApiErrorEnum.InvalidValueEnvelope, 400, (problem ?? String.Empty) + " (at " + (jsonPath ?? "$") + ")")
        {
            JsonPath = jsonPath ?? "$";
        }

        #endregion
    }
}
