namespace PepperX.Core.Settings
{
    using System;
    using System.Globalization;
    using PepperX.StorageNode.Core;

    /// <summary>
    /// One entry of <see cref="DistributedStorageSettings.Seeds"/>: a name or address where storage nodes answer.
    /// </summary>
    public sealed class StorageSeed
    {
        /// <summary>
        /// Scheme, <c>http</c> or <c>https</c>.
        /// </summary>
        public string Scheme { get; }

        /// <summary>
        /// Host name or address, without brackets.
        /// </summary>
        public string Host { get; }

        /// <summary>
        /// Port.
        /// </summary>
        public int Port { get; }

        private StorageSeed(string scheme, string host, int port)
        {
            Scheme = scheme;
            Host = host;
            Port = port;
        }

        /// <summary>
        /// Parse <c>host</c>, <c>host:port</c>, <c>http://host:port</c>, or <c>https://host:port</c>.
        /// </summary>
        /// <param name="text">Entry.</param>
        /// <returns>Seed.</returns>
        /// <exception cref="ArgumentException">The entry is none of these.</exception>
        public static StorageSeed Parse(string? text)
        {
            string entry = (text ?? String.Empty).Trim();
            string url = entry.Contains("://", StringComparison.Ordinal) ? entry : "http://" + entry;
            bool valid = Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
                && (uri.Scheme == "http" || uri.Scheme == "https")
                && uri.Host.Length > 0 && uri.UserInfo.Length == 0 && uri.AbsolutePath == "/" && uri.Query.Length == 0 && uri.Fragment.Length == 0
                && Uri.CheckHostName(uri.DnsSafeHost) != UriHostNameType.Unknown;
            if (!valid) throw new ArgumentException("Storage.Distributed.Seeds: '" + entry + "' is not valid; use host, host:port, http://host:port, or https://host:port.");
            // The default port of the scheme is not the one of a storage node, so a port counts only when it is written.
            int port = HasPort(url) ? uri!.Port : StorageNodeConstants.DefaultPort;
            return new StorageSeed(uri!.Scheme, uri.DnsSafeHost, port);
        }

        /// <inheritdoc />
        public override string ToString()
        {
            return Scheme + "://" + (Host.Contains(':') ? "[" + Host + "]" : Host) + ":" + Port.ToString(CultureInfo.InvariantCulture);
        }

        private static bool HasPort(string url)
        {
            string authority = url.Substring(url.IndexOf("://", StringComparison.Ordinal) + 3).TrimEnd('/');
            int colon = authority.LastIndexOf(':');
            return colon > authority.LastIndexOf(']') && colon >= 0 && colon < authority.Length - 1;
        }
    }
}
