namespace PepperX.Server.Api.S3
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Globalization;
    using System.Linq;
    using System.Threading.Tasks;
    using System.Xml;
    using System.Xml.Linq;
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
    /// S3Server (through 8.2.1) has no CRC64NVME or <c>ChecksumType</c> in its <c>CompleteMultipartUpload</c>,
    /// <c>CompleteMultipartUploadResult</c>, <c>ListPartsResult</c>, and <c>Part</c> models, so
    /// <c>CompleteMultipartUpload</c> and <c>ListParts</c> are answered from the authenticated request handler: the body
    /// is read here, and the response is S3Server's XML with the checksum elements added.
    /// </summary>
    public sealed partial class S3ProtocolHandler
    {
        #region Private-Methods-Multipart-Checksums

        /// <summary>
        /// Answer <c>CompleteMultipartUpload</c> (conditional or not, S13.2) and <c>ListParts</c>. Returns true when the
        /// request was answered.
        /// </summary>
        private async Task<bool> HandleMultipartAsync(S3Context ctx)
        {
            Func<S3Context, Task<string>>? handler = ctx.Request.RequestType switch
            {
                S3RequestType.ObjectCompleteMultipartUpload => _CompleteMultipartUploadXml,
                S3RequestType.ObjectReadParts => _ReadPartsXml,
                _ => null
            };
            if (handler == null) return false;

            string xml = await handler(ctx).ConfigureAwait(false);
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "application/xml";
            await ctx.Response.Send(xml).ConfigureAwait(false);
            return true;
        }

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
        /// <c>CompleteMultipartUpload</c>: read the body (each part's number, ETag, and checksum element) and the
        /// whole-object checksum headers, complete the upload under the request's conditions (S13.2), and return the
        /// <c>CompleteMultipartUploadResult</c> XML with the object's checksum and its type.
        /// </summary>
        private async Task<string> CompleteMultipartUploadXmlAsync(S3Context ctx)
        {
            try
            {
                CompleteMultipartUploadRequest request = ParseCompleteRequest(ctx);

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

                XDocument document = ParseOwnXml(SerializationHelper.SerializeXml(completed));
                XElement root = document.Root!;
                if (result.ChecksumAlgorithm.HasValue && !String.IsNullOrEmpty(result.ChecksumValue))
                {
                    root.Add(new XElement(root.Name.Namespace + ChecksumElement(S3ChecksumAlgorithm.FromStored(result.ChecksumAlgorithm.Value)), result.ChecksumValue));
                    root.Add(new XElement(root.Name.Namespace + "ChecksumType", S3MultipartChecksum.TypeName(result.ChecksumType ?? ChecksumTypeEnum.FullObject)));
                }
                return Render(document);
            }
            catch (Exception ex)
            {
                throw S3ConditionalWrite.Map(ex, ctx.Request.Key);
            }
        }

        /// <summary>
        /// <c>ListParts</c>: S3Server's <c>ListPartsResult</c> with each part's checksum (<c>ChecksumCRC32</c> and the
        /// others) and, for an upload with a checksum algorithm, <c>ChecksumAlgorithm</c> and <c>ChecksumType</c>.
        /// </summary>
        private async Task<string> ReadPartsXmlAsync(S3Context ctx)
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

                Dictionary<int, string> checksums = new Dictionary<int, string>();
                foreach (MultipartPart part in page.Parts)
                {
                    result.Parts.Add(new Part
                    {
                        PartNumber = part.PartNumber,
                        ETag = "\"" + part.Md5 + "\"",
                        Size = part.SizeBytes > Int32.MaxValue ? Int32.MaxValue : (int)part.SizeBytes,
                        LastModified = part.CreatedUtc
                    });
                    if (algorithm != S3ChecksumAlgorithmEnum.None && !String.IsNullOrEmpty(part.Checksum)) checksums[part.PartNumber] = part.Checksum;
                }

                XDocument document = ParseOwnXml(SerializationHelper.SerializeXml(result));
                if (algorithm == S3ChecksumAlgorithmEnum.None) return Render(document);

                XElement root = document.Root!;
                XNamespace ns = root.Name.Namespace;
                string element = ChecksumElement(algorithm);
                foreach (XElement partElement in root.Elements().Where(e => e.Name.LocalName == "Part"))
                {
                    XElement? number = partElement.Elements().FirstOrDefault(e => e.Name.LocalName == "PartNumber");
                    int partNumber;
                    if (number == null || !Int32.TryParse(number.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out partNumber)) continue;
                    string? checksum;
                    if (checksums.TryGetValue(partNumber, out checksum)) partElement.Add(new XElement(ns + element, checksum));
                }

                root.Add(new XElement(ns + "ChecksumAlgorithm", S3ChecksumAlgorithm.Name(algorithm)));
                root.Add(new XElement(ns + "ChecksumType", S3MultipartChecksum.TypeName(upload.Attributes?.ChecksumType ?? S3MultipartChecksum.DefaultType(algorithm))));
                return Render(document);
            }
            catch (Exception ex)
            {
                throw S3ErrorMapper.Map(ex, ctx.Request.Key);
            }
        }

        /// <summary>
        /// The parts of a <c>CompleteMultipartUpload</c> body (number, ETag, and the one checksum element a part may
        /// carry), and the whole-object checksum and type headers. A body that is not the
        /// <c>CompleteMultipartUpload</c> document is <c>400 MalformedXML</c>, as S3Server answers it.
        /// </summary>
        private static CompleteMultipartUploadRequest ParseCompleteRequest(S3Context ctx)
        {
            CompleteMultipartUploadRequest request = new CompleteMultipartUploadRequest();
            XDocument document;
            try
            {
                document = XDocument.Parse((ctx.Request.DataAsString ?? String.Empty).TrimStart('﻿'));
            }
            catch (XmlException)
            {
                throw new S3Exception(new Error(ErrorCode.MalformedXML));
            }

            if (document.Root == null || document.Root.Name.LocalName != "CompleteMultipartUpload") throw new S3Exception(new Error(ErrorCode.MalformedXML));
            foreach (XElement partElement in document.Root.Elements().Where(e => e.Name.LocalName == "Part"))
            {
                int partNumber = 0;
                string etag = String.Empty;
                CompletedPart part = new CompletedPart();
                foreach (XElement child in partElement.Elements())
                {
                    string name = child.Name.LocalName;
                    if (name == "PartNumber")
                    {
                        if (!Int32.TryParse(child.Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out partNumber)) throw new S3Exception(new Error(ErrorCode.MalformedXML));
                    }
                    else if (name == "ETag")
                    {
                        etag = child.Value;
                    }
                    else if (name.StartsWith("Checksum", StringComparison.Ordinal) && name != "ChecksumType")
                    {
                        S3ChecksumAlgorithmEnum algorithm;
                        if (!S3ChecksumAlgorithm.TryParse(name.Substring("Checksum".Length), out algorithm)) continue;
                        if (part.ChecksumAlgorithm != S3ChecksumAlgorithmEnum.None && part.ChecksumAlgorithm != algorithm)
                            throw new InvalidChecksumException("Expecting a single checksum for part " + partNumber + ". Multiple checksum Types are not allowed.");
                        part.ChecksumAlgorithm = algorithm;
                        part.Checksum = child.Value.Trim();
                    }
                }

                part.PartNumber = partNumber;
                part.ETag = etag;
                request.Parts.Add(part);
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
        /// The XML element that carries an algorithm's checksum: <c>ChecksumCRC32</c>, <c>ChecksumCRC64NVME</c>, and so on.
        /// </summary>
        private static string ChecksumElement(S3ChecksumAlgorithmEnum algorithm)
        {
            return "Checksum" + S3ChecksumAlgorithm.Name(algorithm);
        }

        private static XDocument ParseOwnXml(string xml)
        {
            return XDocument.Parse(xml, LoadOptions.PreserveWhitespace);
        }

        private static string Render(XDocument document)
        {
            string body = document.Root!.ToString(SaveOptions.DisableFormatting);
            return "<?xml version=\"1.0\" encoding=\"utf-8\"?>" + body;
        }

        #endregion
    }
}
