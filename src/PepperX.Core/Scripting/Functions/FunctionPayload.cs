namespace PepperX.Core.Scripting.Functions
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Rdb;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// The payload of <c>FUNCTION DUMP</c>: Redis's RDB record for each library, the RDB version, and a checksum.
    /// </summary>
    internal static class FunctionPayload
    {
        #region Private-Members

        private const byte _FunctionOpcode = 245;
        private const byte _OldFunctionOpcode = 246;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Write libraries.
        /// </summary>
        /// <param name="libraries">Libraries.</param>
        /// <returns>Payload.</returns>
        internal static byte[] Encode(IEnumerable<FunctionLibrary> libraries)
        {
            ArgumentNullException.ThrowIfNull(libraries);
            RdbWriter writer = new RdbWriter();
            foreach (FunctionLibrary library in libraries)
            {
                writer.WriteByte(_FunctionOpcode);
                writer.WriteString(library.Source);
            }
            return new RdbValueCodec().AppendFooter(writer.ToArray());
        }

        /// <summary>
        /// Read the sources of libraries.
        /// </summary>
        /// <param name="payload">Payload.</param>
        /// <returns>Sources.</returns>
        /// <exception cref="CommandException">The payload is not valid, with Redis's text.</exception>
        internal static List<byte[]> Decode(byte[] payload)
        {
            ArgumentNullException.ThrowIfNull(payload);
            if (!new RdbValueCodec().VerifyPayload(payload, out int _)) throw new CommandException(RdbValueCodec.VersionOrChecksumError);
            List<byte[]> sources = new List<byte[]>();
            RdbReader reader = new RdbReader(payload.AsSpan(0, payload.Length - 10).ToArray());
            try
            {
                while (reader.Remaining > 0)
                {
                    byte type = reader.ReadByte();
                    if (type == _OldFunctionOpcode) throw new CommandException("ERR Pre-GA function format not supported");
                    if (type != _FunctionOpcode) throw new CommandException("ERR given type is not a function");
                    sources.Add(reader.ReadString());
                }
            }
            catch (RdbFormatException)
            {
                throw new CommandException("ERR Failed loading library data");
            }
            return sources;
        }

        #endregion
    }
}
