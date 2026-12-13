namespace PepperX.Core.S3
{
    /// <summary>
    /// The Amazon S3 error codes PepperX (the node and Warden) returns from its own code, as SDKs recognize them.
    /// </summary>
    public static class S3ErrorCodes
    {
        /// <summary>400: the request sets an ACL other than the owner's full control on a bucket whose ACLs are disabled
        /// (Object Ownership <c>BucketOwnerEnforced</c>, which every PepperX bucket has).</summary>
        public const string AccessControlListNotSupported = "AccessControlListNotSupported";

        /// <summary>403: authentication failed, the operation is denied, or a presigned URL expired.</summary>
        public const string AccessDenied = "AccessDenied";

        /// <summary>400: the <c>Authorization</c> header is malformed or names the wrong region or service.</summary>
        public const string AuthorizationHeaderMalformed = "AuthorizationHeaderMalformed";

        /// <summary>400: the presign query parameters are malformed.</summary>
        public const string AuthorizationQueryParametersError = "AuthorizationQueryParametersError";

        /// <summary>409: the tenant already has a bucket with that name.</summary>
        public const string BucketAlreadyOwnedByYou = "BucketAlreadyOwnedByYou";

        /// <summary>400: a POST upload's file is larger than its policy's <c>content-length-range</c> allows (S20).</summary>
        public const string EntityTooLarge = "EntityTooLarge";

        /// <summary>400: a POST upload's file is smaller than its policy's <c>content-length-range</c> allows (S20).</summary>
        public const string EntityTooSmall = "EntityTooSmall";

        /// <summary>400: the body ended before its declared length or its terminal <c>aws-chunked</c> chunk.</summary>
        public const string IncompleteBody = "IncompleteBody";

        /// <summary>500: the server failed.</summary>
        public const string InternalError = "InternalError";

        /// <summary>400: an argument is invalid.</summary>
        public const string InvalidArgument = "InvalidArgument";

        /// <summary>400: the bucket name breaks the naming rules.</summary>
        public const string InvalidBucketName = "InvalidBucketName";

        /// <summary>400: the request is not supported in this form (Signature Version 2 through Warden, two
        /// authentication mechanisms, a tenant conflict).</summary>
        public const string InvalidRequest = "InvalidRequest";

        /// <summary>400: <c>x-amz-storage-class</c> names a class other than <c>STANDARD</c> (S15).</summary>
        public const string InvalidStorageClass = "InvalidStorageClass";

        /// <summary>400: a POST upload's policy cannot be decoded (S20).</summary>
        public const string InvalidPolicyDocument = "InvalidPolicyDocument";

        /// <summary>400: an <c>AccessControlPolicy</c> body does not parse or does not follow the schema.</summary>
        public const string MalformedACLError = "MalformedACLError";

        /// <summary>400: a POST upload's body is not well-formed <c>multipart/form-data</c> (S20).</summary>
        public const string MalformedPOSTRequest = "MalformedPOSTRequest";

        /// <summary>400: a POST upload's form fields before the file are larger than allowed (S20).</summary>
        public const string MaxPostPreDataLengthExceeded = "MaxPostPreDataLengthExceeded";

        /// <summary>404: the bucket does not exist in the caller's tenant.</summary>
        public const string NoSuchBucket = "NoSuchBucket";

        /// <summary>409: a conflicting operation on the bucket is in progress.</summary>
        public const string OperationAborted = "OperationAborted";

        /// <summary>412: a precondition does not hold; also Amazon S3's answer to a <c>POST</c> to a bucket whose body is not a
        /// form (S20).</summary>
        public const string PreconditionFailed = "PreconditionFailed";

        /// <summary>403: the signing time is too far from the server's clock.</summary>
        public const string RequestTimeTooSkewed = "RequestTimeTooSkewed";

        /// <summary>501: an operation PepperX does not implement.</summary>
        public const string NotImplemented = "NotImplemented";

        /// <summary>403: the signature does not match the one computed with the access key's secret (a node).</summary>
        public const string SignatureDoesNotMatch = "SignatureDoesNotMatch";

        /// <summary>503: too many failed attempts; retry later.</summary>
        public const string SlowDown = "SlowDown";

        /// <summary>400: the declared payload hash does not match the body.</summary>
        public const string XAmzContentSHA256Mismatch = "XAmzContentSHA256Mismatch";
    }
}
