namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json;
    using Npgsql;
    using NpgsqlTypes;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Serialization;

    /// <summary>
    /// Row-to-model mapping and parameter helpers for the PostgreSQL provider. This type is thread-safe.
    /// </summary>
    public static class Converters
    {
        #region Private-Members

        private static readonly PepperXSerializer _Serializer = new PepperXSerializer();

        #endregion

        #region Public-Methods

        /// <summary>
        /// Ensure a DateTime is expressed in UTC kind for a timestamptz parameter.
        /// </summary>
        /// <param name="value">Input timestamp.</param>
        /// <returns>The timestamp with UTC kind.</returns>
        public static DateTime AsUtc(DateTime value)
        {
            if (value.Kind == DateTimeKind.Utc) return value;
            if (value.Kind == DateTimeKind.Local) return value.ToUniversalTime();
            return DateTime.SpecifyKind(value, DateTimeKind.Utc);
        }

        /// <summary>
        /// Create a jsonb parameter from a string dictionary.
        /// </summary>
        /// <param name="name">Parameter name.</param>
        /// <param name="value">Dictionary value.</param>
        /// <returns>An Npgsql jsonb parameter.</returns>
        public static NpgsqlParameter JsonbParam(string name, Dictionary<string, string> value)
        {
            string json = _Serializer.SerializeJson(value ?? new Dictionary<string, string>()) ?? "{}";
            return new NpgsqlParameter(name, NpgsqlDbType.Jsonb) { Value = json };
        }

        /// <summary>
        /// Create a bytea parameter. Member values of structured values always travel as bytea parameters,
        /// never interpolated into SQL text.
        /// </summary>
        /// <param name="name">Parameter name.</param>
        /// <param name="value">Bytes.</param>
        /// <returns>An Npgsql bytea parameter.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="value"/> is null.</exception>
        public static NpgsqlParameter ByteaParam(string name, byte[] value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            return new NpgsqlParameter(name, NpgsqlDbType.Bytea) { Value = value };
        }

        /// <summary>
        /// Create a nullable timestamptz parameter.
        /// </summary>
        /// <param name="name">Parameter name.</param>
        /// <param name="value">Timestamp, or null for SQL NULL.</param>
        /// <returns>An Npgsql timestamptz parameter.</returns>
        public static NpgsqlParameter TimestampParam(string name, DateTime? value)
        {
            return new NpgsqlParameter(name, NpgsqlDbType.TimestampTz) { Value = value.HasValue ? AsUtc(value.Value) : DBNull.Value };
        }

        /// <summary>
        /// Deserialize a jsonb string into a string dictionary.
        /// </summary>
        /// <param name="json">JSON text.</param>
        /// <returns>The dictionary, never null.</returns>
        public static Dictionary<string, string> DeserializeStringDict(string? json)
        {
            if (String.IsNullOrEmpty(json)) return new Dictionary<string, string>();
            return _Serializer.DeserializeJson<Dictionary<string, string>>(json) ?? new Dictionary<string, string>();
        }

        /// <summary>
        /// Read a container row.
        /// </summary>
        /// <param name="reader">Open reader positioned on a row.</param>
        /// <returns>The container.</returns>
        public static Container ReadContainer(NpgsqlDataReader reader)
        {
            if (reader == null) throw new ArgumentNullException(nameof(reader));

            Container container = new Container
            {
                Id = reader.GetString(reader.GetOrdinal("id")),
                Name = reader.GetString(reader.GetOrdinal("name")),
                Tags = DeserializeStringDict(reader.GetString(reader.GetOrdinal("tags"))),
                // Counters are bookkeeping: one that drifted below zero must not make the container unreadable.
                ObjectCount = Math.Max(0, reader.GetInt64(reader.GetOrdinal("object_count"))),
                TotalBytes = Math.Max(0, reader.GetInt64(reader.GetOrdinal("total_bytes"))),
                CreatedUtc = reader.GetDateTime(reader.GetOrdinal("created_utc")),
                LastUpdateUtc = reader.GetDateTime(reader.GetOrdinal("last_update_utc"))
            };

            if (HasColumn(reader, "policy_id"))
            {
                int policyOrdinal = reader.GetOrdinal("policy_id");
                container.ProtectionPolicyId = reader.IsDBNull(policyOrdinal) ? null : reader.GetString(policyOrdinal);
                container.Volatile = reader.GetBoolean(reader.GetOrdinal("volatile_storage"));
            }

            // RESP database index (migration v3); nullable. Guarded so a projection that omits it, or a
            // pre-migration read, leaves the model default (null) in place.
            if (HasColumn(reader, "resp_database_index"))
            {
                int respIndexOrdinal = reader.GetOrdinal("resp_database_index");
                container.RespDatabaseIndex = reader.IsDBNull(respIndexOrdinal) ? (int?)null : reader.GetInt32(respIndexOrdinal);
            }

            // Per-container multipart-upload expiry (migration v5); nullable, null meaning "inherit the
            // system-wide default". Guarded like the columns above so an omitting projection or pre-migration
            // read leaves the model default (null) in place.
            // Per-container default TTL (migration v6); nullable, null meaning "no default".
            if (HasColumn(reader, "default_ttl_seconds"))
            {
                int dttlOrdinal = reader.GetOrdinal("default_ttl_seconds");
                container.DefaultTtlSeconds = reader.IsDBNull(dttlOrdinal) ? (long?)null : reader.GetInt64(dttlOrdinal);
            }

            if (HasColumn(reader, "multipart_upload_expiry_days"))
            {
                int muedOrdinal = reader.GetOrdinal("multipart_upload_expiry_days");
                container.MultipartUploadExpiryDays = reader.IsDBNull(muedOrdinal) ? (int?)null : reader.GetInt32(muedOrdinal);
            }

            // Cache columns are present after migration v2. Guarded so a projection that omits them (or a
            // pre-migration read) leaves the model's defaults in place. Every value routes through the
            // clamped, null-safe setters on ContainerCacheSettings so a bad or legacy row is normalized
            // on read rather than propagated.
            if (HasColumn(reader, "cache_enabled"))
            {
                ContainerCacheSettings cache = new ContainerCacheSettings
                {
                    Enabled = reader.GetBoolean(reader.GetOrdinal("cache_enabled")),
                    Policy = ContainerCacheSettings.ParsePolicy(reader.GetString(reader.GetOrdinal("cache_policy"))),
                    MaxObjects = reader.GetInt32(reader.GetOrdinal("cache_max_objects")),
                    MaxMemoryBytes = reader.GetInt64(reader.GetOrdinal("cache_max_memory_bytes")),
                    EvictCount = reader.GetInt32(reader.GetOrdinal("cache_evict_count")),
                    MaxCacheableObjectBytes = reader.GetInt64(reader.GetOrdinal("cache_max_object_bytes"))
                };
                container.Cache = cache;
            }

            // Object versioning (migration v8). Guarded like the columns above; a pre-migration read or an omitting
            // projection leaves the model defaults (unversioned, no retention, zero counters).
            if (HasColumn(reader, "versioning_state"))
            {
                container.VersioningState = Enum.TryParse(reader.GetString(reader.GetOrdinal("versioning_state")), true, out ContainerVersioningStateEnum state)
                    ? state
                    : ContainerVersioningStateEnum.Unversioned;
            }
            if (HasColumn(reader, "noncurrent_version_expiration_days"))
            {
                int nvedOrdinal = reader.GetOrdinal("noncurrent_version_expiration_days");
                container.NoncurrentVersionExpirationDays = reader.IsDBNull(nvedOrdinal) ? (int?)null : reader.GetInt32(nvedOrdinal);
            }
            if (HasColumn(reader, "newer_noncurrent_versions"))
            {
                int nnvOrdinal = reader.GetOrdinal("newer_noncurrent_versions");
                container.NewerNoncurrentVersions = reader.IsDBNull(nnvOrdinal) ? (int?)null : reader.GetInt32(nnvOrdinal);
            }
            if (HasColumn(reader, "expired_object_delete_marker_cleanup"))
            {
                container.ExpiredObjectDeleteMarkerCleanup = reader.GetBoolean(reader.GetOrdinal("expired_object_delete_marker_cleanup"));
            }
            if (HasColumn(reader, "noncurrent_version_count"))
            {
                container.NoncurrentVersionCount = Math.Max(0, reader.GetInt64(reader.GetOrdinal("noncurrent_version_count")));
            }
            if (HasColumn(reader, "noncurrent_bytes"))
            {
                container.NoncurrentBytes = Math.Max(0, reader.GetInt64(reader.GetOrdinal("noncurrent_bytes")));
            }
            if (HasColumn(reader, "delete_marker_count"))
            {
                container.DeleteMarkerCount = Math.Max(0, reader.GetInt64(reader.GetOrdinal("delete_marker_count")));
            }

            // The unified storage model (migration v22): piece size, name case, and default attributes, projected together.
            int chunkOrdinal = Ordinal(reader, "piece_bytes");
            if (chunkOrdinal >= 0)
            {
                container.PieceBytes = reader.GetInt32(chunkOrdinal);
                container.NameCase = Enum.TryParse(reader.GetString(reader.GetOrdinal("name_case")), out NameCaseEnum nameCase) ? nameCase : NameCaseEnum.Sensitive;
                int duid = reader.GetOrdinal("default_uid");
                int dgid = reader.GetOrdinal("default_gid");
                int dfm = reader.GetOrdinal("default_file_mode");
                int ddm = reader.GetOrdinal("default_directory_mode");
                container.DefaultUid = reader.IsDBNull(duid) ? null : reader.GetInt64(duid);
                container.DefaultGid = reader.IsDBNull(dgid) ? null : reader.GetInt64(dgid);
                container.DefaultFileMode = reader.IsDBNull(dfm) ? null : reader.GetInt32(dfm);
                container.DefaultDirectoryMode = reader.IsDBNull(ddm) ? null : reader.GetInt32(ddm);
                container.RootObjectId = reader.GetInt64(reader.GetOrdinal("root_object_id"));
            }

            return container;
        }

        private static int Ordinal(NpgsqlDataReader reader, string columnName)
        {
            for (int i = 0; i < reader.FieldCount; i++)
            {
                if (String.Equals(reader.GetName(i), columnName, StringComparison.OrdinalIgnoreCase)) return i;
            }
            return -1;
        }

        private static bool HasColumn(NpgsqlDataReader reader, string columnName)
        {
            for (int i = 0; i < reader.FieldCount; i++)
            {
                if (String.Equals(reader.GetName(i), columnName, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>
        /// Read an extent row (without labels or tags, which are hydrated separately).
        /// </summary>
        /// <param name="reader">Open reader positioned on a row.</param>
        /// <returns>The extent.</returns>
        public static Extent ReadExtent(NpgsqlDataReader reader)
        {
            if (reader == null) throw new ArgumentNullException(nameof(reader));

            int contentTypeOrdinal = reader.GetOrdinal("content_type");

            Extent extent = new Extent
            {
                Id = reader.GetString(reader.GetOrdinal("id")),
                ContainerId = reader.GetString(reader.GetOrdinal("container_id")),
                Key = PostgresqlKeys.Read(reader, reader.GetOrdinal("object_key")),
                State = Enum.Parse<ExtentStateEnum>(reader.GetString(reader.GetOrdinal("state"))),
                SizeBytes = reader.GetInt64(reader.GetOrdinal("size_bytes")),
                Sha256 = reader.GetString(reader.GetOrdinal("sha256")),
                ContentType = reader.IsDBNull(contentTypeOrdinal) ? null : reader.GetString(contentTypeOrdinal),
                StorageDriver = Enum.Parse<StorageDriverTypeEnum>(reader.GetString(reader.GetOrdinal("storage_driver"))),
                StorageLocation = reader.GetString(reader.GetOrdinal("storage_location")),
                HasMetadataObject = reader.GetBoolean(reader.GetOrdinal("has_metadata_object")),
                CreatedUtc = reader.GetDateTime(reader.GetOrdinal("created_utc")),
                LastUpdateUtc = reader.GetDateTime(reader.GetOrdinal("last_update_utc"))
            };

            // Content MD5 and multipart ETag (migration v4); nullable. Guarded so a projection that omits
            // them, or a pre-migration read, leaves the model defaults (null) in place.
            if (HasColumn(reader, "md5"))
            {
                int md5Ordinal = reader.GetOrdinal("md5");
                extent.Md5 = reader.IsDBNull(md5Ordinal) ? null : reader.GetString(md5Ordinal);
            }
            // Absolute expiry (migration v6); nullable. Guarded like md5/etag.
            if (HasColumn(reader, "expires_utc"))
            {
                int expOrdinal = reader.GetOrdinal("expires_utc");
                extent.ExpiresUtc = reader.IsDBNull(expOrdinal) ? (DateTime?)null : DateTime.SpecifyKind(reader.GetDateTime(expOrdinal), DateTimeKind.Utc);
            }
            if (HasColumn(reader, "etag"))
            {
                int etagOrdinal = reader.GetOrdinal("etag");
                extent.Etag = reader.IsDBNull(etagOrdinal) ? null : reader.GetString(etagOrdinal);
            }

            // Native data type columns (migration v7). Guarded like the columns above; a row written before
            // v7 reads as a string at version 0.
            if (HasColumn(reader, "value_type"))
            {
                extent.ValueType = (ValueTypeEnum)reader.GetInt16(reader.GetOrdinal("value_type"));
            }
            if (HasColumn(reader, "version"))
            {
                extent.Version = reader.GetInt64(reader.GetOrdinal("version"));
            }
            if (HasColumn(reader, "member_count"))
            {
                extent.MemberCount = reader.GetInt64(reader.GetOrdinal("member_count"));
            }
            if (HasColumn(reader, "member_bytes"))
            {
                extent.MemberBytes = reader.GetInt64(reader.GetOrdinal("member_bytes"));
            }
            if (HasColumn(reader, "snapshot_utc"))
            {
                int snapOrdinal = reader.GetOrdinal("snapshot_utc");
                extent.SnapshotUtc = reader.IsDBNull(snapOrdinal) ? (DateTime?)null : DateTime.SpecifyKind(reader.GetDateTime(snapOrdinal), DateTimeKind.Utc);
            }
            if (HasColumn(reader, "encoding_hint"))
            {
                int hintOrdinal = reader.GetOrdinal("encoding_hint");
                extent.EncodingHint = reader.IsDBNull(hintOrdinal) ? null : reader.GetString(hintOrdinal);
            }

            // Extent references (D37, migration v7).
            if (HasColumn(reader, "source_extent_id"))
            {
                int sourceOrdinal = reader.GetOrdinal("source_extent_id");
                extent.SourceExtentId = reader.IsDBNull(sourceOrdinal) ? null : reader.GetString(sourceOrdinal);
            }
            if (HasColumn(reader, "file_extent_id"))
            {
                int fileOrdinal = reader.GetOrdinal("file_extent_id");
                extent.FileExtentId = reader.IsDBNull(fileOrdinal) ? null : reader.GetString(fileOrdinal);
            }

            // Object versioning (migration v8). Guarded like the columns above; a row written before v8 reads as the
            // null version with sequence 0.
            if (HasColumn(reader, "version_id"))
            {
                int vidOrdinal = reader.GetOrdinal("version_id");
                extent.VersionId = reader.IsDBNull(vidOrdinal) ? Constants.NullVersionId : reader.GetString(vidOrdinal);
            }
            if (HasColumn(reader, "version_seq"))
            {
                int seqOrdinal = reader.GetOrdinal("version_seq");
                extent.VersionSequence = reader.IsDBNull(seqOrdinal) ? 0 : Math.Max(0, reader.GetInt64(seqOrdinal));
            }
            if (HasColumn(reader, "is_delete_marker"))
            {
                extent.IsDeleteMarker = reader.GetBoolean(reader.GetOrdinal("is_delete_marker"));
            }
            if (HasColumn(reader, "share_denied"))
            {
                int deniedOrdinal = reader.GetOrdinal("share_denied");
                extent.ShareDenied = reader.IsDBNull(deniedOrdinal) ? 0 : reader.GetInt32(deniedOrdinal);
            }
            if (HasColumn(reader, "noncurrent_since_utc"))
            {
                int ncOrdinal = reader.GetOrdinal("noncurrent_since_utc");
                extent.NoncurrentSinceUtc = reader.IsDBNull(ncOrdinal) ? (DateTime?)null : DateTime.SpecifyKind(reader.GetDateTime(ncOrdinal), DateTimeKind.Utc);
            }

            // Object attributes (migration v9, S06): the scalar columns. User metadata and the part layout are child
            // rows, hydrated with the labels and tags. A row written before v9 reads with none.
            extent.Attributes = PostgresqlObjectAttributes.ReadColumns(reader, c => HasColumn(reader, c));

            // The unified storage model (migration 22), projected together.
            PostgresqlContentColumns.Read(reader, extent, Ordinal(reader, "object_id"));

            return extent;
        }

        /// <summary>
        /// Read a node row.
        /// </summary>
        /// <param name="reader">Open reader positioned on a row.</param>
        /// <returns>The node record.</returns>
        public static NodeRecord ReadNode(NpgsqlDataReader reader)
        {
            if (reader == null) throw new ArgumentNullException(nameof(reader));

            int hostnameOrdinal = reader.GetOrdinal("hostname");
            int storageOrdinal = reader.GetOrdinal("in_process_storage_node_id");

            return new NodeRecord
            {
                Id = reader.GetString(reader.GetOrdinal("id")),
                Hostname = reader.IsDBNull(hostnameOrdinal) ? null : reader.GetString(hostnameOrdinal),
                StartedUtc = reader.GetDateTime(reader.GetOrdinal("started_utc")),
                LastHeartbeatUtc = reader.GetDateTime(reader.GetOrdinal("last_heartbeat_utc")),
                CreatedUtc = reader.GetDateTime(reader.GetOrdinal("created_utc")),
                Version = reader.GetString(reader.GetOrdinal("version")),
                RunsBackgroundJobs = reader.GetBoolean(reader.GetOrdinal("runs_background_jobs")),
                Protocols = new List<string>(reader.GetFieldValue<string[]>(reader.GetOrdinal("protocols"))),
                Capabilities = HasColumn(reader, "capabilities") ? new List<string>(reader.GetFieldValue<string[]>(reader.GetOrdinal("capabilities"))) : new List<string>(),
                InProcessStorageNodeId = reader.IsDBNull(storageOrdinal) ? null : reader.GetString(storageOrdinal),
                StorageSettings = JsonSerializer.Deserialize<Dictionary<string, long>>(reader.GetString(reader.GetOrdinal("storage_settings"))) ?? new Dictionary<string, long>()
            };
        }

        /// <summary>
        /// Read a request history row.
        /// </summary>
        /// <param name="reader">Open reader positioned on a row.</param>
        /// <param name="includeBodies">Whether the query selected the body and header columns.</param>
        /// <returns>The request history entry.</returns>
        public static RequestHistoryEntry ReadRequestHistory(NpgsqlDataReader reader, bool includeBodies)
        {
            if (reader == null) throw new ArgumentNullException(nameof(reader));

            RequestHistoryEntry entry = new RequestHistoryEntry
            {
                Id = reader.GetString(reader.GetOrdinal("id")),
                Method = reader.GetString(reader.GetOrdinal("method")),
                Path = reader.GetString(reader.GetOrdinal("path")),
                Url = reader.GetString(reader.GetOrdinal("url")),
                StatusCode = reader.GetInt32(reader.GetOrdinal("status_code")),
                DurationMs = reader.GetDouble(reader.GetOrdinal("duration_ms")),
                RequestBodyBytes = reader.GetInt64(reader.GetOrdinal("request_body_bytes")),
                RequestBodyTruncated = reader.GetBoolean(reader.GetOrdinal("request_body_truncated")),
                ResponseBodyBytes = reader.GetInt64(reader.GetOrdinal("response_body_bytes")),
                ResponseBodyTruncated = reader.GetBoolean(reader.GetOrdinal("response_body_truncated")),
                CreatedUtc = reader.GetDateTime(reader.GetOrdinal("created_utc"))
            };

            int sourceIpOrdinal = reader.GetOrdinal("source_ip");
            entry.SourceIp = reader.IsDBNull(sourceIpOrdinal) ? null : reader.GetString(sourceIpOrdinal);

            int completedOrdinal = reader.GetOrdinal("completed_utc");
            entry.CompletedUtc = reader.IsDBNull(completedOrdinal) ? (DateTime?)null : reader.GetDateTime(completedOrdinal);

            if (includeBodies)
            {
                entry.RequestHeaders = DeserializeStringDict(reader.GetString(reader.GetOrdinal("request_headers")));
                entry.ResponseHeaders = DeserializeStringDict(reader.GetString(reader.GetOrdinal("response_headers")));

                int reqBodyOrdinal = reader.GetOrdinal("request_body");
                entry.RequestBody = reader.IsDBNull(reqBodyOrdinal) ? null : reader.GetString(reqBodyOrdinal);

                int respBodyOrdinal = reader.GetOrdinal("response_body");
                entry.ResponseBody = reader.IsDBNull(respBodyOrdinal) ? null : reader.GetString(respBodyOrdinal);
            }

            return entry;
        }

        /// <summary>
        /// Read a multipart upload row.
        /// </summary>
        /// <param name="reader">Open reader positioned on a row.</param>
        /// <returns>The multipart upload.</returns>
        public static MultipartUpload ReadMultipartUpload(NpgsqlDataReader reader)
        {
            if (reader == null) throw new ArgumentNullException(nameof(reader));

            int contentTypeOrdinal = reader.GetOrdinal("content_type");

            MultipartUpload upload = new MultipartUpload
            {
                Id = reader.GetString(reader.GetOrdinal("id")),
                ContainerId = reader.GetString(reader.GetOrdinal("container_id")),
                Key = reader.GetString(reader.GetOrdinal("object_key")),
                ContentType = reader.IsDBNull(contentTypeOrdinal) ? null : reader.GetString(contentTypeOrdinal),
                Tags = DeserializeStringDict(reader.GetString(reader.GetOrdinal("tags"))),
                InitiatedUtc = reader.GetDateTime(reader.GetOrdinal("initiated_utc")),
                ExpiresUtc = reader.GetDateTime(reader.GetOrdinal("expires_utc"))
            };

            // Requested object expiry (migration v6). Guarded so a projection that omits it leaves defaults.
            if (HasColumn(reader, "object_ttl_seconds"))
            {
                int ttlOrdinal = reader.GetOrdinal("object_ttl_seconds");
                upload.ObjectTtlSeconds = reader.IsDBNull(ttlOrdinal) ? (long?)null : reader.GetInt64(ttlOrdinal);
            }
            if (HasColumn(reader, "object_expires_utc"))
            {
                int expOrdinal = reader.GetOrdinal("object_expires_utc");
                upload.ObjectExpiresUtc = reader.IsDBNull(expOrdinal) ? (DateTime?)null : DateTime.SpecifyKind(reader.GetDateTime(expOrdinal), DateTimeKind.Utc);
            }
            if (HasColumn(reader, "object_no_expiry"))
            {
                upload.ObjectNoExpiry = reader.GetBoolean(reader.GetOrdinal("object_no_expiry"));
            }

            // What the completed object gets (migration v9, S06); user metadata is read separately.
            if (HasColumn(reader, "checksum_type"))
            {
                ObjectAttributes attributes = new ObjectAttributes
                {
                    ContentDisposition = NullableString(reader, "content_disposition"),
                    ContentEncoding = NullableString(reader, "content_encoding"),
                    ContentLanguage = NullableString(reader, "content_language"),
                    CacheControl = NullableString(reader, "cache_control"),
                    ExpiresHeader = NullableString(reader, "expires_header")
                };
                string? algorithm = NullableString(reader, "checksum_algorithm");
                if (algorithm != null && Enum.TryParse<ChecksumAlgorithmEnum>(algorithm, out ChecksumAlgorithmEnum parsedAlgorithm)) attributes.ChecksumAlgorithm = parsedAlgorithm;
                string? type = NullableString(reader, "checksum_type");
                if (type != null && Enum.TryParse<ChecksumTypeEnum>(type, out ChecksumTypeEnum parsedType)) attributes.ChecksumType = parsedType;
                upload.Attributes = ObjectAttributes.NullIfEmpty(attributes);
            }

            // The completed object's file attributes (migration v23, FP1.9).
            if (HasColumn(reader, "file_attributes"))
            {
                string? file = NullableString(reader, "file_attributes");
                if (!String.IsNullOrEmpty(file)) upload.FileAttributes = _Serializer.DeserializeJson<FileAttributes>(file);
            }

            return upload;
        }

        private static List<uint>? PieceCrcs(NpgsqlDataReader reader, int ordinal)
        {
            if (reader.IsDBNull(ordinal)) return null;
            int[] values = reader.GetFieldValue<int[]>(ordinal);
            List<uint> crcs = new List<uint>(values.Length);
            foreach (int value in values) crcs.Add(unchecked((uint)value));
            return crcs;
        }

        /// <summary>
        /// Read a multipart part row.
        /// </summary>
        /// <param name="reader">Open reader positioned on a row.</param>
        /// <returns>The multipart part.</returns>
        public static MultipartPart ReadMultipartPart(NpgsqlDataReader reader)
        {
            if (reader == null) throw new ArgumentNullException(nameof(reader));

            return new MultipartPart
            {
                Id = reader.GetString(reader.GetOrdinal("id")),
                UploadId = reader.GetString(reader.GetOrdinal("upload_id")),
                PartNumber = reader.GetInt32(reader.GetOrdinal("part_number")),
                SizeBytes = reader.GetInt64(reader.GetOrdinal("size_bytes")),
                Md5 = reader.GetString(reader.GetOrdinal("md5")),
                Sha256 = reader.GetString(reader.GetOrdinal("sha256")),
                StorageLocation = reader.GetString(reader.GetOrdinal("storage_location")),
                CreatedUtc = reader.GetDateTime(reader.GetOrdinal("created_utc")),
                // Migration v9 (S06); null for a part staged without a checksum.
                Checksum = HasColumn(reader, "checksum") ? NullableString(reader, "checksum") : null,
                // Migration 22 (FP1.1), used from FP2.6: the part's data extent and its piece checksums.
                ExtentId = HasColumn(reader, "extent_id") ? NullableString(reader, "extent_id") : null,
                PieceCrc32c = HasColumn(reader, "piece_crc32c") ? PieceCrcs(reader, reader.GetOrdinal("piece_crc32c")) : null
            };
        }

        private static string? NullableString(NpgsqlDataReader reader, string column)
        {
            int ordinal = reader.GetOrdinal(column);
            return reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
        }

        /// <summary>
        /// Escape a value for use in a LIKE pattern (escaping backslash, percent, and underscore).
        /// </summary>
        /// <param name="value">Value to escape.</param>
        /// <returns>The escaped value.</returns>
        public static string EscapeLike(string value)
        {
            if (String.IsNullOrEmpty(value)) return value ?? String.Empty;
            return value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
        }

        #endregion
    }
}
