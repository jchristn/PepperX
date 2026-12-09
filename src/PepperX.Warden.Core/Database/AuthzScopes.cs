namespace PepperX.Warden.Core.Database
{
    /// <summary>
    /// Scopes of the authorization version counters (<c>authzversion.scope</c>): a tenant ID, or
    /// <see cref="Global"/> for records outside any tenant (accounts, administrators, built-in roles and permissions).
    /// </summary>
    public static class AuthzScopes
    {
        /// <summary>
        /// The global scope.
        /// </summary>
        public const string Global = "_global";
    }
}
