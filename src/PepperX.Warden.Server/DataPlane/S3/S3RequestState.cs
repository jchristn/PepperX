namespace PepperX.Warden.Server.DataPlane.S3
{
    using System;
    using System.Collections.Generic;
    using PepperX.Warden.Core.S3;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;

    /// <summary>
    /// What an S3 decision hands to its response transform and to request history (the decision <c>State</c>): the
    /// tenant and principal, the frontend path, the buckets the request touched (backend name to frontend name, for the
    /// outbound rewrite), and a pending create or delete to finish. Not thread-safe; one per request.
    /// </summary>
    public sealed class S3RequestState : RequestHistoryState
    {
        /// <summary>
        /// Operation name, or null when unsupported.
        /// </summary>
        public string? Operation { get; set; } = null;

        /// <summary>
        /// The bucket the path names, or null.
        /// </summary>
        public S3BucketMapping? Bucket { get; set; } = null;

        /// <summary>
        /// The request, for the audit record of a finished <c>CreateBucket</c> or <c>DeleteBucket</c>, or null.
        /// </summary>
        public RequestContext? Context { get; set; } = null;

        /// <summary>
        /// The request's <c>Origin</c> header, or null, for the CORS headers of the answer.
        /// </summary>
        public string? Origin { get; set; } = null;

        /// <summary>
        /// Whether <see cref="Bucket"/> is a <c>CreateBucket</c> reservation to finish.
        /// </summary>
        public bool PendingCreate { get; set; } = false;

        /// <summary>
        /// Whether <see cref="Bucket"/> is marked for deletion and the delete must be finished.
        /// </summary>
        public bool PendingDelete { get; set; } = false;

        /// <summary>
        /// Whether the response body carries bucket names or the owner that must be rewritten (lists, multipart
        /// results, ACLs).
        /// </summary>
        public bool RewritesBody { get; set; } = false;

        /// <summary>
        /// The tenant's name, the owner display name a response reports in place of the node's (Q6), or null.
        /// </summary>
        public string? OwnerName { get; set; } = null;

        /// <summary>
        /// Whether the request permanently deletes versions (<c>ObjectVersion:Delete</c> was authorized), so a successful
        /// answer is audited as <c>ObjectVersionDeleted</c> with the version IDs of <see cref="Context"/>.
        /// </summary>
        public bool VersionDelete { get; set; } = false;

        /// <summary>
        /// Whether the request was virtual-hosted (S17): its host named <see cref="Bucket"/>, so paths in the response
        /// (<c>Resource</c>, <c>Location</c>) leave the bucket out.
        /// </summary>
        public bool VirtualHosted { get; set; } = false;

        /// <summary>
        /// The scheme and <c>Host</c> the client sent the request to (<c>https://photos.s3.example.com</c>), or null, so an
        /// absolute <c>Location</c> in the response names Warden rather than the node (S01.4).
        /// </summary>
        public string? PublicOrigin { get; set; } = null;

        /// <summary>
        /// What the request asked for, for the S25 outcome counters (<c>warden_s3_*</c>), or null before it is classified.
        /// </summary>
        public S3OutcomeTelemetry? Outcomes { get; set; } = null;

        /// <summary>
        /// S19.3: the chunk signature check the request body filter (<see cref="S3ChunkSignatureFilter"/>) runs on a
        /// forwarded signed streaming upload, or null when the decision asked for no filter.
        /// </summary>
        public S3ChunkSignatureCheck? ChunkSignatures { get; set; } = null;

        /// <summary>
        /// The signed payload hash the request body filter (<see cref="S3PayloadHashFilter"/>) checks on a forwarded body
        /// that streamed past the decision hook, or null when the decision asked for no such check.
        /// </summary>
        public S3PayloadHashCheck? PayloadHash { get; set; } = null;

        /// <summary>
        /// Backend name to frontend name for every bucket the request touched. Never null.
        /// </summary>
        public Dictionary<string, string> Names { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>
        /// Record a bucket the request touched.
        /// </summary>
        /// <param name="mapping">Mapping.</param>
        public void Touch(S3BucketMapping mapping)
        {
            ArgumentNullException.ThrowIfNull(mapping);
            if (!String.IsNullOrEmpty(mapping.BackendName)) Names[mapping.BackendName] = mapping.Name;
        }
    }
}
