namespace PepperX.Core.Helpers
{
    /// <summary>
    /// Generates PepperX application identifiers as K-sortable, prefixed strings.
    /// K-sortable ordering means identifiers sort in creation order, which enables
    /// keyset pagination on the identifier column.
    /// </summary>
    public static class IdGenerator
    {
        #region Private-Members

        private static readonly PrettyId.IdGenerator _Generator = new PrettyId.IdGenerator();
        private static readonly object _ExtentSync = new object();
        private static string _LastExtentId = System.String.Empty;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Generate a container identifier (prefix <c>ctr_</c>).
        /// </summary>
        /// <returns>Container identifier.</returns>
        public static string GenerateContainerId()
        {
            return _Generator.GenerateKSortable(Constants.ContainerIdPrefix, Constants.IdLength);
        }

        /// <summary>
        /// Generate an extent identifier (prefix <c>ext_</c>).
        /// </summary>
        /// <returns>Extent identifier.</returns>
        public static string GenerateExtentId()
        {
            // K-sortable ids order by millisecond, then by a random tail, so two ids from the same millisecond can
            // sort backwards. Extent ids order enumeration ("newest first" and keyset paging), and a Memory-mode
            // node creates many per millisecond, so ids from this process are kept strictly increasing: a draw
            // that does not sort after the last one becomes the last one's successor instead. (Redrawing until one
            // sorted higher, as before M21, took thousands of draws under the lock once the last tail was high,
            // and capped a Memory node at a few thousand new keys per second.) The successor never differs from an
            // earlier id of its run only in letter case, since an extent id names a file (see Successor).
            string drawn = _Generator.GenerateKSortable(Constants.ExtentIdPrefix, Constants.IdLength);
            lock (_ExtentSync)
            {
                string id = drawn;
                if (System.String.CompareOrdinal(id, _LastExtentId) <= 0)
                {
                    id = Successor(_LastExtentId) ?? RedrawAfter(_LastExtentId);
                }

                _LastExtentId = id;
                return id;
            }
        }

        /// <summary>
        /// Generate a backup identifier (prefix <c>bkp_</c>). K-sortable, so newer backups sort after older ones.
        /// </summary>
        /// <returns>Backup identifier.</returns>
        public static string GenerateBackupId()
        {
            return _Generator.GenerateKSortable(Constants.BackupIdPrefix, Constants.IdLength);
        }

        /// <summary>
        /// Generate a snapshot identifier (prefix <c>snp_</c>). K-sortable, so newer snapshots sort after older ones.
        /// </summary>
        /// <returns>Snapshot identifier.</returns>
        public static string GenerateSnapshotId()
        {
            return _Generator.GenerateKSortable(Constants.SnapshotIdPrefix, Constants.IdLength);
        }

        /// <summary>
        /// Generate an SMB share identifier (prefix <c>shr_</c>). K-sortable.
        /// </summary>
        /// <returns>Share identifier.</returns>
        public static string GenerateSmbShareId()
        {
            return _Generator.GenerateKSortable(Constants.SmbShareIdPrefix, Constants.IdLength);
        }

        /// <summary>
        /// Generate a snapshot schedule identifier (prefix <c>sch_</c>). K-sortable.
        /// </summary>
        /// <returns>Schedule identifier.</returns>
        public static string GenerateSnapshotScheduleId()
        {
            return _Generator.GenerateKSortable(Constants.SnapshotScheduleIdPrefix, Constants.IdLength);
        }

        /// <summary>
        /// Generate the identifier of a protection policy. K-sortable.
        /// </summary>
        /// <returns>Identifier.</returns>
        public static string GenerateProtectionPolicyId()
        {
            return _Generator.GenerateKSortable(Constants.ProtectionPolicyIdPrefix, Constants.IdLength);
        }

        /// <summary>
        /// Generate the identifier of a storage job. K-sortable.
        /// </summary>
        /// <returns>Identifier.</returns>
        public static string GenerateStorageJobId()
        {
            return _Generator.GenerateKSortable(Constants.StorageJobIdPrefix, Constants.IdLength);
        }

        /// <summary>
        /// Generate the identifier of a job of any kind (archive/FILE_PROTOCOLS_PLAN.md F27). K-sortable, prefix job_ like a storage job's.
        /// </summary>
        /// <returns>Identifier.</returns>
        public static string GenerateJobId()
        {
            return _Generator.GenerateKSortable(Constants.StorageJobIdPrefix, Constants.IdLength);
        }

        /// <summary>
        /// Generate the identifier of a job schedule. K-sortable.
        /// </summary>
        /// <returns>Identifier.</returns>
        public static string GenerateJobScheduleId()
        {
            return _Generator.GenerateKSortable(Constants.JobScheduleIdPrefix, Constants.IdLength);
        }

        /// <summary>
        /// Generate the identifier of a rebalance plan. K-sortable.
        /// </summary>
        /// <returns>Identifier.</returns>
        public static string GenerateRebalancePlanId()
        {
            return _Generator.GenerateKSortable(Constants.RebalancePlanIdPrefix, Constants.IdLength);
        }

        /// <summary>
        /// Generate the identifier of a move of a rebalance plan. K-sortable.
        /// </summary>
        /// <returns>Identifier.</returns>
        public static string GenerateRebalanceMoveId()
        {
            return _Generator.GenerateKSortable(Constants.RebalanceMoveIdPrefix, Constants.IdLength);
        }

        /// <summary>
        /// Generate a node identifier (prefix <c>nod_</c>).
        /// </summary>
        /// <returns>Node identifier.</returns>
        public static string GenerateNodeId()
        {
            return _Generator.GenerateKSortable(Constants.NodeIdPrefix, Constants.IdLength);
        }

        /// <summary>
        /// Generate a read lease identifier (prefix <c>lse_</c>).
        /// </summary>
        /// <returns>Read lease identifier.</returns>
        public static string GenerateLeaseId()
        {
            return _Generator.GenerateKSortable(Constants.LeaseIdPrefix, Constants.IdLength);
        }

        /// <summary>
        /// Generate the key of an open handle (prefix <c>hdl_</c>, archive/FILE_PROTOCOLS_PLAN.md F26).
        /// </summary>
        /// <returns>Handle key.</returns>
        public static string GenerateHandleId()
        {
            return _Generator.GenerateKSortable(Constants.HandleIdPrefix, Constants.IdLength);
        }

        /// <summary>
        /// Generate a request history entry identifier (prefix <c>req_</c>).
        /// </summary>
        /// <returns>Request history identifier.</returns>
        public static string GenerateRequestHistoryId()
        {
            return _Generator.GenerateKSortable(Constants.RequestHistoryIdPrefix, Constants.IdLength);
        }

        /// <summary>
        /// Generate an S3 multipart upload identifier (prefix <c>mpu_</c>). This value is returned to
        /// clients as the opaque S3 UploadId.
        /// </summary>
        /// <returns>Multipart upload identifier.</returns>
        public static string GenerateMultipartUploadId()
        {
            return _Generator.GenerateKSortable(Constants.MultipartUploadIdPrefix, Constants.IdLength);
        }

        /// <summary>
        /// Generate an S3 multipart upload part identifier (prefix <c>mpp_</c>).
        /// </summary>
        /// <returns>Multipart part identifier.</returns>
        public static string GenerateMultipartPartId()
        {
            return _Generator.GenerateKSortable(Constants.MultipartPartIdPrefix, Constants.IdLength);
        }


        /// <summary>
        /// Generate an object event identifier (prefix <c>evt_</c>).
        /// </summary>
        /// <returns>Event identifier.</returns>
        public static string GenerateEventId()
        {
            return _Generator.GenerateKSortable(Constants.EventIdPrefix, Constants.IdLength);
        }

        /// <summary>
        /// Generate an event subscription identifier (prefix <c>sub_</c>).
        /// </summary>
        /// <returns>Subscription identifier.</returns>
        public static string GenerateSubscriptionId()
        {
            return _Generator.GenerateKSortable(Constants.SubscriptionIdPrefix, Constants.IdLength);
        }

        /// <summary>
        /// Generate an NFS export identifier (prefix <c>nfx_</c>).
        /// </summary>
        /// <returns>NFS export identifier.</returns>
        public static string GenerateNfsExportId()
        {
            return _Generator.GenerateKSortable(Constants.NfsExportIdPrefix, Constants.IdLength);
        }

        #endregion

        #region Private-Methods

        private const string _UpperClass = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";
        private const string _LowerClass = "0123456789abcdefghijklmnopqrstuvwxyz";

        /// <summary>
        /// The next id after <paramref name="last"/> in ordinal order, with the same prefix and timestamp: the
        /// random tail (after the last underscore) incremented by one, each character within its own case class (a
        /// lowercase letter steps through <c>0-9a-z</c>, a digit or an uppercase letter through <c>0-9A-Z</c>), with a
        /// carry into the character on its left. Null when every tail character is at the top of its class, or the
        /// tail is not alphanumeric.
        /// </summary>
        /// <remarks>
        /// Stepping within the case class keeps a run of successors free of ids that differ only in letter case. A
        /// plain base-62 increment (<c>0-9A-Za-z</c>) went from <c>...F</c> through <c>...Z</c> and <c>...a</c> to
        /// <c>...f</c> in 32 steps, and 32 extent ids in one millisecond is an ordinary burst. An extent id names its
        /// file, and on a case-insensitive filesystem (macOS and Windows by default) <c>ext_..._xF.pxe</c> and
        /// <c>ext_..._xf.pxe</c> are one file: the second write replaced the first object's bytes, and when that write
        /// was abandoned (a lost conditional write) its cleanup deleted them. A character only moves from the
        /// lowercase class to the uppercase one (a carry resets it to <c>0</c>), never back, so where two ids of one run
        /// first differ they never hold the two cases of one letter.
        /// </remarks>
        internal static string? Successor(string last)
        {
            if (System.String.IsNullOrEmpty(last)) return null;
            int tail = last.LastIndexOf('_') + 1;
            if (tail <= 0 || tail >= last.Length) return null;
            char[] chars = last.ToCharArray();
            for (int i = chars.Length - 1; i >= tail; i--)
            {
                string digits = chars[i] >= 'a' && chars[i] <= 'z' ? _LowerClass : _UpperClass;
                int digit = digits.IndexOf(chars[i]);
                if (digit < 0) return null;
                if (digit < digits.Length - 1)
                {
                    chars[i] = digits[digit + 1];
                    return new string(chars);
                }
                chars[i] = digits[0];
            }
            return null;
        }

        private static string RedrawAfter(string last)
        {
            string id = _Generator.GenerateKSortable(Constants.ExtentIdPrefix, Constants.IdLength);
            for (int i = 0; i < 4096 && System.String.CompareOrdinal(id, last) <= 0; i++)
            {
                id = _Generator.GenerateKSortable(Constants.ExtentIdPrefix, Constants.IdLength);
            }
            return id;
        }

        #endregion
    }
}
