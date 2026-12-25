namespace PepperX.Warden.Core.Kerberos
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    using System.Text;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// Reads the entries of an MIT keytab (format 0x0502, the one <c>ktutil</c> and <c>kadmin</c> write) without keeping any
    /// key, to check an upload and show what it holds. The NFS data plane reads the keys themselves with OpenNFS's
    /// keytab reader when it accepts tickets.
    /// </summary>
    public static class KeytabSummary
    {
        /// <summary>
        /// Largest keytab accepted, in bytes.
        /// </summary>
        public const int MaxBytes = 1048576;

        private const int _Version = 0x0502;

        /// <summary>
        /// The entries of a keytab.
        /// </summary>
        /// <param name="data">Keytab bytes.</param>
        /// <returns>One summary per key, in file order.</returns>
        /// <exception cref="FormatException">The bytes are not a 0x0502 keytab.</exception>
        public static List<KerberosKeytabEntry> Read(byte[] data)
        {
            ArgumentNullException.ThrowIfNull(data);
            if (data.Length > MaxBytes) throw new FormatException("The keytab is larger than " + MaxBytes + " bytes.");
            if (data.Length < 2 || BinaryPrimitives.ReadUInt16BigEndian(data) != _Version) throw new FormatException("Not an MIT keytab (format 0x0502).");
            List<KerberosKeytabEntry> entries = new List<KerberosKeytabEntry>();
            int offset = 2;
            while (offset < data.Length)
            {
                if (data.Length - offset < 4) throw new FormatException("The keytab ends inside an entry length.");
                int size = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(offset));
                offset += 4;
                if (size == 0) break;
                int length = size < 0 ? -size : size;
                if (length > data.Length - offset) throw new FormatException("A keytab entry runs past the end of the file.");
                if (size > 0) entries.Add(Entry(data.AsSpan(offset, length)));
                offset += length;
            }

            return entries;
        }

        /// <summary>
        /// The name of an encryption type (RFC 3961, RFC 3962, RFC 8009).
        /// </summary>
        /// <param name="type">Type number.</param>
        /// <returns>Its name, or <c>enctype-N</c>.</returns>
        public static string EncryptionTypeName(int type)
        {
            switch (type)
            {
                case 1: return "des-cbc-crc";
                case 3: return "des-cbc-md5";
                case 16: return "des3-cbc-sha1";
                case 17: return "aes128-cts-hmac-sha1-96";
                case 18: return "aes256-cts-hmac-sha1-96";
                case 19: return "aes128-cts-hmac-sha256-128";
                case 20: return "aes256-cts-hmac-sha384-192";
                case 23: return "arcfour-hmac";
                case 25: return "camellia128-cts-cmac";
                case 26: return "camellia256-cts-cmac";
                default: return "enctype-" + type;
            }
        }

        /// <summary>
        /// Whether Warden accepts tickets with keys of a type: the AES types only.
        /// </summary>
        /// <param name="type">Type number.</param>
        /// <returns>True for 17, 18, 19, and 20.</returns>
        public static bool Supported(int type)
        {
            return type >= 17 && type <= 20;
        }

        private static KerberosKeytabEntry Entry(ReadOnlySpan<byte> entry)
        {
            int offset = 0;
            int components = ReadUInt16(entry, ref offset);
            string realm = ReadString(entry, ref offset);
            List<string> names = new List<string>();
            for (int i = 0; i < components; i++) names.Add(ReadString(entry, ref offset));
            ReadUInt32(entry, ref offset);
            ReadUInt32(entry, ref offset);
            if (entry.Length - offset < 1) throw new FormatException("A keytab entry ends before its key version.");
            long version = entry[offset];
            offset += 1;
            int type = ReadUInt16(entry, ref offset);
            int keyLength = ReadUInt16(entry, ref offset);
            if (keyLength > entry.Length - offset) throw new FormatException("A keytab key runs past its entry.");
            offset += keyLength;
            if (entry.Length - offset >= 4)
            {
                uint wide = BinaryPrimitives.ReadUInt32BigEndian(entry.Slice(offset));
                if (wide != 0) version = wide;
            }

            KerberosKeytabEntry summary = new KerberosKeytabEntry();
            summary.Principal = String.Join("/", names) + "@" + realm;
            summary.KeyVersion = version;
            summary.EncryptionType = type;
            summary.EncryptionTypeName = EncryptionTypeName(type);
            summary.Supported = Supported(type);
            return summary;
        }

        private static int ReadUInt16(ReadOnlySpan<byte> data, ref int offset)
        {
            if (data.Length - offset < 2) throw new FormatException("A keytab entry is cut short.");
            int value = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(offset));
            offset += 2;
            return value;
        }

        private static uint ReadUInt32(ReadOnlySpan<byte> data, ref int offset)
        {
            if (data.Length - offset < 4) throw new FormatException("A keytab entry is cut short.");
            uint value = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(offset));
            offset += 4;
            return value;
        }

        private static string ReadString(ReadOnlySpan<byte> data, ref int offset)
        {
            int length = ReadUInt16(data, ref offset);
            if (length > data.Length - offset) throw new FormatException("A keytab name runs past its entry.");
            string value = Encoding.UTF8.GetString(data.Slice(offset, length));
            offset += length;
            return value;
        }
    }
}
