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
        /// Read the sources of libraries, one at a time, so that a small payload cannot grow to any size at once.
        /// </summary>
        /// <param name="payload">Payload.</param>
        /// <param name="maxLength">Most bytes of one source.</param>
        /// <returns>Sources.</returns>
        /// <exception cref="CommandException">The payload is not valid, with Redis's text.</exception>
        internal static IEnumerable<byte[]> Decode(byte[] payload, int maxLength)
        {
            ArgumentNullException.ThrowIfNull(payload);
            if (!new RdbValueCodec().VerifyPayload(payload, out int _)) throw new CommandException(RdbValueCodec.VersionOrChecksumError);
            RdbReader reader = new RdbReader(payload.AsSpan(0, payload.Length - 10).ToArray());
            while (reader.Remaining > 0)
            {
                byte[]? source;
                long length;
                try
                {
                    byte type = reader.ReadByte();
                    if (type == _OldFunctionOpcode) throw new CommandException("ERR Pre-GA function format not supported");
                    if (type != _FunctionOpcode) throw new CommandException("ERR given type is not a function");
                    source = reader.ReadString(maxLength, out length);
                }
                catch (RdbFormatException)
                {
                    throw new CommandException("ERR Failed loading library data");
                }
                yield return source ?? throw FunctionService.TooLong(length, maxLength);
            }
        }

        #endregion
    }
}
