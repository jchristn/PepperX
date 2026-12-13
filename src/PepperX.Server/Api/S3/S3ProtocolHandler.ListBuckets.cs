namespace PepperX.Server.Api.S3
{
    using System;
    using System.Collections.Generic;
    using System.Threading.Tasks;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Models;
    using PepperX.Core.S3;
    using S3ServerLibrary;
    using S3ServerLibrary.S3Objects;

    /// <summary>
    /// <c>ListBuckets</c> (S04): every container, in name order (UTF-8 byte order, as Amazon S3 lists buckets), filtered
    /// by <c>prefix</c> and <c>bucket-region</c>, and paged by <c>max-buckets</c> with an opaque
    /// <c>continuation-token</c> (<see cref="S3BucketListing"/>). Without <c>max-buckets</c> every bucket is returned and
    /// no token is issued. S3Server has already refused a <c>max-buckets</c> outside 1 to 10,000
    /// (<c>400 InvalidArgument</c>). Each bucket carries <c>BucketRegion</c>, the configured <c>S3.Region</c>; a
    /// <c>bucket-region</c> naming another region lists nothing. A token this node did not issue is
    /// <c>400 InvalidArgument</c>, "The continuation token provided is incorrect".
    /// </summary>
    public sealed partial class S3ProtocolHandler
    {
        #region Private-Members

        private const int ListBucketsPageSize = 1000;

        #endregion

        #region Private-Methods-Service

        private async Task<ListAllMyBucketsResult> ListBucketsAsync(S3Context ctx)
        {
            try
            {
                string? after = null;
                string? sentToken = ctx.Request.ContinuationToken;
                if (sentToken != null)
                {
                    if (!S3BucketListing.TryDecodeToken(sentToken, String.Empty, out string resume))
                    {
                        Error invalid = new Error(ErrorCode.InvalidArgument);
                        invalid.Message = S3BucketListing.InvalidTokenMessage;
                        invalid.ArgumentName = S3BucketListing.ContinuationTokenArgument;
                        invalid.ArgumentValue = sentToken;
                        throw new S3Exception(invalid);
                    }

                    after = resume;
                }

                string? prefix = String.IsNullOrEmpty(ctx.Request.Prefix) ? null : ctx.Request.Prefix;
                int? maxBuckets = ctx.Request.MaxBuckets;
                List<Bucket> list = new List<Bucket>();
                bool more = false;

                if (S3BucketListing.RegionMatches(ctx.Request.BucketRegion, _Settings.Region))
                {
                    int limit = maxBuckets ?? Int32.MaxValue;
                    while (list.Count < limit)
                    {
                        EnumerationQuery query = new EnumerationQuery
                        {
                            MaxResults = Math.Min(ListBucketsPageSize, limit - list.Count),
                            Ordering = EnumerationOrderEnum.KeyAscending,
                            Prefix = prefix,
                            KeyAfter = after
                        };

                        EnumerationResult<Container> page = await _Db.Containers.EnumerateAsync(query, ctx.Http.Token).ConfigureAwait(false);
                        foreach (Container container in page.Objects)
                        {
                            Bucket bucket = new Bucket(container.Name, container.CreatedUtc);
                            bucket.BucketRegion = _Settings.Region;
                            list.Add(bucket);
                            after = container.Name;
                        }

                        if (page.EndOfResults || page.Objects.Count == 0) break;
                        if (list.Count >= limit) more = true;
                    }
                }

                ListAllMyBucketsResult result = new ListAllMyBucketsResult(_Owner, new Buckets(list));
                result.Prefix = prefix;
                if (more && maxBuckets != null && after != null) result.ContinuationToken = S3BucketListing.EncodeToken(String.Empty, after);
                return result;
            }
            catch (S3Exception)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw S3ErrorMapper.Map(ex);
            }
        }

        #endregion
    }
}
