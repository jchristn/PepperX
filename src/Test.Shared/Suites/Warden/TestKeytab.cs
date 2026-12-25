namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Buffers.Binary;
    using System.IO;
    using System.Security.Cryptography;
    using System.Text;

    /// <summary>
    /// Writes MIT keytabs (format 0x0502) with random keys, for upload tests.
    /// </summary>
    public static class TestKeytab
    {
        /// <summary>
        /// Build a keytab.
        /// </summary>
        /// <param name="entries">Entries.</param>
        /// <returns>The keytab bytes.</returns>
        public static byte[] Build(params TestKeytabEntry[] entries)
        {
            using (MemoryStream stream = new MemoryStream())
            {
                stream.WriteByte(0x05);
                stream.WriteByte(0x02);
                foreach (TestKeytabEntry entry in entries)
                {
                    byte[] body = Entry(entry);
                    byte[] size = new byte[4];
                    BinaryPrimitives.WriteInt32BigEndian(size, body.Length);
                    stream.Write(size, 0, size.Length);
                    stream.Write(body, 0, body.Length);
                }

                return stream.ToArray();
            }
        }

        private static byte[] Entry(TestKeytabEntry entry)
        {
            using (MemoryStream stream = new MemoryStream())
            {
                string[] components = entry.Principal.Split('/');
                WriteUInt16(stream, components.Length);
                WriteString(stream, entry.Realm);
                foreach (string component in components) WriteString(stream, component);
                WriteUInt32(stream, 1);
                WriteUInt32(stream, (uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                stream.WriteByte((byte)(entry.KeyVersion & 0xFF));
                WriteUInt16(stream, entry.EncryptionType);
                int keyLength = entry.EncryptionType == 18 || entry.EncryptionType == 20 ? 32 : 16;
                WriteUInt16(stream, keyLength);
                byte[] key = RandomNumberGenerator.GetBytes(keyLength);
                stream.Write(key, 0, key.Length);
                WriteUInt32(stream, (uint)entry.KeyVersion);
                return stream.ToArray();
            }
        }

        private static void WriteUInt16(Stream stream, int value)
        {
            byte[] bytes = new byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(bytes, (ushort)value);
            stream.Write(bytes, 0, bytes.Length);
        }

        private static void WriteUInt32(Stream stream, uint value)
        {
            byte[] bytes = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
            stream.Write(bytes, 0, bytes.Length);
        }

        private static void WriteString(Stream stream, string value)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(value);
            WriteUInt16(stream, bytes.Length);
            stream.Write(bytes, 0, bytes.Length);
        }
    }
}
