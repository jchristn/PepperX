namespace PepperX.Core.DataTypes.Rdb
{
    /// <summary>
    /// The opcodes that annotate each item of a module value (<c>RDB_MODULE_OPCODE_*</c>).
    /// </summary>
    public enum RdbModuleOpcodeEnum : byte
    {
        /// <summary>End of the value.</summary>
        Eof = 0,

        /// <summary>Signed integer (written as an RDB length).</summary>
        SignedInteger = 1,

        /// <summary>Unsigned integer (written as an RDB length).</summary>
        UnsignedInteger = 2,

        /// <summary>Single-precision float (4 bytes, little-endian).</summary>
        Float = 3,

        /// <summary>Double (8 bytes, little-endian).</summary>
        Double = 4,

        /// <summary>String (an RDB string).</summary>
        String = 5
    }
}
