namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One refused-header request in <see cref="S3HeaderPolicyCases"/>: the headers sent and the S3 error expected.
    /// Immutable.
    /// </summary>
    public class S3HeaderPolicyRow
    {
        #region Public-Members

        /// <summary>
        /// Expected HTTP status.
        /// </summary>
        public int Status { get; }

        /// <summary>
        /// Expected S3 error code. Never null.
        /// </summary>
        public string Code { get; }

        /// <summary>
        /// Headers sent, or null for none.
        /// </summary>
        public Dictionary<string, string>? Headers { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="status">Expected HTTP status.</param>
        /// <param name="code">Expected S3 error code.</param>
        /// <param name="headers">Headers sent, or null.</param>
        public S3HeaderPolicyRow(int status, string code, Dictionary<string, string>? headers)
        {
            Status = status;
            Code = code ?? String.Empty;
            Headers = headers;
        }

        #endregion
    }
}
