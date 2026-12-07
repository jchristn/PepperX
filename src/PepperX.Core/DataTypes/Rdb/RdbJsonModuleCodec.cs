namespace PepperX.Core.DataTypes.Rdb
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.DataTypes.Json;

    /// <summary>
    /// The module value Redis 8.12.1 writes for JSON (<c>ReJSON-RL</c>), to and from the PepperX envelope.
    /// <para>
    /// RedisJSON 8.12 writes encoding version 4: one string item holding the document as CBOR
    /// (<see cref="RdbJsonCbor"/>), typed arrays included. Loading also accepts the older versions its
    /// <c>rdb_load</c> reads: 3 (the JSON text), 2 (the text, an unsigned count of search aux fields, and two strings
    /// when the count is not zero), and 0 (RedisJSON 1.x node tree). Version 1 and anything newer than 4 are refused.
    /// </para>
    /// <para>
    /// The envelope holds the document as text, so a typed array's element type is inferred again from its values when
    /// the document is stored (the same inference <c>JSON.SET</c> applies); arrays typed by <c>FPHA</c> or by edits
    /// keep their values and text but may be typed differently afterwards.
    /// </para>
    /// </summary>
    public static class RdbJsonModuleCodec
    {
        #region Public-Members

        /// <summary>
        /// The module type name.
        /// </summary>
        public static string TypeName => "ReJSON-RL";

        /// <summary>
        /// The encoding version Redis 8.12.1 writes.
        /// </summary>
        public static int EncodingVersion => 4;

        #endregion

        #region Private-Members

        private const ulong _NodeNull = 0x1;
        private const ulong _NodeString = 0x2;
        private const ulong _NodeNumber = 0x4;
        private const ulong _NodeInteger = 0x8;
        private const ulong _NodeBoolean = 0x10;
        private const ulong _NodeDict = 0x20;
        private const ulong _NodeArray = 0x40;
        private const ulong _NodeKeyVal = 0x80;

        private static readonly UTF8Encoding _Utf8 = new UTF8Encoding(false, true);

        #endregion

        #region Public-Methods

        /// <summary>
        /// Encode an envelope as Redis's module value.
        /// </summary>
        /// <param name="envelope">Envelope.</param>
        /// <returns>Module value.</returns>
        public static RdbModuleValue Encode(JsonEnvelope envelope)
        {
            if (envelope == null) throw new ArgumentNullException(nameof(envelope));
            JsonValue root = JsonDocumentCodec.Decode(envelope.Document);
            return Encode(root);
        }

        /// <summary>
        /// Encode a document tree as Redis's module value, keeping its arrays' storage types.
        /// </summary>
        /// <param name="root">Root value.</param>
        /// <returns>Module value.</returns>
        public static RdbModuleValue Encode(JsonValue root)
        {
            if (root == null) throw new ArgumentNullException(nameof(root));
            RdbModuleValue module = new RdbModuleValue { TypeName = TypeName, EncodingVersion = EncodingVersion };
            module.Items.Add(RdbModuleItem.FromBytes(RdbJsonCbor.Encode(root)));
            return module;
        }

        /// <summary>
        /// Decode Redis's module value.
        /// </summary>
        /// <param name="module">Module value.</param>
        /// <returns>Envelope.</returns>
        /// <exception cref="RdbFormatException">The value does not load.</exception>
        public static JsonEnvelope Decode(RdbModuleValue module)
        {
            return new JsonEnvelope { Document = JsonDocumentCodec.Encode(DecodeDocument(module)) };
        }

        /// <summary>
        /// Decode Redis's module value to a document tree (typed arrays keep the storage type the payload gave them).
        /// </summary>
        /// <param name="module">Module value.</param>
        /// <returns>Root value.</returns>
        /// <exception cref="RdbFormatException">The value does not load.</exception>
        public static JsonValue DecodeDocument(RdbModuleValue module)
        {
            if (module == null) throw new ArgumentNullException(nameof(module));
            if (!String.Equals(module.TypeName, TypeName, StringComparison.Ordinal)) throw new RdbFormatException("Not a JSON module value.");
            List<RdbModuleItem> items = module.Items;
            switch (module.EncodingVersion)
            {
                case 4:
                    if (items.Count != 1) throw new RdbFormatException("JSON: one item expected.");
                    return RdbJsonCbor.Decode(StringItem(items[0]));
                case 3:
                    if (items.Count != 1) throw new RdbFormatException("JSON: one item expected.");
                    return ParseText(StringItem(items[0]));
                case 2:
                    {
                        if (items.Count < 2) throw new RdbFormatException("JSON: missing items.");
                        byte[] text = StringItem(items[0]);
                        ulong aux = UnsignedItem(items[1]);
                        int expected = aux > 0 ? 4 : 2;
                        if (items.Count != expected) throw new RdbFormatException("JSON: unexpected items.");
                        if (aux > 0)
                        {
                            StringItem(items[2]);
                            StringItem(items[3]);
                        }
                        return ParseText(text);
                    }
                case 0:
                    {
                        int pos = 0;
                        JsonValue root = ReadNode(items, ref pos, 1);
                        if (pos != items.Count) throw new RdbFormatException("JSON: unexpected items.");
                        // RedisJSON serializes the tree to text and parses it again, so arrays get their storage types
                        // the way JSON.SET gives them.
                        return ParseText(JsonDocumentCodec.Encode(root));
                    }
                default:
                    throw new RdbFormatException("JSON: unsupported encoding version " + module.EncodingVersion + ".");
            }
        }

        #endregion

        #region Private-Methods

        private static byte[] StringItem(RdbModuleItem item)
        {
            if (item.Kind != RdbModuleOpcodeEnum.String) throw new RdbFormatException("JSON: a string item was expected.");
            return item.Bytes;
        }

        private static ulong UnsignedItem(RdbModuleItem item)
        {
            if (item.Kind != RdbModuleOpcodeEnum.UnsignedInteger) throw new RdbFormatException("JSON: an unsigned item was expected.");
            return unchecked((ulong)item.Integer);
        }

        private static double DoubleItem(RdbModuleItem item)
        {
            if (item.Kind != RdbModuleOpcodeEnum.Double) throw new RdbFormatException("JSON: a double item was expected.");
            return item.Double;
        }

        private static string Text(byte[] bytes)
        {
            try
            {
                return _Utf8.GetString(bytes);
            }
            catch (ArgumentException)
            {
                throw new RdbFormatException("JSON: invalid UTF-8.");
            }
        }

        private static JsonValue ParseText(byte[] text)
        {
            try
            {
                return JsonDocumentCodec.Decode(text);
            }
            catch (Exception e) when (!(e is RdbFormatException))
            {
                throw new RdbFormatException("JSON: the document does not parse (" + e.Message + ").");
            }
        }

        private static RdbModuleItem Take(List<RdbModuleItem> items, ref int pos)
        {
            if (pos >= items.Count) throw new RdbFormatException("JSON: truncated node tree.");
            return items[pos++];
        }

        private static JsonValue ReadNode(List<RdbModuleItem> items, ref int pos, int depth)
        {
            if (depth > 10000) throw new RdbFormatException("JSON: nesting too deep.");
            ulong type = UnsignedItem(Take(items, ref pos));
            switch (type)
            {
                case _NodeNull:
                    return JsonValue.Null();
                case _NodeBoolean:
                    {
                        byte[] b = StringItem(Take(items, ref pos));
                        if (b.Length == 0) throw new RdbFormatException("JSON: empty boolean.");
                        return JsonValue.FromBoolean(b[0] == (byte)'1');
                    }
                case _NodeInteger:
                    return JsonValue.FromInteger(unchecked((long)UnsignedItem(Take(items, ref pos))));
                case _NodeNumber:
                    {
                        double d = DoubleItem(Take(items, ref pos));
                        if (!Double.IsFinite(d)) throw new RdbFormatException("JSON: a number is not finite.");
                        return JsonValue.FromDouble(d);
                    }
                case _NodeString:
                    return JsonValue.FromString(Text(StringItem(Take(items, ref pos))));
                case _NodeDict:
                    {
                        ulong count = UnsignedItem(Take(items, ref pos));
                        JsonValue obj = JsonValue.NewObject();
                        for (ulong i = 0; i < count; i++)
                        {
                            if (UnsignedItem(Take(items, ref pos)) != _NodeKeyVal) throw new RdbFormatException("JSON: a key was expected.");
                            string key = Text(StringItem(Take(items, ref pos)));
                            obj.Object.Set(key, ReadNode(items, ref pos, depth + 1));
                        }
                        return obj;
                    }
                case _NodeArray:
                    {
                        ulong count = UnsignedItem(Take(items, ref pos));
                        JsonValue arr = JsonValue.NewArray();
                        for (ulong i = 0; i < count; i++) arr.Array.AddUntyped(ReadNode(items, ref pos, depth + 1));
                        return arr;
                    }
                default:
                    throw new RdbFormatException("JSON: unknown node type.");
            }
        }

        #endregion
    }
}
