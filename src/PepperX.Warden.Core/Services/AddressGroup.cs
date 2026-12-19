namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Net;
    using System.Net.Sockets;

    /// <summary>
    /// The addresses that count as one client in limits: whoever has one IPv6 address has all of its /64 network.
    /// </summary>
    internal static class AddressGroup
    {
        /// <summary>
        /// The group of an address.
        /// </summary>
        /// <param name="address">Address, or null.</param>
        /// <returns>An IPv4 address as it is, the /64 network of an IPv6 address, anything else unchanged.</returns>
        internal static string? Of(string? address)
        {
            IPAddress? parsed;
            if (!IPAddress.TryParse(address, out parsed)) return address;
            if (parsed.IsIPv4MappedToIPv6) parsed = parsed.MapToIPv4();
            if (parsed.AddressFamily != AddressFamily.InterNetworkV6) return parsed.ToString();
            byte[] bytes = parsed.GetAddressBytes();
            Array.Clear(bytes, 8, 8);
            return new IPAddress(bytes) + "/64";
        }
    }
}
