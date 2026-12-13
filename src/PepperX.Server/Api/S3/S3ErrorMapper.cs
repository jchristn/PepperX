namespace PepperX.Server.Api.S3
{
    using System;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.S3;
    using S3ServerLibrary;
    using S3ServerLibrary.S3Objects;

    /// <summary>
    /// Maps PepperX domain exceptions to S3 protocol errors.
    /// </summary>
    public static class S3ErrorMapper
    {
        /// <summary>
        /// Convert an exception into an <see cref="S3Exception"/> with the appropriate S3 error code.
        /// </summary>
        /// <param name="ex">Source exception.</param>
        /// <param name="key">Optional object key for context.</param>
        /// <returns>An S3 exception.</returns>
        public static S3Exception Map(Exception ex, string? key = null)
        {
            if (ex is S3Exception s3) return s3;

            // S20: a POST upload refused by its policy or form, with Amazon S3's code and message.
            if (ex is S3PostException post)
            {
                ErrorCode postCode;
                if (!Enum.TryParse<ErrorCode>(post.Code, false, out postCode)) postCode = ErrorCode.InvalidArgument;
                Error refused = new Error(postCode);
                refused.Message = post.Message;
                if (post.ArgumentName != null) refused.ArgumentName = post.ArgumentName;
                return new S3Exception(refused);
            }

            // S10: flexible checksums carry Amazon S3's own message ("The CRC32 you specified did not match the
            // calculated checksum.", "Value for x-amz-checksum-crc32 header is invalid.").
            if (ex is ChecksumMismatchException || ex is InvalidChecksumException)
            {
                Error checksum = new Error(ex is ChecksumMismatchException ? ErrorCode.BadDigest : ErrorCode.InvalidRequest, S3KeyRules.XmlSafe(key));
                checksum.Message = ex.Message;
                return new S3Exception(checksum);
            }

            // S13: a conditional write or delete whose If-Match or If-None-Match does not hold names the header.
            if (ex is PreconditionFailedException precondition)
            {
                Error failed = new Error(ErrorCode.PreconditionFailed, S3KeyRules.XmlSafe(key));
                failed.Condition = precondition.Condition;
                return new S3Exception(failed);
            }

            // S13: If-None-Match with an entity tag on a write, which Amazon S3 does not implement either.
            if (ex is NotSupportedException unsupported)
            {
                Error notImplemented = new Error(ErrorCode.NotImplemented, S3KeyRules.XmlSafe(key));
                if (!String.IsNullOrEmpty(unsupported.Message)) notImplemented.Message = unsupported.Message;
                return new S3Exception(notImplemented);
            }

            ErrorCode code = ErrorCode.InternalError;

            if (ex is ContainerNotFoundException) code = ErrorCode.NoSuchBucket;
            else if (ex is ObjectNotFoundException) code = ErrorCode.NoSuchKey;
            else if (ex is ContainerNotEmptyException) code = ErrorCode.BucketNotEmpty;
            else if (ex is ObjectAlreadyExistsException) code = ErrorCode.BucketAlreadyExists;
            else if (ex is UserMetadataTooLargeException) code = ErrorCode.MetadataTooLarge;
            else if (ex is ObjectTooLargeException) code = ErrorCode.EntityTooLarge;
            else if (ex is InsufficientStorageException) code = ErrorCode.SlowDown;
            else if (ex is InvalidValueEnvelopeException) code = ErrorCode.InvalidArgument;
            else if (ex is NoSuchUploadException) code = ErrorCode.NoSuchUpload;
            else if (ex is InvalidPartException) code = ErrorCode.InvalidPart;
            else if (ex is InvalidPartOrderException) code = ErrorCode.InvalidPartOrder;
            else if (ex is EntityTooSmallException) code = ErrorCode.EntityTooSmall;
            else if (ex is AwsChunkedSignatureException) code = ErrorCode.SignatureDoesNotMatch;
            else if (ex is AwsChunkedTruncatedException || ex is AwsChunkedLengthMismatchException || ex is RequestBodyTruncatedException) code = ErrorCode.IncompleteBody;
            else if (ex is InvalidContentDigestException) code = ErrorCode.InvalidDigest;
            else if (ex is ContentDigestMismatchException) code = ErrorCode.BadDigest;
            else if (ex is InvalidVersioningTransitionException) code = ErrorCode.IllegalVersioningConfigurationException;
            else if (ex is NotSupportedException) code = ErrorCode.NotImplemented;
            else if (ex is PepperXException pex)
            {
                code = pex.ErrorType switch
                {
                    ApiErrorEnum.NotFound => ErrorCode.NoSuchKey,
                    ApiErrorEnum.Conflict => ErrorCode.BucketAlreadyExists,
                    ApiErrorEnum.NotEmpty => ErrorCode.BucketNotEmpty,
                    ApiErrorEnum.BadRequest => ErrorCode.InvalidArgument,
                    ApiErrorEnum.TooLarge => ErrorCode.EntityTooLarge,
                    ApiErrorEnum.InsufficientStorage => ErrorCode.SlowDown,
                    ApiErrorEnum.InvalidValueEnvelope => ErrorCode.InvalidArgument,
                    ApiErrorEnum.CommandError => ErrorCode.InvalidArgument,
                    _ => ErrorCode.InternalError
                };
            }
            else if (ex is ArgumentException) code = ErrorCode.InvalidArgument;

            return new S3Exception(new Error(code, S3KeyRules.XmlSafe(key)));
        }
    }
}
