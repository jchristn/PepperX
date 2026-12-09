namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;

    /// <summary>
    /// Accounts (system administrators only): protected accounts cannot be deleted or renamed; deleting an account
    /// deletes its tenants, administrators, and everything beneath them. Thread-safe.
    /// </summary>
    public class AccountService
    {
        private readonly DatabaseDriverBase _Database;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public AccountService(DatabaseDriverBase database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        /// <summary>
        /// Create an account.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <param name="isProtected">Whether the account is protected.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The account.</returns>
        /// <exception cref="IdentityRuleException">The name is invalid.</exception>
        public Task<Account> CreateAsync(string name, bool isProtected = false, CancellationToken token = default)
        {
            Account account = new Account();
            account.Name = IdentityRules.RequireName(name, "account");
            account.IsProtected = isProtected;
            return _Database.Accounts.CreateAsync(account, token);
        }

        /// <summary>
        /// Read an account.
        /// </summary>
        /// <param name="id">ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The account.</returns>
        /// <exception cref="IdentityRuleException">It does not exist.</exception>
        public async Task<Account> ReadAsync(string id, CancellationToken token = default)
        {
            return IdentityRules.Found(await _Database.Accounts.ReadAsync(id, token).ConfigureAwait(false), "Account");
        }

        /// <summary>
        /// Enumerate accounts.
        /// </summary>
        /// <param name="query">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page.</returns>
        public Task<EnumerationResult<Account>> EnumerateAsync(EnumerationQuery query, CancellationToken token = default)
        {
            return _Database.Accounts.EnumerateAsync(query, token);
        }

        /// <summary>
        /// Update an account's name and active flag.
        /// </summary>
        /// <param name="id">ID.</param>
        /// <param name="name">New name.</param>
        /// <param name="active">Active flag.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The account.</returns>
        /// <exception cref="IdentityRuleException">It does not exist, the name is invalid, or a protected account would
        /// be renamed.</exception>
        public async Task<Account> UpdateAsync(string id, string name, bool active, CancellationToken token = default)
        {
            Account existing = await ReadAsync(id, token).ConfigureAwait(false);
            string newName = IdentityRules.RequireName(name, "account");
            if (existing.IsProtected && !String.Equals(existing.Name, newName, StringComparison.Ordinal)) throw new IdentityRuleException(IdentityRuleEnum.Protected, "A protected account cannot be renamed.");
            existing.Name = newName;
            existing.Active = active;
            return IdentityRules.Found(await _Database.Accounts.UpdateAsync(existing, token).ConfigureAwait(false), "Account");
        }

        /// <summary>
        /// Delete an account and everything beneath it.
        /// </summary>
        /// <param name="id">ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        /// <exception cref="IdentityRuleException">It does not exist or is protected.</exception>
        public async Task DeleteAsync(string id, CancellationToken token = default)
        {
            Account existing = await ReadAsync(id, token).ConfigureAwait(false);
            if (existing.IsProtected) throw new IdentityRuleException(IdentityRuleEnum.Protected, "A protected account cannot be deleted.");
            await _Database.Accounts.DeleteAsync(id, token).ConfigureAwait(false);
        }
    }
}
