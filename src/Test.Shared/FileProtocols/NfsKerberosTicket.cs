namespace Test.Shared.FileProtocols
{
    using OpenNFS.Rpc.Security.Kerberos;

    /// <summary>
    /// A service ticket as its client holds it: the ticket, the session key inside it, and who it names.
    /// </summary>
    /// <param name="Ticket">Ticket.</param>
    /// <param name="SessionKey">Session key.</param>
    /// <param name="ClientRealm">Client realm.</param>
    /// <param name="ClientName">Client principal.</param>
    internal sealed record NfsKerberosTicket(KerberosTicket Ticket, KerberosKey SessionKey, string ClientRealm, KerberosPrincipalName ClientName);
}
