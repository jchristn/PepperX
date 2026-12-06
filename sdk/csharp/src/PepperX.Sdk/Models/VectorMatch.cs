namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// A vector similarity match.
    /// </summary>
    public class VectorMatch
    {
        #region Public-Members

        /// <summary>The element name.</summary>
        public string Element { get; set; } = String.Empty;

        /// <summary>Similarity from 0 to 1, higher is closer.</summary>
        public double Score { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty match.
        /// </summary>
        public VectorMatch()
        {
        }

        /// <summary>
        /// Instantiate a match.
        /// </summary>
        /// <param name="element">The element name.</param>
        /// <param name="score">The similarity.</param>
        public VectorMatch(string element, double score)
        {
            Element = element ?? String.Empty;
            Score = score;
        }

        #endregion
    }
}
