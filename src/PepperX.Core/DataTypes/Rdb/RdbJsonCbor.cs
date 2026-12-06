namespace PepperX.Core.DataTypes.Rdb
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    using System.IO;
    using System.Text;
    using PepperX.Core.DataTypes.Json;

    /// <summary>
    /// The CBOR form RedisJSON 8.12 writes for a document (<c>ijson::cbor</c> through <c>ciborium</c>): definite
    /// lengths, minimal integer heads, each float in the narrowest of half, single, and double that holds it exactly,
    /// objects in key order, and typed (homogeneous) arrays as an RFC 8746 tag around their little-endian element
    /// bytes (bfloat16 uses the private tag 65536). Decoding accepts what <c>ciborium</c> reads into a value that
    /// <c>ijson</c> converts: indefinite lengths, non-minimal heads, <c>undefined</c> as null, and non-finite floats
    /// as null; byte strings outside a typed-array tag, other tags, non-text keys, other simple values, and integers
    /// below -2^63 are rejected.
    /// </summary>
    internal static class RdbJsonCbor
    {
        #region Private-Members

        private const int _MaxDepth = 10000;
        private const ulong _TagU8 = 64;
        private const ulong _TagU16 = 69;
        private const ulong _TagU32 = 70;
        private const ulong _TagU64 = 71;
        private const ulong _TagI8 = 72;
        private const ulong _TagI16 = 77;
        private const ulong _TagI32 = 78;
        private const ulong _TagI64 = 79;
        private const ulong _TagF16 = 84;
        private const ulong _TagF32 = 85;
        private const ulong _TagF64 = 86;
        private const ulong _TagBF16 = 0x10000;

        private static readonly UTF8Encoding _Utf8 = new UTF8Encoding(false, true);

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Encode a document.
        /// </summary>
        /// <param name="root">Root value.</param>
        /// <returns>CBOR bytes.</returns>
        internal static byte[] Encode(JsonValue root)
        {
            MemoryStream s = new MemoryStream();
            Write(s, root);
            return s.ToArray();
        }

        /// <summary>
        /// Decode a document.
        /// </summary>
        /// <param name="cbor">CBOR bytes (bytes after the first value are ignored, as <c>ciborium</c> does).</param>
        /// <returns>Root value.</returns>
        /// <exception cref="RdbFormatException">The bytes do not decode to a JSON value.</exception>
        internal static JsonValue Decode(byte[] cbor)
        {
            int pos = 0;
            return Read(cbor, ref pos, 0);
        }

        #endregion

        #region Private-Methods-Encode

        private static void Write(MemoryStream s, JsonValue v)
        {
            switch (v.Kind)
            {
                case JsonValueKindEnum.Null:
                    s.WriteByte(0xf6);
                    break;
                case JsonValueKindEnum.Boolean:
                    s.WriteByte(v.Boolean ? (byte)0xf5 : (byte)0xf4);
                    break;
                case JsonValueKindEnum.Integer:
                    if (v.Integer >= 0) Head(s, 0, (ulong)v.Integer);
                    else Head(s, 1, (ulong)(-1 - v.Integer));
                    break;
                case JsonValueKindEnum.Unsigned:
                    Head(s, 0, v.Unsigned);
                    break;
                case JsonValueKindEnum.Double:
                    WriteFloat(s, v.Double);
                    break;
                case JsonValueKindEnum.String:
                    {
                        byte[] b = Encoding.UTF8.GetBytes(v.String);
                        Head(s, 3, (ulong)b.Length);
                        s.Write(b, 0, b.Length);
                        break;
                    }
                case JsonValueKindEnum.Array:
                    WriteArray(s, v.Array);
                    break;
                case JsonValueKindEnum.Object:
                    {
                        JsonObject o = v.Object;
                        Head(s, 5, (ulong)o.Count);
                        for (int i = 0; i < o.Count; i++)
                        {
                            byte[] k = Encoding.UTF8.GetBytes(o.KeyAt(i));
                            Head(s, 3, (ulong)k.Length);
                            s.Write(k, 0, k.Length);
                            Write(s, o.ValueAt(i));
                        }
                        break;
                    }
            }
        }

        private static void WriteArray(MemoryStream s, JsonArray a)
        {
            if (a.Tag == JsonArrayTagEnum.Heterogeneous)
            {
                Head(s, 4, (ulong)a.Count);
                for (int i = 0; i < a.Count; i++) Write(s, a[i]);
                return;
            }

            int width = ElementBytes(a.Tag);
            byte[] data = new byte[width * a.Count];
            Span<byte> d = data;
            for (int i = 0; i < a.Count; i++)
            {
                JsonValue e = a[i];
                Span<byte> slot = d.Slice(i * width, width);
                switch (a.Tag)
                {
                    case JsonArrayTagEnum.I8:
                        slot[0] = unchecked((byte)(sbyte)IntegerOf(e));
                        break;
                    case JsonArrayTagEnum.U8:
                        slot[0] = unchecked((byte)IntegerOf(e));
                        break;
                    case JsonArrayTagEnum.I16:
                    case JsonArrayTagEnum.U16:
                        BinaryPrimitives.WriteUInt16LittleEndian(slot, unchecked((ushort)IntegerOf(e)));
                        break;
                    case JsonArrayTagEnum.I32:
                    case JsonArrayTagEnum.U32:
                        BinaryPrimitives.WriteUInt32LittleEndian(slot, unchecked((uint)IntegerOf(e)));
                        break;
                    case JsonArrayTagEnum.I64:
                        BinaryPrimitives.WriteInt64LittleEndian(slot, IntegerOf(e));
                        break;
                    case JsonArrayTagEnum.U64:
                        BinaryPrimitives.WriteUInt64LittleEndian(slot, e.Kind == JsonValueKindEnum.Unsigned ? e.Unsigned : unchecked((ulong)IntegerOf(e)));
                        break;
                    case JsonArrayTagEnum.F16:
                        BinaryPrimitives.WriteUInt16LittleEndian(slot, BitConverter.HalfToUInt16Bits((Half)e.ToDouble()));
                        break;
                    case JsonArrayTagEnum.BF16:
                        BinaryPrimitives.WriteUInt16LittleEndian(slot, (ushort)(BitConverter.SingleToUInt32Bits(JsonNumbers.BFloat16FromSingle((float)e.ToDouble())) >> 16));
                        break;
                    case JsonArrayTagEnum.F32:
                        BinaryPrimitives.WriteSingleLittleEndian(slot, (float)e.ToDouble());
                        break;
                    default:
                        BinaryPrimitives.WriteDoubleLittleEndian(slot, e.ToDouble());
                        break;
                }
            }

            Head(s, 6, TagOf(a.Tag));
            Head(s, 2, (ulong)data.Length);
            s.Write(data, 0, data.Length);
        }

        private static long IntegerOf(JsonValue e)
        {
            if (e.Kind == JsonValueKindEnum.Integer) return e.Integer;
            if (e.Kind == JsonValueKindEnum.Unsigned) return unchecked((long)e.Unsigned);
            return (long)e.ToDouble();
        }

        private static void WriteFloat(MemoryStream s, double d)
        {
            ulong bits = BitConverter.DoubleToUInt64Bits(d);
            Half h = (Half)d;
            if (BitConverter.DoubleToUInt64Bits((double)h) == bits)
            {
                ushort hb = BitConverter.HalfToUInt16Bits(h);
                s.WriteByte(0xf9);
                s.WriteByte((byte)(hb >> 8));
                s.WriteByte((byte)hb);
                return;
            }
            float f = (float)d;
            if (BitConverter.DoubleToUInt64Bits((double)f) == bits)
            {
                uint fb = BitConverter.SingleToUInt32Bits(f);
                s.WriteByte(0xfa);
                for (int i = 3; i >= 0; i--) s.WriteByte((byte)(fb >> (8 * i)));
                return;
            }
            s.WriteByte(0xfb);
            for (int i = 7; i >= 0; i--) s.WriteByte((byte)(bits >> (8 * i)));
        }

        private static void Head(MemoryStream s, int major, ulong value)
        {
            int m = major << 5;
            if (value < 24)
            {
                s.WriteByte((byte)(m | (int)value));
            }
            else if (value <= Byte.MaxValue)
            {
                s.WriteByte((byte)(m | 24));
                s.WriteByte((byte)value);
            }
            else if (value <= UInt16.MaxValue)
            {
                s.WriteByte((byte)(m | 25));
                s.WriteByte((byte)(value >> 8));
                s.WriteByte((byte)value);
            }
            else if (value <= UInt32.MaxValue)
            {
                s.WriteByte((byte)(m | 26));
                for (int i = 3; i >= 0; i--) s.WriteByte((byte)(value >> (8 * i)));
            }
            else
            {
                s.WriteByte((byte)(m | 27));
                for (int i = 7; i >= 0; i--) s.WriteByte((byte)(value >> (8 * i)));
            }
        }

        private static ulong TagOf(JsonArrayTagEnum tag)
        {
            switch (tag)
            {
                case JsonArrayTagEnum.I8: return _TagI8;
                case JsonArrayTagEnum.U8: return _TagU8;
                case JsonArrayTagEnum.I16: return _TagI16;
                case JsonArrayTagEnum.U16: return _TagU16;
                case JsonArrayTagEnum.I32: return _TagI32;
                case JsonArrayTagEnum.U32: return _TagU32;
                case JsonArrayTagEnum.I64: return _TagI64;
                case JsonArrayTagEnum.U64: return _TagU64;
                case JsonArrayTagEnum.F16: return _TagF16;
                case JsonArrayTagEnum.BF16: return _TagBF16;
                case JsonArrayTagEnum.F32: return _TagF32;
                default: return _TagF64;
            }
        }

        private static int ElementBytes(JsonArrayTagEnum tag)
        {
            switch (tag)
            {
                case JsonArrayTagEnum.I8:
                case JsonArrayTagEnum.U8:
                    return 1;
                case JsonArrayTagEnum.I16:
                case JsonArrayTagEnum.U16:
                case JsonArrayTagEnum.F16:
                case JsonArrayTagEnum.BF16:
                    return 2;
                case JsonArrayTagEnum.I32:
                case JsonArrayTagEnum.U32:
                case JsonArrayTagEnum.F32:
                    return 4;
                default:
                    return 8;
            }
        }

        #endregion

        #region Private-Methods-Decode

        private static RdbFormatException Bad(string message)
        {
            return new RdbFormatException("JSON CBOR: " + message);
        }

        private static byte Next(byte[] b, ref int pos)
        {
            if (pos >= b.Length) throw Bad("truncated");
            return b[pos++];
        }

        /// <summary>
        /// Read an item head: major type and argument; <paramref name="indefinite"/> for additional info 31.
        /// </summary>
        private static int ReadHead(byte[] b, ref int pos, out ulong value, out bool indefinite)
        {
            byte ib = Next(b, ref pos);
            int major = ib >> 5;
            int info = ib & 31;
            indefinite = false;
            value = 0;
            if (info < 24)
            {
                value = (ulong)info;
            }
            else if (info <= 27)
            {
                int n = 1 << (info - 24);
                for (int i = 0; i < n; i++) value = (value << 8) | Next(b, ref pos);
            }
            else if (info == 31)
            {
                indefinite = true;
            }
            else
            {
                throw Bad("reserved additional information");
            }
            return (major << 5) | info;
        }

        private static JsonValue Read(byte[] b, ref int pos, int depth)
        {
            if (depth > _MaxDepth) throw Bad("nesting too deep");
            ulong value;
            bool indefinite;
            int head = ReadHead(b, ref pos, out value, out indefinite);
            int major = head >> 5;
            int info = head & 31;
            switch (major)
            {
                case 0:
                    return JsonValue.FromUnsigned(value);
                case 1:
                    if (value > (ulong)Int64.MaxValue) throw Bad("integer below -2^63");
                    return JsonValue.FromInteger(-1 - (long)value);
                case 2:
                    throw Bad("byte string outside a typed array");
                case 3:
                    {
                        byte[] text = ReadString(b, ref pos, 3, value, indefinite);
                        try
                        {
                            return JsonValue.FromString(_Utf8.GetString(text));
                        }
                        catch (ArgumentException)
                        {
                            throw Bad("invalid UTF-8");
                        }
                    }
                case 4:
                    {
                        JsonValue arr = JsonValue.NewArray();
                        if (indefinite)
                        {
                            while (!AtBreak(b, ref pos)) arr.Array.AddUntyped(Read(b, ref pos, depth + 1));
                        }
                        else
                        {
                            for (ulong i = 0; i < value; i++) arr.Array.AddUntyped(Read(b, ref pos, depth + 1));
                        }
                        return arr;
                    }
                case 5:
                    {
                        JsonValue obj = JsonValue.NewObject();
                        if (indefinite)
                        {
                            while (!AtBreak(b, ref pos)) ReadPair(b, ref pos, obj.Object, depth);
                        }
                        else
                        {
                            for (ulong i = 0; i < value; i++) ReadPair(b, ref pos, obj.Object, depth);
                        }
                        return obj;
                    }
                case 6:
                    return ReadTyped(b, ref pos, value);
                default:
                    switch (info)
                    {
                        case 20: return JsonValue.FromBoolean(false);
                        case 21: return JsonValue.FromBoolean(true);
                        case 22:
                        case 23:
                            return JsonValue.Null();
                        case 25: return FloatValue((double)BitConverter.UInt16BitsToHalf((ushort)value));
                        case 26: return FloatValue((double)BitConverter.UInt32BitsToSingle((uint)value));
                        case 27: return FloatValue(BitConverter.UInt64BitsToDouble(value));
                        default: throw Bad("unsupported simple value");
                    }
            }
        }

        private static JsonValue FloatValue(double d)
        {
            return Double.IsFinite(d) ? JsonValue.FromDouble(d) : JsonValue.Null();
        }

        private static void ReadPair(byte[] b, ref int pos, JsonObject obj, int depth)
        {
            ulong value;
            bool indefinite;
            int head = ReadHead(b, ref pos, out value, out indefinite);
            if ((head >> 5) != 3) throw Bad("object key is not text");
            byte[] key = ReadString(b, ref pos, 3, value, indefinite);
            string k;
            try
            {
                k = _Utf8.GetString(key);
            }
            catch (ArgumentException)
            {
                throw Bad("invalid UTF-8");
            }
            obj.Set(k, Read(b, ref pos, depth + 1));
        }

        private static bool AtBreak(byte[] b, ref int pos)
        {
            if (pos >= b.Length) throw Bad("truncated");
            if (b[pos] != 0xff) return false;
            pos++;
            return true;
        }

        private static byte[] ReadString(byte[] b, ref int pos, int major, ulong length, bool indefinite)
        {
            if (!indefinite)
            {
                if (length > (ulong)(b.Length - pos)) throw Bad("truncated");
                byte[] r = new byte[(int)length];
                Buffer.BlockCopy(b, pos, r, 0, (int)length);
                pos += (int)length;
                return r;
            }
            List<byte> all = new List<byte>();
            while (!AtBreak(b, ref pos))
            {
                ulong n;
                bool ind;
                int head = ReadHead(b, ref pos, out n, out ind);
                if ((head >> 5) != major || ind) throw Bad("bad string chunk");
                all.AddRange(ReadString(b, ref pos, major, n, false));
            }
            return all.ToArray();
        }

        private static JsonValue ReadTyped(byte[] b, ref int pos, ulong tag)
        {
            ulong length;
            bool indefinite;
            int head = ReadHead(b, ref pos, out length, out indefinite);
            if ((head >> 5) != 2) throw Bad("tag without a byte string");
            byte[] data = ReadString(b, ref pos, 2, length, indefinite);
            JsonArrayTagEnum kind;
            switch (tag)
            {
                case _TagU8: kind = JsonArrayTagEnum.U8; break;
                case _TagI8: kind = JsonArrayTagEnum.I8; break;
                case _TagU16: kind = JsonArrayTagEnum.U16; break;
                case _TagI16: kind = JsonArrayTagEnum.I16; break;
                case _TagF16: kind = JsonArrayTagEnum.F16; break;
                case _TagBF16: kind = JsonArrayTagEnum.BF16; break;
                case _TagU32: kind = JsonArrayTagEnum.U32; break;
                case _TagI32: kind = JsonArrayTagEnum.I32; break;
                case _TagF32: kind = JsonArrayTagEnum.F32; break;
                case _TagU64: kind = JsonArrayTagEnum.U64; break;
                case _TagI64: kind = JsonArrayTagEnum.I64; break;
                case _TagF64: kind = JsonArrayTagEnum.F64; break;
                default: throw Bad("unknown tag");
            }
            int width = ElementBytes(kind);
            if (data.Length % width != 0) throw Bad("typed array length is not a multiple of its element size");
            int count = data.Length / width;
            List<JsonValue> items = new List<JsonValue>(count);
            bool finite = true;
            ReadOnlySpan<byte> d = data;
            for (int i = 0; i < count; i++)
            {
                ReadOnlySpan<byte> e = d.Slice(i * width, width);
                switch (kind)
                {
                    case JsonArrayTagEnum.U8: items.Add(JsonValue.FromInteger(e[0])); break;
                    case JsonArrayTagEnum.I8: items.Add(JsonValue.FromInteger((sbyte)e[0])); break;
                    case JsonArrayTagEnum.U16: items.Add(JsonValue.FromInteger(BinaryPrimitives.ReadUInt16LittleEndian(e))); break;
                    case JsonArrayTagEnum.I16: items.Add(JsonValue.FromInteger(BinaryPrimitives.ReadInt16LittleEndian(e))); break;
                    case JsonArrayTagEnum.U32: items.Add(JsonValue.FromInteger(BinaryPrimitives.ReadUInt32LittleEndian(e))); break;
                    case JsonArrayTagEnum.I32: items.Add(JsonValue.FromInteger(BinaryPrimitives.ReadInt32LittleEndian(e))); break;
                    case JsonArrayTagEnum.U64: items.Add(JsonValue.FromUnsigned(BinaryPrimitives.ReadUInt64LittleEndian(e))); break;
                    case JsonArrayTagEnum.I64: items.Add(JsonValue.FromInteger(BinaryPrimitives.ReadInt64LittleEndian(e))); break;
                    default:
                        {
                            double v;
                            if (kind == JsonArrayTagEnum.F16) v = (double)BitConverter.UInt16BitsToHalf(BinaryPrimitives.ReadUInt16LittleEndian(e));
                            else if (kind == JsonArrayTagEnum.BF16) v = (double)BitConverter.UInt32BitsToSingle((uint)BinaryPrimitives.ReadUInt16LittleEndian(e) << 16);
                            else if (kind == JsonArrayTagEnum.F32) v = (double)BinaryPrimitives.ReadSingleLittleEndian(e);
                            else v = BinaryPrimitives.ReadDoubleLittleEndian(e);
                            if (!Double.IsFinite(v)) finite = false;
                            items.Add(FloatValue(v));
                            break;
                        }
                }
            }

            JsonValue arr = JsonValue.NewArray();
            if (finite && count > 0) arr.Array.RestoreTag(kind);
            foreach (JsonValue item in items) arr.Array.AddUntyped(item);
            return arr;
        }

        #endregion
    }
}
