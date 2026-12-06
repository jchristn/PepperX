namespace PepperX.Core.DataTypes.Json
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The elements of a JSON array with RedisJSON's (ijson) storage tag. Pushing into an empty array types it by
    /// the first element (integers by the narrowest of i8, u8, i16, u16, i32, u32, i64, u64; doubles by the
    /// narrowest exact one of f16, bf16, f32, f64); pushing a value that does not fit promotes the tag (floats
    /// widen, integers widen, mixing integers and floats or adding non-numbers makes it heterogeneous). Elements
    /// of a typed array are always exact for the tag, except where a write narrows them on purpose
    /// (<c>FPHA</c>, and <c>JSON.NUMINCRBY</c> on an element of a float array).
    /// </summary>
    public sealed class JsonArray
    {
        #region Public-Members

        /// <summary>
        /// Storage tag.
        /// </summary>
        public JsonArrayTagEnum Tag { get; private set; } = JsonArrayTagEnum.Heterogeneous;

        /// <summary>
        /// Element count.
        /// </summary>
        public int Count => _Items.Count;

        /// <summary>
        /// Element at a position.
        /// </summary>
        /// <param name="index">Position.</param>
        /// <returns>Element.</returns>
        public JsonValue this[int index] => _Items[index];

        /// <summary>
        /// True when the tag is a float type.
        /// </summary>
        public bool IsFloatTyped => IsFloat(Tag);

        #endregion

        #region Private-Members

        private readonly List<JsonValue> _Items = new List<JsonValue>();

        #endregion

        #region Public-Methods

        /// <summary>
        /// Append an element (ijson <c>push</c>).
        /// </summary>
        /// <param name="item">Element.</param>
        public void Add(JsonValue item)
        {
            if (item == null) throw new ArgumentNullException(nameof(item));
            Retag(item);
            _Items.Add(item);
        }

        /// <summary>
        /// Set the tag of an array read back from storage, where the tag was recorded beside the text (a tag depends
        /// on the array's history, so it cannot always be inferred from the values).
        /// </summary>
        /// <param name="tag">Recorded tag.</param>
        internal void RestoreTag(JsonArrayTagEnum tag)
        {
            Tag = tag;
        }

        /// <summary>
        /// Append without retyping (for arrays that are not documents, such as JSONPath literals and computed
        /// results, which RedisJSON holds as plain serde values).
        /// </summary>
        /// <param name="item">Element.</param>
        internal void AddUntyped(JsonValue item)
        {
            _Items.Add(item);
        }

        /// <summary>
        /// Insert an element (ijson <c>insert</c>, same typing as <see cref="Add"/>).
        /// </summary>
        /// <param name="index">Position (0 to Count).</param>
        /// <param name="item">Element.</param>
        public void Insert(int index, JsonValue item)
        {
            if (item == null) throw new ArgumentNullException(nameof(item));
            Retag(item);
            _Items.Insert(index, item);
        }

        /// <summary>
        /// Remove the element at a position (the tag is kept, even when the array becomes empty).
        /// </summary>
        /// <param name="index">Position.</param>
        /// <returns>The removed element.</returns>
        public JsonValue RemoveAt(int index)
        {
            JsonValue removed = _Items[index];
            _Items.RemoveAt(index);
            return removed;
        }

        /// <summary>
        /// Replace the element at a position. In a heterogeneous array the slot is overwritten; in a typed array the
        /// element is removed and the new one inserted, so the tag follows the new value (as RedisJSON does).
        /// </summary>
        /// <param name="index">Position.</param>
        /// <param name="item">New element.</param>
        public void Replace(int index, JsonValue item)
        {
            if (item == null) throw new ArgumentNullException(nameof(item));
            if (Tag == JsonArrayTagEnum.Heterogeneous)
            {
                _Items[index] = item;
                return;
            }
            _Items.RemoveAt(index);
            Insert(index, item);
        }

        /// <summary>
        /// Store a narrowed value into an element of a float-typed array without retyping (used by the number
        /// commands on typed arrays).
        /// </summary>
        /// <param name="index">Position.</param>
        /// <param name="value">Value exact for the tag.</param>
        public void StoreTypedDouble(int index, double value)
        {
            _Items[index] = JsonValue.FromDouble(value);
        }

        /// <summary>
        /// Keep only the elements in [start, start + count).
        /// </summary>
        /// <param name="start">First kept position.</param>
        /// <param name="count">Kept count.</param>
        public void Keep(int start, int count)
        {
            if (start + count < _Items.Count) _Items.RemoveRange(start + count, _Items.Count - start - count);
            if (start > 0) _Items.RemoveRange(0, start);
        }

        /// <summary>
        /// Remove every element (the tag is kept).
        /// </summary>
        public void Clear()
        {
            _Items.Clear();
        }

        /// <summary>
        /// Append with a <c>FPHA</c> float type (ijson <c>push_with_fp_type</c>): a number pushed into an empty
        /// array or one already of that type is narrowed to the type; anything else is a plain <see cref="Add"/>.
        /// </summary>
        /// <param name="item">Element.</param>
        /// <param name="type">Float type.</param>
        /// <returns>False when the number does not fit the type (out of range).</returns>
        public bool AddWithFloatType(JsonValue item, JsonFloatTypeEnum type)
        {
            if (item == null) throw new ArgumentNullException(nameof(item));
            JsonArrayTagEnum desired = TagOf(type);
            if (!item.IsNumber || (Tag != desired && _Items.Count > 0))
            {
                Add(item);
                return true;
            }
            double narrowed = JsonNumbers.NarrowLossy(item.ToDouble(), desired);
            if (!Double.IsFinite(narrowed)) return false;
            if (_Items.Count == 0) Tag = desired;
            _Items.Add(JsonValue.FromDouble(narrowed));
            return true;
        }

        /// <summary>
        /// A deep copy with the same tag.
        /// </summary>
        /// <returns>Copy.</returns>
        public JsonArray DeepClone()
        {
            JsonArray copy = new JsonArray();
            copy.Tag = Tag;
            foreach (JsonValue v in _Items) copy._Items.Add(v.DeepClone());
            return copy;
        }

        /// <summary>
        /// The array tag of a <c>FPHA</c> float type.
        /// </summary>
        /// <param name="type">Float type.</param>
        /// <returns>Tag.</returns>
        public static JsonArrayTagEnum TagOf(JsonFloatTypeEnum type)
        {
            switch (type)
            {
                case JsonFloatTypeEnum.BF16: return JsonArrayTagEnum.BF16;
                case JsonFloatTypeEnum.FP16: return JsonArrayTagEnum.F16;
                case JsonFloatTypeEnum.FP32: return JsonArrayTagEnum.F32;
                default: return JsonArrayTagEnum.F64;
            }
        }

        /// <summary>
        /// Whether a tag is a float type.
        /// </summary>
        /// <param name="tag">Tag.</param>
        /// <returns>True for f16, bf16, f32 and f64.</returns>
        public static bool IsFloat(JsonArrayTagEnum tag)
        {
            return tag == JsonArrayTagEnum.F16 || tag == JsonArrayTagEnum.BF16 || tag == JsonArrayTagEnum.F32 || tag == JsonArrayTagEnum.F64;
        }

        /// <summary>
        /// Whether a tag is an integer type.
        /// </summary>
        /// <param name="tag">Tag.</param>
        /// <returns>True for the eight integer tags.</returns>
        public static bool IsInteger(JsonArrayTagEnum tag)
        {
            return tag != JsonArrayTagEnum.Heterogeneous && !IsFloat(tag);
        }

        #endregion

        #region Private-Methods

        private void Retag(JsonValue item)
        {
            if (_Items.Count == 0)
            {
                JsonArrayTagEnum desired = FromValue(item);
                // ijson keeps the old tag when the first element is not a number (and would then panic on the typed
                // write); PepperX makes the array heterogeneous instead.
                Tag = desired;
                return;
            }
            if (Tag == JsonArrayTagEnum.Heterogeneous || CanPushDirectly(item, Tag)) return;
            Tag = Promote(Tag, FromValue(item));
        }

        private static JsonArrayTagEnum FromValue(JsonValue item)
        {
            if (item.Kind == JsonValueKindEnum.Double)
            {
                double d = item.Double;
                if (JsonNumbers.FitsHalf(d)) return JsonArrayTagEnum.F16;
                if (JsonNumbers.FitsBFloat16(d)) return JsonArrayTagEnum.BF16;
                if (JsonNumbers.FitsSingle(d)) return JsonArrayTagEnum.F32;
                return JsonArrayTagEnum.F64;
            }
            if (item.Kind == JsonValueKindEnum.Integer)
            {
                long v = item.Integer;
                if (v >= SByte.MinValue && v <= SByte.MaxValue) return JsonArrayTagEnum.I8;
                if (v >= 0 && v <= Byte.MaxValue) return JsonArrayTagEnum.U8;
                if (v >= Int16.MinValue && v <= Int16.MaxValue) return JsonArrayTagEnum.I16;
                if (v >= 0 && v <= UInt16.MaxValue) return JsonArrayTagEnum.U16;
                if (v >= Int32.MinValue && v <= Int32.MaxValue) return JsonArrayTagEnum.I32;
                if (v >= 0 && v <= UInt32.MaxValue) return JsonArrayTagEnum.U32;
                return JsonArrayTagEnum.I64;
            }
            if (item.Kind == JsonValueKindEnum.Unsigned) return JsonArrayTagEnum.U64;
            return JsonArrayTagEnum.Heterogeneous;
        }

        private static bool CanPushDirectly(JsonValue item, JsonArrayTagEnum tag)
        {
            if (!item.IsNumber) return false;
            if (IsFloat(tag))
            {
                if (item.Kind != JsonValueKindEnum.Double) return false;
                double d = item.Double;
                switch (tag)
                {
                    case JsonArrayTagEnum.F16: return JsonNumbers.FitsHalf(d);
                    case JsonArrayTagEnum.BF16: return JsonNumbers.FitsBFloat16(d);
                    case JsonArrayTagEnum.F32: return JsonNumbers.FitsSingle(d);
                    default: return true;
                }
            }
            if (item.Kind == JsonValueKindEnum.Double) return false;
            if (item.Kind == JsonValueKindEnum.Unsigned) return tag == JsonArrayTagEnum.U64;
            long v = item.Integer;
            switch (tag)
            {
                case JsonArrayTagEnum.I8: return v >= SByte.MinValue && v <= SByte.MaxValue;
                case JsonArrayTagEnum.U8: return v >= 0 && v <= Byte.MaxValue;
                case JsonArrayTagEnum.I16: return v >= Int16.MinValue && v <= Int16.MaxValue;
                case JsonArrayTagEnum.U16: return v >= 0 && v <= UInt16.MaxValue;
                case JsonArrayTagEnum.I32: return v >= Int32.MinValue && v <= Int32.MaxValue;
                case JsonArrayTagEnum.U32: return v >= 0 && v <= UInt32.MaxValue;
                case JsonArrayTagEnum.I64: return true;
                default: return v >= 0;
            }
        }

        private static bool IsSigned(JsonArrayTagEnum t)
        {
            return t == JsonArrayTagEnum.I8 || t == JsonArrayTagEnum.I16 || t == JsonArrayTagEnum.I32 || t == JsonArrayTagEnum.I64;
        }

        private static int Width(JsonArrayTagEnum t)
        {
            switch (t)
            {
                case JsonArrayTagEnum.I8:
                case JsonArrayTagEnum.U8: return 8;
                case JsonArrayTagEnum.I16:
                case JsonArrayTagEnum.U16:
                case JsonArrayTagEnum.F16:
                case JsonArrayTagEnum.BF16: return 16;
                case JsonArrayTagEnum.I32:
                case JsonArrayTagEnum.U32:
                case JsonArrayTagEnum.F32: return 32;
                default: return 64;
            }
        }

        private static JsonArrayTagEnum SignedOfWidth(int width)
        {
            switch (width)
            {
                case 8: return JsonArrayTagEnum.I8;
                case 16: return JsonArrayTagEnum.I16;
                case 32: return JsonArrayTagEnum.I32;
                default: return JsonArrayTagEnum.I64;
            }
        }

        private static JsonArrayTagEnum Promote(JsonArrayTagEnum a, JsonArrayTagEnum b)
        {
            if (a == b) return a;
            if (a == JsonArrayTagEnum.Heterogeneous || b == JsonArrayTagEnum.Heterogeneous) return JsonArrayTagEnum.Heterogeneous;
            if (IsFloat(a) != IsFloat(b)) return JsonArrayTagEnum.Heterogeneous;
            if (IsFloat(a))
            {
                if (a == JsonArrayTagEnum.F64 || b == JsonArrayTagEnum.F64) return JsonArrayTagEnum.F64;
                return JsonArrayTagEnum.F32;
            }
            bool sa = IsSigned(a);
            bool sb = IsSigned(b);
            if (sa && sb) return Width(a) >= Width(b) ? a : b;
            if (!sa && !sb) return Width(a) >= Width(b) ? a : b;
            JsonArrayTagEnum unsigned = sa ? b : a;
            JsonArrayTagEnum signed = sa ? a : b;
            if (unsigned == JsonArrayTagEnum.U64) return JsonArrayTagEnum.Heterogeneous;
            int needed = Width(unsigned) * 2;
            return Width(signed) >= needed ? signed : SignedOfWidth(needed);
        }

        #endregion
    }
}
