namespace PepperX.Server.Api.S3
{
    using System;
    using System.Collections.Specialized;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Responses;
    using PepperX.Core.S3;
    using PepperX.Core.Services;
    using S3ServerLibrary;
    using S3ServerLibrary.S3Objects;

    /// <summary>
    /// Multipart checksums (S11): <c>CreateMultipartUpload</c> records <c>x-amz-checksum-algorithm</c> and
    /// <c>x-amz-checksum-type</c> and returns them; <c>UploadPart</c> and <c>UploadPartCopy</c> return each part's checksum;
    /// <c>CompleteMultipartUpload</c> checks the listed part checksums and returns the object's (<c>COMPOSITE</c> with
    /// <c>-N</c>, or <c>FULL_OBJECT</c>); <c>ListParts</c> returns the part checksums and the upload's algorithm and type.
    /// <c>CompleteMultipartUpload</c> and <c>ListParts</c> are S3Server callbacks, whose models carry CRC64NVME and
    /// <c>ChecksumType</c> (8.4.0 and later); S3Server parses the request body and writes the XML.
    /// </summary>
    public sealed partial class S3ProtocolHandler
    {
        #region Private-Methods-Multipart-Checksums

        /// <summary>
        /// <c>CreateMultipartUpload</c>: the request's <c>x-amz-checksum-algorithm</c> and <c>x-amz-checksum-type</c> on
        /// the upload's attributes. With an algorithm and no type, CRC64NVME is <c>FULL_OBJECT</c> and the others
        /// <c>COMPOSITE</c>; <c>FULL_OBJECT</c> needs a CRC algorithm and <c>COMPOSITE</c> is not allowed with CRC64NVME, as
        /// in Amazon S3. Refusals are <c>400 InvalidRequest</c> (<see cref="InvalidChecksumException"/>).
        /// </summary>
        private static ObjectAttributes? WithUploadChecksum(S3Context ctx, ObjectAttributes? attributes)
        {
            NameValueCollection headers = ctx.Http.Request.Headers;
            S3ChecksumAlgorithmEnum algorithm = S3FlexibleChecksum.CopyAlgorithm(headers);
            string? typeHeader = headers[S3FlexibleChecksum.TypeHeader];
            ChecksumTypeEnum? type = null;
            if (typeHeader != null)
            {
                ChecksumTypeEnum parsed;
                if (!S3MultipartChecksum.TryParseType(typeHeader, out parsed))
                    throw new InvalidChecksumException("Value for " + S3FlexibleChecksum.TypeHeader + " header is invalid.");
                type = parsed;
            }

            if (algorithm == S3ChecksumAlgorithmEnum.None)
            {
                if (type.HasValue)
                    throw new InvalidChecksumException("The " + S3FlexibleChecksum.TypeHeader + " header can only be used with the " + S3FlexibleChecksum.AlgorithmHeader + " header.");
                return attributes;
            }

            ChecksumTypeEnum resolved = type ?? S3MultipartChecksum.DefaultType(algorithm);
            S3MultipartChecksum.RequireAllowed(algorithm, resolved);
            ObjectAttributes result = attributes ?? new ObjectAttributes();
            result.ChecksumAlgorithm = S3ChecksumAlgorithm.ToStored(algorithm);
            result.ChecksumType = resolved;
            return result;
        }

        /// <summary>
        /// <c>CreateMultipartUpload</c> returns the upload's algorithm and type (<c>x-amz-checksum-algorithm</c>,
        /// <c>x-amz-checksum-type</c>) when it has one.
        /// </summary>
        private static void AddUploadChecksumHeaders(S3Context ctx, ObjectAttributes? attributes)
        {
            if (attributes == null || !attributes.ChecksumAlgorithm.HasValue) return;
            S3ChecksumAlgorithmEnum algorithm = S3ChecksumAlgorithm.FromStored(attributes.ChecksumAlgorithm.Value);
            ctx.Response.Headers.Set(S3FlexibleChecksum.AlgorithmHeader, S3ChecksumAlgorithm.Name(algorithm));
            ctx.Response.Headers.Set(S3FlexibleChecksum.TypeHeader, S3MultipartChecksum.TypeName(attributes.ChecksumType ?? S3MultipartChecksum.DefaultType(algorithm)));
        }

        /// <summary>
        /// The checksum algorithm of the request's upload, or <see cref="S3ChecksumAlgorithmEnum.None"/>.
        /// </summary>
        private async Task<S3ChecksumAlgorithmEnum> UploadChecksumAlgorithmAsync(S3Context ctx)
        {
            MultipartUpload upload = await _Multipart.ReadUploadAsync(ctx.Request.Bucket, ctx.Request.UploadId, ctx.Http.Token).ConfigureAwait(false);
            return UploadAlgorithm(upload);
        }

        private static S3ChecksumAlgorithmEnum UploadAlgorithm(MultipartUpload upload)
        {
            PepperX.Core.Enums.ChecksumAlgorithmEnum? stored = upload.Attributes?.ChecksumAlgorithm;
            return stored.HasValue ? S3ChecksumAlgorithm.FromStored(stored.Value) : S3ChecksumAlgorithmEnum.None;
        }

        private static void AddPartChecksumToCopyResult(CopyPartResult result, S3ChecksumAlgorithmEnum algorithm, string value)
        {
            switch (algorithm)
            {
                case S3ChecksumAlgorithmEnum.Crc32: result.ChecksumCRC32 = value; break;
                case S3ChecksumAlgorithmEnum.Crc32c: result.ChecksumCRC32C = value; break;
                case S3ChecksumAlgorithmEnum.Crc64Nvme: result.ChecksumCRC64NVME = value; break;
                case S3ChecksumAlgorithmEnum.Sha1: result.ChecksumSHA1 = value; break;
                case S3ChecksumAlgorithmEnum.Sha256: result.ChecksumSHA256 = value; break;
                default: break;
            }
        }

        /// <summary>
        /// <c>CompleteMultipartUpload</c>: the parts S3Server parsed (each part's number, ETag, and checksum element) and
        /// the whole-object checksum headers, completed under the request's conditions (S13.2); the result carries the
        /// object's checksum and its type.
        /// </summary>
        private async Task<CompleteMultipartUploadResult> CompleteMultipartUploadAsync(S3Context ctx, CompleteMultipartUpload body)
        {
            try
            {
                CompleteMultipartUploadRequest request = ToCompleteRequest(ctx, body);

                // S13.2: the conditions are evaluated at completion, before the upload is claimed (so a failed one leaves
                // the upload open), and held to the commit of the assembled object.
                ObjectWriteCondition? condition = await ResolveWriteConditionAsync(ctx, ctx.Request.Bucket, ctx.Request.Key).ConfigureAwait(false);
                CompleteMultipartUploadResponse result = await _Multipart.CompleteAsync(ctx.Request.Bucket, ctx.Request.UploadId, request, ctx.Http.Token, condition).ConfigureAwait(false);
                await AddCompletedVersionHeaderAsync(ctx, result).ConfigureAwait(false);

                CompleteMultipartUploadResult completed = new CompleteMultipartUploadResult
                {
                    Bucket = result.ContainerName,
                    Key = result.Key,
                    Location = LocationOf(ctx, result.ContainerName, result.Key),
                    ETag = "\"" + result.ETag + "\""
                };

                if (result.ChecksumAlgorithm.HasValue && !String.IsNullOrEmpty(result.ChecksumValue))
                {
                    SetResultChecksum(completed, S3ChecksumAlgorithm.FromStored(result.ChecksumAlgorithm.Value), result.ChecksumValue);
                    completed.ChecksumType = S3MultipartChecksum.TypeName(result.ChecksumType ?? ChecksumTypeEnum.FullObject);
                }

                return completed;
            }
            catch (Exception ex)
            {
                throw S3ErrorMapper.Map(ex, ctx.Request.Key);
            }
        }

        /// <summary>
        /// <c>ListParts</c>: each part's checksum (<c>ChecksumCRC32</c> and the others) and, for an upload with a checksum
        /// algorithm, <c>ChecksumAlgorithm</c> and <c>ChecksumType</c>.
        /// </summary>
        private async Task<ListPartsResult> ReadPartsAsync(S3Context ctx)
        {
            try
            {
                int maxParts = ctx.Request.MaxParts > 0 ? ctx.Request.MaxParts : 1000;
                int marker = ctx.Request.PartNumberMarker > 0 ? ctx.Request.PartNumberMarker : 0;

                MultipartPartListResult page = await _Multipart.ListPartsAsync(ctx.Request.Bucket, ctx.Request.UploadId, marker, maxParts, ctx.Http.Token).ConfigureAwait(false);
                MultipartUpload upload = await _Multipart.ReadUploadAsync(ctx.Request.Bucket, ctx.Request.UploadId, ctx.Http.Token).ConfigureAwait(false);
                S3ChecksumAlgorithmEnum algorithm = UploadAlgorithm(upload);

                ListPartsResult result = new ListPartsResult
                {
                    Bucket = ctx.Request.Bucket,
                    Key = ctx.Request.Key,
                    UploadId = ctx.Request.UploadId,
                    MaxParts = maxParts,
                    PartNumberMarker = marker,
                    IsTruncated = page.IsTruncated,
                    NextPartNumberMarker = page.NextPartNumberMarker ?? 0,
                    Owner = _Owner,
                    Initiator = _Owner
                };

                foreach (MultipartPart part in page.Parts)
                {
                    Part listed = new Part
                    {
                        PartNumber = part.PartNumber,
                        ETag = "\"" + part.Md5 + "\"",
                        Size = part.SizeBytes > Int32.MaxValue ? Int32.MaxValue : (int)part.SizeBytes,
                        LastModified = part.CreatedUtc
                    };
                    if (algorithm != S3ChecksumAlgorithmEnum.None && !String.IsNullOrEmpty(part.Checksum)) SetPartChecksum(listed, algorithm, part.Checksum);
                    result.Parts.Add(listed);
                }

                if (algorithm != S3ChecksumAlgorithmEnum.None)
                {
                    result.ChecksumAlgorithm = ToLibraryAlgorithm(algorithm);
                    result.IncludeChecksumAlgorithm = true;
                    result.ChecksumType = S3MultipartChecksum.TypeName(upload.Attributes?.ChecksumType ?? S3MultipartChecksum.DefaultType(algorithm));
                }

                return result;
            }
            catch (Exception ex)
            {
                throw S3ErrorMapper.Map(ex, ctx.Request.Key);
            }
        }

        /// <summary>
        /// The parts of a <c>CompleteMultipartUpload</c> body as S3Server parsed it (number, ETag, and the one checksum
        /// element a part may carry), and the whole-object checksum and type headers. S3Server answers a body that is not
        /// the <c>CompleteMultipartUpload</c> document with <c>400 MalformedXML</c>, and an empty one with
        /// <c>400 InvalidRequest</c>, before this runs.
        /// </summary>
        private static CompleteMultipartUploadRequest ToCompleteRequest(S3Context ctx, CompleteMultipartUpload body)
        {
            CompleteMultipartUploadRequest request = new CompleteMultipartUploadRequest();
            if (body?.Parts != null)
            {
                foreach (Part listed in body.Parts)
                {
                    CompletedPart part = new CompletedPart();
                    foreach (S3ChecksumAlgorithmEnum algorithm in S3ChecksumAlgorithm.All)
                    {
                        string? value = PartChecksum(listed, algorithm);
                        if (value == null) continue;
                        if (part.ChecksumAlgorithm != S3ChecksumAlgorithmEnum.None)
                            throw new InvalidChecksumException("Expecting a single checksum for part " + listed.PartNumber + ". Multiple checksum Types are not allowed.");
                        part.ChecksumAlgorithm = algorithm;
                        part.Checksum = value.Trim();
                    }

                    part.PartNumber = listed.PartNumber;
                    part.ETag = listed.ETag ?? String.Empty;
                    request.Parts.Add(part);
                }
            }

            NameValueCollection headers = ctx.Http.Request.Headers;
            int count = 0;
            foreach (S3ChecksumAlgorithmEnum algorithm in S3ChecksumAlgorithm.All)
            {
                string? value = headers[S3ChecksumAlgorithm.HeaderName(algorithm)];
                if (value == null) continue;
                count++;
                request.ChecksumAlgorithm = algorithm;
                request.Checksum = value.Trim();
            }
            if (count > 1) throw new InvalidChecksumException("Expecting a single x-amz-checksum- header. Multiple checksum Types are not allowed.");

            string? typeHeader = headers[S3FlexibleChecksum.TypeHeader];
            if (typeHeader != null)
            {
                ChecksumTypeEnum type;
                if (!S3MultipartChecksum.TryParseType(typeHeader, out type))
                    throw new InvalidChecksumException("Value for " + S3FlexibleChecksum.TypeHeader + " header is invalid.");
                request.ChecksumType = type;
            }

            return request;
        }

        /// <summary>
        /// A listed part's checksum element for an algorithm, or null.
        /// </summary>
        private static string? PartChecksum(Part part, S3ChecksumAlgorithmEnum algorithm)
        {
            return algorithm switch
            {
                S3ChecksumAlgorithmEnum.Crc32 => part.ChecksumCRC32,
                S3ChecksumAlgorithmEnum.Crc32c => part.ChecksumCRC32C,
                S3ChecksumAlgorithmEnum.Crc64Nvme => part.ChecksumCRC64NVME,
                S3ChecksumAlgorithmEnum.Sha1 => part.ChecksumSHA1,
                S3ChecksumAlgorithmEnum.Sha256 => part.ChecksumSHA256,
                _ => null
            };
        }

        private static void SetPartChecksum(Part part, S3ChecksumAlgorithmEnum algorithm, string value)
        {
            switch (algorithm)
            {
                case S3ChecksumAlgorithmEnum.Crc32: part.ChecksumCRC32 = value; break;
                case S3ChecksumAlgorithmEnum.Crc32c: part.ChecksumCRC32C = value; break;
                case S3ChecksumAlgorithmEnum.Crc64Nvme: part.ChecksumCRC64NVME = value; break;
                case S3ChecksumAlgorithmEnum.Sha1: part.ChecksumSHA1 = value; break;
                case S3ChecksumAlgorithmEnum.Sha256: part.ChecksumSHA256 = value; break;
                default: break;
            }
        }

        private static void SetResultChecksum(CompleteMultipartUploadResult result, S3ChecksumAlgorithmEnum algorithm, string value)
        {
            switch (algorithm)
            {
                case S3ChecksumAlgorithmEnum.Crc32: result.ChecksumCRC32 = value; break;
                case S3ChecksumAlgorithmEnum.Crc32c: result.ChecksumCRC32C = value; break;
                case S3ChecksumAlgorithmEnum.Crc64Nvme: result.ChecksumCRC64NVME = value; break;
                case S3ChecksumAlgorithmEnum.Sha1: result.ChecksumSHA1 = value; break;
                case S3ChecksumAlgorithmEnum.Sha256: result.ChecksumSHA256 = value; break;
                default: break;
            }
        }

        private static S3ServerLibrary.S3Objects.ChecksumAlgorithmEnum ToLibraryAlgorithm(S3ChecksumAlgorithmEnum algorithm)
        {
            return algorithm switch
            {
                S3ChecksumAlgorithmEnum.Crc32c => S3ServerLibrary.S3Objects.ChecksumAlgorithmEnum.CRC32C,
                S3ChecksumAlgorithmEnum.Crc64Nvme => S3ServerLibrary.S3Objects.ChecksumAlgorithmEnum.CRC64NVME,
                S3ChecksumAlgorithmEnum.Sha1 => S3ServerLibrary.S3Objects.ChecksumAlgorithmEnum.SHA1,
                S3ChecksumAlgorithmEnum.Sha256 => S3ServerLibrary.S3Objects.ChecksumAlgorithmEnum.SHA256,
                _ => S3ServerLibrary.S3Objects.ChecksumAlgorithmEnum.CRC32
            };
        }

        #endregion
    }
}
