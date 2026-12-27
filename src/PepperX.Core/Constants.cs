namespace PepperX.Core
{
    /// <summary>
    /// Product-wide constant values: identity, identifier prefixes, content types, and protocol header names.
    /// These are fixed structural values. Tunable operational values belong in the settings classes.
    /// </summary>
    public static class Constants
    {
        #region Identity

        /// <summary>
        /// Objects of this size and more are never copied in place of being erasure coded, whatever the policy says, because a write has to hold them in memory to know their size.
        /// </summary>
        public const int MaxSmallObjectBytes = 16777216;

        /// <summary>
        /// Product name.
        /// </summary>
        public const string ProductName = "PepperX";

        /// <summary>
        /// Product version.
        /// </summary>
        public const string ProductVersion = "0.7.0";

        /// <summary>
        /// The capability a controller reports in its heartbeat when it reads every content form (inline content and piece
        /// lists, archive/FILE_PROTOCOLS_PLAN.md FP1.7). Multi-piece and inline content is written only once every live controller
        /// reports it.
        /// </summary>
        public const string CapabilityContentForms = "content-forms-1";

        /// <summary>
        /// The cluster feature recorded (once, for good) when every live controller and storage node understands content
        /// forms (FP1.7).
        /// </summary>
        public const string FeatureContentForms = "content-forms";

        /// <summary>
        /// The longest symbolic link target, in bytes, that a restore reads back to mark a restored link (PATH_MAX, 4096): a link
        /// is a string whose content is its target (archive/FILE_PROTOCOLS_PLAN.md FP4.6).
        /// </summary>
        public const int MaxSymlinkTargetBytes = 4096;

        #endregion

        #region Identifier-Prefixes

        /// <summary>
        /// Identifier prefix for containers.
        /// </summary>
        public const string ContainerIdPrefix = "ctr_";

        /// <summary>
        /// Identifier prefix for extents.
        /// </summary>
        public const string ExtentIdPrefix = "ext_";

        /// <summary>
        /// Identifier prefix for cluster nodes.
        /// </summary>
        public const string NodeIdPrefix = "nod_";

        /// <summary>
        /// Identifier prefix for read leases.
        /// </summary>
        public const string LeaseIdPrefix = "lse_";

        /// <summary>
        /// Prefix of an open handle a file protocol host records (archive/FILE_PROTOCOLS_PLAN.md F26).
        /// </summary>
        public const string HandleIdPrefix = "hdl_";

        /// <summary>
        /// Identifier prefix for request history entries.
        /// </summary>
        public const string RequestHistoryIdPrefix = "req_";

        /// <summary>
        /// Identifier prefix for S3 multipart uploads. This value is the opaque S3 UploadId.
        /// </summary>
        public const string MultipartUploadIdPrefix = "mpu_";

        /// <summary>
        /// Identifier prefix for S3 multipart upload parts.
        /// </summary>
        public const string MultipartPartIdPrefix = "mpp_";

        /// <summary>
        /// Object event identifier prefix.
        /// </summary>
        public const string EventIdPrefix = "evt_";

        /// <summary>
        /// Event subscription identifier prefix.
        /// </summary>
        public const string SubscriptionIdPrefix = "sub_";

        /// <summary>
        /// NFS export identifier prefix (FP7.2).
        /// </summary>
        public const string NfsExportIdPrefix = "nfx_";

        /// <summary>
        /// Backup identifier prefix.
        /// </summary>
        public const string BackupIdPrefix = "bkp_";

        /// <summary>
        /// Prefix of snapshot identifiers.
        /// </summary>
        public const string SnapshotIdPrefix = "snp_";

        /// <summary>
        /// Prefix of snapshot schedule identifiers.
        /// </summary>
        public const string SnapshotScheduleIdPrefix = "sch_";

        /// <summary>
        /// Protection policy identifier prefix.
        /// </summary>
        public const string ProtectionPolicyIdPrefix = "pol_";

        /// <summary>
        /// Storage job identifier prefix.
        /// </summary>
        public const string StorageJobIdPrefix = "job_";

        /// <summary>
        /// Job schedule identifier prefix (archive/FILE_PROTOCOLS_PLAN.md F27).
        /// </summary>
        public const string JobScheduleIdPrefix = "jsc_";

        /// <summary>
        /// Rebalance plan identifier prefix.
        /// </summary>
        public const string RebalancePlanIdPrefix = "rbp_";

        /// <summary>
        /// Rebalance move identifier prefix.
        /// </summary>
        public const string RebalanceMoveIdPrefix = "rbm_";

        /// <summary>
        /// Prefix for SMB share identifiers (archive/FILE_PROTOCOLS_PLAN.md FP8).
        /// </summary>
        public const string SmbShareIdPrefix = "shr_";

        /// <summary>
        /// Identifier of the protection policy that exists from the start.
        /// </summary>
        public const string DefaultProtectionPolicyId = "pol_default";

        /// <summary>
        /// Total length, including prefix, of generated identifiers.
        /// </summary>
        public const int IdLength = 24;

        #endregion

        #region Versioning

        /// <summary>
        /// The reserved version ID of a <c>null</c> version: every object written while its container was unversioned
        /// or suspended, as Amazon S3 names it. A generated version ID (<see cref="Helpers.VersionIdGenerator"/>) is
        /// never equal to it.
        /// </summary>
        public const string NullVersionId = "null";

        /// <summary>
        /// Length of a generated version ID (<see cref="Helpers.VersionIdGenerator"/>).
        /// </summary>
        public const int VersionIdLength = 32;

        #endregion

        #region Content-Types

        /// <summary>
        /// JSON content type.
        /// </summary>
        public const string JsonContentType = "application/json";

        /// <summary>
        /// Default binary content type applied when a caller does not specify one.
        /// </summary>
        public const string OctetStreamContentType = "application/octet-stream";

        #endregion

        #region Header-Names

        /// <summary>
        /// Request/response header carrying a comma-separated list of labels.
        /// </summary>
        public const string LabelsHeader = "x-pepperx-labels";

        /// <summary>
        /// Request/response header carrying URL-encoded key=value tag pairs.
        /// </summary>
        public const string TagsHeader = "x-pepperx-tags";

        /// <summary>
        /// Request/response header carrying a base64-encoded JSON metadata object.
        /// </summary>
        public const string ObjectHeader = "x-pepperx-object";

        /// <summary>
        /// Response header indicating a metadata object exists but was too large to inline as a header.
        /// </summary>
        public const string ObjectAvailableHeader = "x-pepperx-object-available";

        /// <summary>
        /// Response header carrying the extent identifier.
        /// </summary>
        public const string ExtentIdHeader = "x-pepperx-extent-id";

        /// <summary>
        /// Response header carrying the object ID (archive/FILE_PROTOCOLS_PLAN.md FP1.6, design/files/DX.md).
        /// </summary>
        public const string ObjectIdHeader = "x-pepperx-object-id";

        /// <summary>
        /// Request and response header carrying the object's permission bits, four octal digits (FP1.6).
        /// </summary>
        public const string FileModeHeader = "x-pepperx-file-mode";

        /// <summary>
        /// Request and response header carrying the object's owner (FP1.6).
        /// </summary>
        public const string FileUidHeader = "x-pepperx-file-uid";

        /// <summary>
        /// Request and response header carrying the object's group (FP1.6).
        /// </summary>
        public const string FileGidHeader = "x-pepperx-file-gid";

        /// <summary>
        /// Request and response header carrying the object's modification time, ISO 8601 UTC (FP1.6).
        /// </summary>
        public const string FileMtimeHeader = "x-pepperx-file-mtime";

        /// <summary>
        /// Response header carrying the object's change counter (FP1.6).
        /// </summary>
        public const string ChangeCounterHeader = "x-pepperx-change-counter";

        /// <summary>
        /// Response header of a filesystem range read: <c>true</c> when the read reached the end of the file (FP6).
        /// </summary>
        public const string FileEofHeader = "x-pepperx-eof";

        /// <summary>
        /// Request header of the filesystem routes that read, write, remove, and rename: the client whose own opens do not refuse
        /// the request with <c>ShareModeConflict</c>, or <see cref="FileClientEnforced"/> (FP6.7).
        /// </summary>
        public const string FileClientHeader = "x-pepperx-fs-client";

        /// <summary>
        /// Request header with the token of an instance of a server outside the cluster (<c>/v1.0/fs/state/instances</c>, FP9.8).
        /// </summary>
        public const string FileStateTokenHeader = "x-pepperx-state-token";

        /// <summary>
        /// Value of <see cref="FileClientHeader"/> from a caller that checks share modes itself when it opens files, as Warden's
        /// file protocol servers do.
        /// </summary>
        public const string FileClientEnforced = "*";

        /// <summary>
        /// Response header of a filesystem range read and write: the controller's write verifier (FP6).
        /// </summary>
        public const string WriteVerifierHeader = "x-pepperx-write-verifier";

        /// <summary>
        /// Response header carrying the payload SHA-256 (hex).
        /// </summary>
        public const string Sha256Header = "x-pepperx-sha256";

        /// <summary>
        /// Response header carrying the payload MD5 (hex). Absent for objects written before MD5 was recorded.
        /// </summary>
        public const string Md5Header = "x-pepperx-md5";

        /// <summary>
        /// Write request header carrying a time-to-live in whole seconds (greater than zero).
        /// </summary>
        public const string TtlSecondsHeader = "x-pepperx-ttl-seconds";

        /// <summary>
        /// Write request header carrying an absolute ISO 8601 UTC expiry; also the response header on reads
        /// and heads of an object that has an expiry.
        /// </summary>
        public const string ExpiresUtcHeader = "x-pepperx-expires-utc";

        /// <summary>
        /// Write request header that, when <c>true</c>, makes the object never expire even if its container has
        /// a default time-to-live.
        /// </summary>
        public const string NoExpiryHeader = "x-pepperx-no-expiry";

        /// <summary>
        /// Prefix of the REST request and response headers carrying an object's user metadata (S3_IMPROVEMENTS_PLAN.md
        /// S07): <c>x-pepperx-user-color: blue</c> is the user metadata entry <c>color</c>, the entry S3 names
        /// <c>x-amz-meta-color</c>. Names are lowercase.
        /// </summary>
        public const string UserMetadataHeaderPrefix = "x-pepperx-user-";

        /// <summary>
        /// S3 user-metadata name (sent as <c>x-amz-meta-pepperx-ttl-seconds</c>) carrying a time-to-live in
        /// whole seconds on PutObject and CreateMultipartUpload.
        /// </summary>
        public const string S3TtlSecondsMetadata = "x-amz-meta-pepperx-ttl-seconds";

        /// <summary>
        /// S3 user-metadata name (sent as <c>x-amz-meta-pepperx-expires-utc</c>) carrying an absolute ISO 8601
        /// UTC expiry on writes; also returned on GetObject and HeadObject when the object has an expiry.
        /// </summary>
        public const string S3ExpiresUtcMetadata = "x-amz-meta-pepperx-expires-utc";

        /// <summary>
        /// S3 user-metadata name (sent as <c>x-amz-meta-pepperx-no-expiry</c>) that, when <c>true</c>, makes
        /// the object never expire regardless of its bucket's default time-to-live.
        /// </summary>
        public const string S3NoExpiryMetadata = "x-amz-meta-pepperx-no-expiry";

        /// <summary>
        /// Content type of a structured value's JSON envelope (D12): returned by reads of a hash, list, set, sorted
        /// set, stream, or other structured value, and accepted by writes that create or replace one.
        /// </summary>
        public const string ValueEnvelopeContentType = "application/vnd.pepperx.value+json";

        /// <summary>
        /// Response header on REST object reads and heads carrying the value type (<c>String</c>, <c>Hash</c>, ...).
        /// </summary>
        public const string ValueTypeHeader = "x-pepperx-value-type";

        /// <summary>
        /// Response header on REST object reads and heads carrying a structured value's total member count.
        /// </summary>
        public const string MemberCountHeader = "x-pepperx-member-count";

        /// <summary>
        /// Response header on REST object reads and heads carrying the value's version, which a transaction's
        /// <c>Watch</c> list compares (D10).
        /// </summary>
        public const string VersionHeader = "x-pepperx-version";

        /// <summary>
        /// S3 user-metadata name (returned as <c>x-amz-meta-pepperx-value-type</c>) carrying the value type on
        /// GetObject and HeadObject.
        /// </summary>
        public const string S3ValueTypeMetadata = "x-amz-meta-pepperx-value-type";

        #endregion

        #region Banner

        /// <summary>
        /// ASCII console banner shown at server startup.
        /// </summary>
        public const string Logo =
            "\r\n" +
            "  ___                       __  __\r\n" +
            " | _ \\___ _ __ _ __  ___ _ _\\ \\/ /\r\n" +
            " |  _/ -_) '_ \\ '_ \\/ -_) '_|>  < \r\n" +
            " |_| \\___| .__/ .__/\\___|_| /_/\\_\\\r\n" +
            "         |_|  |_|                  \r\n";

        #endregion
    }
}
