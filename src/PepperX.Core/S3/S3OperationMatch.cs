namespace PepperX.Core.S3
{
    using System;

    /// <summary>
    /// The S3 operation <see cref="S3Operations.Match"/> found for a request: its name, or why there is none.
    /// </summary>
    public class S3OperationMatch
    {
        #region Public-Members

        /// <summary>
        /// Operation name (<c>GetObject</c>, <c>ListObjectsV2</c>), or null when PepperX implements no operation for
        /// the request.
        /// </summary>
        public string? Operation { get; set; } = null;

        /// <summary>
        /// When <see cref="Operation"/> is null because of the query: the parameter that selects an operation PepperX
        /// does not implement (<c>cors</c>, <c>acl</c>, a <c>versionId</c> other than <c>null</c>), as sent. Null when
        /// the method and path name no S3 operation at all, and when there is an operation.
        /// </summary>
        public string? UnsupportedParameter { get; set; } = null;

        /// <summary>
        /// Whether a query parameter selects an S3 operation PepperX does not implement.
        /// </summary>
        public bool IsUnsupportedSubresource
        {
            get
            {
                return Operation == null && !String.IsNullOrEmpty(UnsupportedParameter);
            }
        }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty match (no operation).
        /// </summary>
        public S3OperationMatch()
        {
        }

        #endregion
    }
}
