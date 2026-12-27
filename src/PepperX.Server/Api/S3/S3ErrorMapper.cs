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
        /// Amazon S3's message for <c>InvalidPart</c> (two spaces after the first sentence, as Amazon S3 sends it).
        /// </summary>
        public const string InvalidPartMessage = "One or more of the specified parts could not be found.  The part may not have been uploaded, or the specified entity tag may not match the part's entity tag.";

        /// <summary>
        /// Message when too few storage nodes answer.
        /// </summary>
        public const string StorageUnavailableMessage = "Storage is not available at the moment. Please try again.";

        /// <summary>
        /// The S3 code for a key that cannot be an object name (F15), which the S3 library does not list.
        /// </summary>
        public const string InvalidObjectNameCode = "InvalidObjectName";

        /// <summary>
        /// HTTP status of <see cref="InvalidObjectNameCode"/>.
        /// </summary>
        public const int InvalidObjectNameStatus = 400;

        /// <summary>
        /// Amazon S3's message for <c>409 ConditionalRequestConflict</c> (S13).
        /// </summary>
        public const string ConditionalConflictMessage = "A conflicting operation occurred. If using PutObject you can retry the request. If using multipart upload you should initiate another CreateMultipartUpload request and re-upload each part.";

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

                // POST-9: Amazon S3's size elements on EntityTooLarge and EntityTooSmall (S3Server 8.3 writes them).
                foreach (System.Collections.Generic.KeyValuePair<string, string> element in post.Elements)
                {
                    if (!Int64.TryParse(element.Value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out long size)) continue;
                    if (element.Key == "ProposedSize") refused.ProposedSize = size;
                    else if (element.Key == "MinSizeAllowed") refused.MinSizeAllowed = size;
                    else if (element.Key == "MaxSizeAllowed") refused.MaxSizeAllowed = size;
                }

                return new S3Exception(refused);
            }

            // S10 (probes CHK-4, CHK-7): a body without the trailer x-amz-trailer names.
            if (ex is MalformedTrailerException)
            {
                Error trailer = new Error(ErrorCode.MalformedTrailerError, S3KeyRules.XmlSafe(key));
                trailer.Message = MalformedTrailerException.AwsMessage;
                return new S3Exception(trailer);
            }

            // S13: a conditional write or delete whose condition held but that lost a race with another write or delete.
            if (ex is ConditionalWriteConflictException)
            {
                Error conflict = new Error(ErrorCode.ConditionalRequestConflict, S3KeyRules.XmlSafe(key));
                conflict.Message = ConditionalConflictMessage;
                return new S3Exception(conflict);
            }

            // S10: flexible checksums carry Amazon S3's own message ("The CRC32 you specified did not match the
            // calculated checksum.", "Value for x-amz-checksum-crc32 header is invalid.").
            if (ex is ChecksumMismatchException || ex is InvalidChecksumException)
            {
                Error checksum = new Error(ex is ChecksumMismatchException ? ErrorCode.BadDigest : ErrorCode.InvalidRequest, S3KeyRules.XmlSafe(key));
                checksum.Message = ex.Message;
                return new S3Exception(checksum);
            }

            // S11: Amazon S3's InvalidPart message (S01.4 probe MPC-5; S3Server's default is the same since 8.3.3).
            if (ex is InvalidPartException)
            {
                Error part = new Error(ErrorCode.InvalidPart, S3KeyRules.XmlSafe(key));
                part.Message = InvalidPartMessage;
                return new S3Exception(part);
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

            // Amazon S3 answers a key or a tag set over its limit with a code of its own, not EntityTooLarge.
            if (ex is ObjectTooLargeException over && over.Limit != SizeLimitEnum.Content)
            {
                bool longKey = over.Limit == SizeLimitEnum.Key;
                Error limit = new Error(longKey ? ErrorCode.KeyTooLongError : ErrorCode.InvalidTag, S3KeyRules.XmlSafe(key));
                if (longKey) limit.MaxSizeAllowed = over.Maximum;
                else limit.Message = "Object tags cannot be greater than " + over.Maximum;
                return new S3Exception(limit);
            }

            // The library's text for this code asks for fewer requests, which would not help.
            if (ex is StorageUnavailableException)
            {
                Error unavailable = new Error(ErrorCode.ServiceUnavailable, S3KeyRules.XmlSafe(key));
                unavailable.Message = StorageUnavailableMessage;
                return new S3Exception(unavailable);
            }

            // F15: a key that cannot be a file path. S3 has the code; the message says what is wrong.
            if (ex is InvalidKeyException invalidKey)
            {
                Error invalid = new Error(InvalidObjectNameCode, InvalidObjectNameStatus, invalidKey.Message);
                invalid.Key = S3KeyRules.XmlSafe(key);
                return new S3Exception(invalid);
            }

            // F14: S3 has no closer code for a name that differs only in case from one that exists.
            // FP6.8: nor for a file that an NFS or SMB client has open without sharing the access.
            if (ex is NameCaseConflictException || ex is ShareModeConflictException)
            {
                Error clash = new Error(ErrorCode.OperationAborted, S3KeyRules.XmlSafe(key));
                clash.Message = ex.Message;
                return new S3Exception(clash);
            }

            // SN4.2: a snapshot read's own refusals, with PepperX's message, since S3 has no codes of its own for them.
            if (ex is PepperXException snapshotError && (snapshotError.ErrorType == ApiErrorEnum.SnapshotNotFound || snapshotError.ErrorType == ApiErrorEnum.SnapshotNotReady || snapshotError.ErrorType == ApiErrorEnum.SnapshotsDisabled))
            {
                ErrorCode snapshotCode = snapshotError.ErrorType == ApiErrorEnum.SnapshotNotFound ? ErrorCode.NoSuchKey : ErrorCode.InvalidObjectState;
                Error snapshot = new Error(snapshotCode, S3KeyRules.XmlSafe(key));
                snapshot.Message = snapshotError.Message;
                return new S3Exception(snapshot);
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
                    ApiErrorEnum.WriteBufferFull => ErrorCode.SlowDown,
                    ApiErrorEnum.StorageUnavailable => ErrorCode.ServiceUnavailable,
                    ApiErrorEnum.CaptureTimeout => ErrorCode.ServiceUnavailable,
                    ApiErrorEnum.PolicyUnsatisfiable => ErrorCode.InvalidArgument,
                    ApiErrorEnum.InvalidValueEnvelope => ErrorCode.InvalidArgument,
                    ApiErrorEnum.CommandError => ErrorCode.InvalidArgument,
                    ApiErrorEnum.NotSupportedInMode => ErrorCode.NotImplemented,
                    _ => ErrorCode.InternalError
                };
            }
            else if (ex is ArgumentException) code = ErrorCode.InvalidArgument;

            return new S3Exception(new Error(code, S3KeyRules.XmlSafe(key)));
        }
    }
}
