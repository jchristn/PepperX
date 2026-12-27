namespace PepperX.Core.Smb
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Server;
    using PepperX.Core.Database;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;
    using PepperX.Core.Security;
    using PepperX.Core.Settings;
    using SyslogLogging;

    /// <summary>
    /// SMB accounts of the controllers (archive/FILE_PROTOCOLS_PLAN.md F9, FP8.2): accounts from <c>Smb.Accounts</c> with their passwords in
    /// the environment, and accounts made over the API, kept in the database (Durable) or in memory (Memory) with their NT
    /// one-way function value encrypted by <see cref="SecretProtector"/> under the account key. Thread-safe.
    /// </summary>
    public sealed class SmbAccountService
    {
        #region Public-Members

        /// <summary>
        /// Accounts defined in settings.
        /// </summary>
        public int SettingsAccountCount
        {
            get
            {
                return _SettingsAccounts.Count;
            }
        }

        #endregion

        #region Private-Members

        private const string _Header = "[SmbAccountService] ";
        private const int _NtHashBytes = 16;
        private const int _GeneratedGroupLength = 4;
        private const int _GeneratedGroups = 4;
        private const string _GeneratedAlphabet = "abcdefghjkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789";

        private readonly IMetadataDatabaseDriver _Db;
        private readonly PepperXSettings _Settings;
        private readonly LoggingModule? _Logging;
        private readonly ConcurrentDictionary<string, SmbAccountIdentity> _SettingsAccounts = new ConcurrentDictionary<string, SmbAccountIdentity>(StringComparer.OrdinalIgnoreCase);
        private readonly DateTime _StartedUtc = DateTime.UtcNow;
        private SecretProtector? _Protector = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate. Call <see cref="InitializeAsync"/> before use.
        /// </summary>
        /// <param name="db">Metadata driver.</param>
        /// <param name="settings">Settings.</param>
        /// <param name="logging">Logging, or null.</param>
        public SmbAccountService(IMetadataDatabaseDriver db, PepperXSettings settings, LoggingModule? logging = null)
        {
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Logging = logging;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Load the account key and the settings accounts. A settings account with no password in the environment refuses the
        /// start (design/files/DX.md "Startup refusals").
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="InvalidOperationException">A settings account has no password, or <c>Smb.AccountKey</c> is not 32 bytes of base64.</exception>
        public async Task InitializeAsync(CancellationToken token = default)
        {
            _SettingsAccounts.Clear();
            foreach (SmbAccountSetting account in _Settings.Smb.Accounts)
            {
                string variable = SmbSettings.PasswordVariable(account.Name);
                string? password = Environment.GetEnvironmentVariable(variable);
                if (String.IsNullOrEmpty(password))
                    throw new InvalidOperationException("Smb.Accounts lists '" + account.Name + "', but " + variable + " is not set. Set it, or remove the account.");
                _SettingsAccounts[account.Name] = new SmbAccountIdentity(account.Name, account.Uid, account.Gid, new List<long>(account.Groups), OpenCifsServerCredential.ComputeNtHash(password), false);
            }

            byte[] key;
            if (!String.IsNullOrWhiteSpace(_Settings.Smb.AccountKey))
            {
                key = DecodeKey(_Settings.Smb.AccountKey, "Smb.AccountKey");
            }
            else
            {
                string candidate = Convert.ToBase64String(RandomNumberGenerator.GetBytes(SecretProtector.KeyBytes));
                string stored = await Methods.EnsureAccountKeyAsync(candidate, token).ConfigureAwait(false);
                key = DecodeKey(stored, "the stored SMB account key");
                if (_Settings.Smb.Enabled && _Db.DatabaseType != DatabaseTypeEnum.Memory)
                    _Logging?.Warn(_Header + "Smb.AccountKey is not set, so SMB account secrets are encrypted with a key kept in the database. Set Smb.AccountKey (or PEPPERX_SMB_ACCOUNT_KEY) on every controller to keep it out of the database.");
            }
            _Protector = new SecretProtector(key);
        }

        /// <summary>
        /// List accounts, settings accounts first among equal names, ordered by name ignoring case.
        /// </summary>
        /// <param name="query">Query, or null for the first 100.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The page.</returns>
        public async Task<EnumerationResult<SmbAccount>> EnumerateAsync(SmbAccountQuery? query, CancellationToken token = default)
        {
            query ??= new SmbAccountQuery();
            List<SmbAccount> all = new List<SmbAccount>();
            if (query.Source == null || query.Source == SmbAccountSourceEnum.Settings)
            {
                foreach (SmbAccountIdentity identity in _SettingsAccounts.Values) all.Add(FromSettings(identity));
            }
            if (query.Source == null || query.Source == SmbAccountSourceEnum.Api)
            {
                foreach (SmbAccountRecord record in await Methods.ListAccountsAsync(token).ConfigureAwait(false))
                {
                    if (!_SettingsAccounts.ContainsKey(record.Name)) all.Add(FromRecord(record));
                }
            }
            return SmbPaging.Page(all, account => account.Name, query);
        }

        /// <summary>
        /// One account.
        /// </summary>
        /// <param name="name">Name, ignoring case.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The account.</returns>
        /// <exception cref="PepperXException">NotFound.</exception>
        public async Task<SmbAccount> ReadAsync(string name, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(name)) throw new ArgumentException("The account name is required.");
            if (_SettingsAccounts.TryGetValue(name, out SmbAccountIdentity? identity)) return FromSettings(identity);
            SmbAccountRecord record = await Methods.ReadAccountAsync(name, token).ConfigureAwait(false) ?? throw NotFound(name);
            return FromRecord(record);
        }

        /// <summary>
        /// Whether an account exists (either source).
        /// </summary>
        /// <param name="name">Name, ignoring case.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when it exists.</returns>
        public async Task<bool> ExistsAsync(string name, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(name)) return false;
            if (_SettingsAccounts.ContainsKey(name)) return true;
            return await Methods.ReadAccountAsync(name, token).ConfigureAwait(false) != null;
        }

        /// <summary>
        /// Create an API account.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The account.</returns>
        public async Task<SmbAccount> CreateAsync(SmbAccountRequest request, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            string name = request.Name ?? throw Field("Name is required.", "Name");
            if (!SmbSettings.IsValidAccountName(name)) throw Field("Name '" + name + "' is not valid. Use 1 to 32 of letters, digits, '.', '_', and '-'.", "Name");
            if (_SettingsAccounts.ContainsKey(name)) throw new PepperXException(ApiErrorEnum.Conflict, 409, "Account '" + name + "' is defined in Smb.Accounts. Change it in pepperx.json or the environment and restart.");
            DateTime now = DateTime.UtcNow;
            SmbAccountRecord record = new SmbAccountRecord { Name = name, CreatedUtc = now, LastUpdateUtc = now };
            Apply(record, request);
            if (request.Password != null)
            {
                RequirePassword(request.Password);
                record.EncryptedNtHash = Protect(OpenCifsServerCredential.ComputeNtHash(request.Password));
                record.PasswordSetUtc = now;
            }
            try
            {
                await Methods.CreateAccountAsync(record, token).ConfigureAwait(false);
            }
            catch (InvalidOperationException ex)
            {
                throw new PepperXException(ApiErrorEnum.Conflict, 409, ex.Message, ex);
            }
            _Logging?.Info(_Header + "account " + name + " created (uid " + record.Uid + ", gid " + record.Gid + ")");
            return FromRecord(record);
        }

        /// <summary>
        /// Replace an API account's IDs and groups. The password is kept.
        /// </summary>
        /// <param name="name">Name in the path.</param>
        /// <param name="request">Request; <c>Password</c> must be null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The account.</returns>
        public async Task<SmbAccount> UpdateAsync(string name, SmbAccountRequest request, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            RequireApiAccount(name);
            if (request.Name != null && !String.Equals(request.Name, name, StringComparison.OrdinalIgnoreCase))
                throw Field("Name '" + request.Name + "' differs from the account in the path, '" + name + "'. Accounts cannot be renamed; create a new one.", "Name");
            if (request.Password != null) throw Field("Change a password with PUT /v1.0/admin/smb/accounts/" + name + "/password.", "Password");
            SmbAccountRecord record = await Methods.ReadAccountAsync(name, token).ConfigureAwait(false) ?? throw NotFound(name);
            Apply(record, request);
            record.LastUpdateUtc = DateTime.UtcNow;
            if (!await Methods.UpdateAccountAsync(record, token).ConfigureAwait(false)) throw NotFound(name);
            return FromRecord(record);
        }

        /// <summary>
        /// Delete an API account. Shares that list it keep the name, which no longer signs in.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task DeleteAsync(string name, CancellationToken token = default)
        {
            RequireApiAccount(name);
            if (!await Methods.DeleteAccountAsync(name, token).ConfigureAwait(false)) throw NotFound(name);
            _Logging?.Info(_Header + "account " + name + " deleted");
        }

        /// <summary>
        /// Set or generate an API account's password.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The result, with the password when it was generated.</returns>
        public async Task<SmbAccountPasswordResult> SetPasswordAsync(string name, SmbAccountPasswordRequest request, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            RequireApiAccount(name);
            if (request.Generate == (request.Password != null)) throw Field("Give Password, or Generate: true, not both.", "Password");
            string password = request.Generate ? Generate() : request.Password!;
            RequirePassword(password);
            SmbAccountRecord record = await Methods.ReadAccountAsync(name, token).ConfigureAwait(false) ?? throw NotFound(name);
            DateTime now = DateTime.UtcNow;
            record.EncryptedNtHash = Protect(OpenCifsServerCredential.ComputeNtHash(password));
            record.PasswordSetUtc = now;
            record.LastUpdateUtc = now;
            if (!await Methods.UpdateAccountAsync(record, token).ConfigureAwait(false)) throw NotFound(name);
            _Logging?.Info(_Header + "password of account " + record.Name + " set");
            return new SmbAccountPasswordResult { Name = record.Name, Password = request.Generate ? password : null, PasswordSetUtc = now };
        }

        /// <summary>
        /// The identity of an account for signing in and for file ownership, or null when there is no such account.
        /// </summary>
        /// <param name="name">User name the client sent, ignoring case.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Identity, or null.</returns>
        public async Task<SmbAccountIdentity?> FindAsync(string name, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(name)) return null;
            if (_SettingsAccounts.TryGetValue(name, out SmbAccountIdentity? identity)) return identity;
            SmbAccountRecord? record = await Methods.ReadAccountAsync(name, token).ConfigureAwait(false);
            if (record == null) return null;
            byte[]? hash = null;
            if (record.EncryptedNtHash != null)
            {
                if (!Protector.TryUnprotectBytes(record.EncryptedNtHash, out hash) || hash == null || hash.Length != _NtHashBytes)
                {
                    _Logging?.Warn(_Header + "the secret of account " + record.Name + " does not decrypt under the account key; is Smb.AccountKey the same on every controller?");
                    hash = null;
                }
            }
            return new SmbAccountIdentity(record.Name, record.Uid, record.Gid, new List<long>(record.Groups), hash, false);
        }

        #endregion

        #region Private-Methods

        private ISmbMethods Methods
        {
            get
            {
                return _Db.Smb ?? throw new NotSupportedInModeException(_Db.DatabaseType == DatabaseTypeEnum.Memory ? ServerModeEnum.Memory : ServerModeEnum.Durable, "This database driver keeps no SMB accounts.");
            }
        }

        private SecretProtector Protector
        {
            get
            {
                return _Protector ?? throw new InvalidOperationException("SmbAccountService is not initialized.");
            }
        }

        private string Protect(byte[] hash)
        {
            return Protector.ProtectBytes(hash);
        }

        private static byte[] DecodeKey(string text, string what)
        {
            byte[] key;
            try
            {
                key = Convert.FromBase64String(text.Trim());
            }
            catch (FormatException)
            {
                throw new InvalidOperationException(what + " is not base64. Set it to 32 random bytes in base64, for example from 'openssl rand -base64 32'.");
            }
            if (key.Length != SecretProtector.KeyBytes)
                throw new InvalidOperationException(what + " is " + key.Length + " bytes; it must be " + SecretProtector.KeyBytes + " bytes in base64, for example from 'openssl rand -base64 32'.");
            return key;
        }

        private void RequireApiAccount(string name)
        {
            if (String.IsNullOrEmpty(name)) throw new ArgumentException("The account name is required.");
            if (_SettingsAccounts.ContainsKey(name))
                throw new PepperXException(ApiErrorEnum.Conflict, 409, "Account '" + name + "' is defined in Smb.Accounts. Change it in pepperx.json or the environment and restart.");
        }

        private void RequirePassword(string password)
        {
            int min = _Settings.Smb.MinAccountPasswordLength;
            if (password.Length < min) throw Field("The SMB password must be at least " + min + " characters.", "Password");
            if (password.Length > SmbSettings.MaxPasswordLength) throw Field("The SMB password must be at most " + SmbSettings.MaxPasswordLength + " characters.", "Password");
        }

        private string Generate()
        {
            int groups = Math.Max(_GeneratedGroups, (_Settings.Smb.MinAccountPasswordLength + _GeneratedGroupLength) / (_GeneratedGroupLength + 1) + 1);
            StringBuilder text = new StringBuilder();
            for (int g = 0; g < groups; g++)
            {
                if (g > 0) text.Append('-');
                for (int i = 0; i < _GeneratedGroupLength; i++) text.Append(_GeneratedAlphabet[RandomNumberGenerator.GetInt32(_GeneratedAlphabet.Length)]);
            }
            return text.ToString();
        }

        private static void Apply(SmbAccountRecord record, SmbAccountRequest request)
        {
            record.Uid = Id(request.Uid, "Uid") ?? SmbSettings.DefaultNobodyId;
            record.Gid = Id(request.Gid, "Gid") ?? SmbSettings.DefaultNobodyId;
            List<long> groups = new List<long>();
            if (request.Groups != null)
            {
                if (request.Groups.Count > SmbSettings.MaxAccountGroups) throw Field("Groups lists " + request.Groups.Count + " groups; the most is " + SmbSettings.MaxAccountGroups + ".", "Groups");
                foreach (long group in request.Groups)
                {
                    Id(group, "Groups");
                    if (!groups.Contains(group)) groups.Add(group);
                }
            }
            record.Groups = groups;
        }

        private static long? Id(long? value, string field)
        {
            if (value.HasValue && (value.Value < 0 || value.Value > FilesSettings.MaxPosixId))
                throw Field(field + " must be 0 to " + FilesSettings.MaxPosixId + ".", field);
            return value;
        }

        private SmbAccount FromSettings(SmbAccountIdentity identity)
        {
            return new SmbAccount
            {
                Name = identity.Name,
                Uid = identity.Uid,
                Gid = identity.Gid,
                Groups = new List<long>(identity.Groups),
                HasPassword = true,
                PasswordSetUtc = null,
                Source = SmbAccountSourceEnum.Settings,
                CreatedUtc = _StartedUtc,
                LastUpdateUtc = _StartedUtc
            };
        }

        private static SmbAccount FromRecord(SmbAccountRecord record)
        {
            return new SmbAccount
            {
                Name = record.Name,
                Uid = record.Uid,
                Gid = record.Gid,
                Groups = new List<long>(record.Groups),
                HasPassword = record.EncryptedNtHash != null,
                PasswordSetUtc = record.PasswordSetUtc,
                Source = SmbAccountSourceEnum.Api,
                CreatedUtc = record.CreatedUtc,
                LastUpdateUtc = record.LastUpdateUtc
            };
        }

        private static PepperXException NotFound(string name)
        {
            return new PepperXException(ApiErrorEnum.NotFound, 404, "SMB account '" + name + "' does not exist.");
        }

        private static FileSystemException Field(string message, string field)
        {
            return new FileSystemException(ApiErrorEnum.BadRequest, 400, message, new Dictionary<string, object> { { "Field", field } });
        }

        #endregion
    }
}
