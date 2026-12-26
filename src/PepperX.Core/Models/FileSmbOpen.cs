namespace PepperX.Core.Models
{
    using System;
    using System.Text.Json.Serialization;

    /// <summary>
    /// One SMB open of a file.
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public class FileSmbOpen
    {
        #region Public-Members

        /// <summary>
        /// The open.
        /// </summary>
        public string OpenId { get; set; } = String.Empty;

        /// <summary>
        /// The instance that has it.
        /// </summary>
        public string InstanceId { get; set; } = String.Empty;

        /// <summary>
        /// Granted access mask.
        /// </summary>
        public uint DesiredAccess { get; set; } = 0;

        /// <summary>
        /// What it shares: 1 read, 2 write, 4 delete.
        /// </summary>
        public uint ShareAccess { get; set; } = 0;

        /// <summary>
        /// An open of a folder.
        /// </summary>
        public bool IsDirectory { get; set; } = false;

        /// <summary>
        /// Oplock level.
        /// </summary>
        public int OplockLevel { get; set; } = 0;

        /// <summary>
        /// Client GUID.
        /// </summary>
        public string ClientGuid { get; set; } = String.Empty;

        /// <summary>
        /// Lease key, or null.
        /// </summary>
        public string? LeaseKey { get; set; } = null;

        /// <summary>
        /// Lease state.
        /// </summary>
        public uint LeaseState { get; set; } = 0;

        /// <summary>
        /// Its oplock or lease is being broken.
        /// </summary>
        public bool IsBreaking { get; set; } = false;

        /// <summary>
        /// Who opened the file, user and address, for the list of open files; at most 512 characters. Null in answers.
        /// </summary>
        public string? ClientName { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileSmbOpen()
        {
        }

        #endregion
    }
}
