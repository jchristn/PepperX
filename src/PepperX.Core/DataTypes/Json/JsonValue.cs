namespace PepperX.Core.DataTypes.Json
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// A node of a mutable JSON tree with RedisJSON semantics: integers are signed 64-bit (or unsigned 64-bit above
    /// <see cref="long.MaxValue"/>), other numbers are finite doubles, objects keep member order (new members are
    /// appended, removal moves the last member into the hole), and arrays carry RedisJSON's storage tag
    /// (<see cref="JsonArrayTagEnum"/>).
    /// </summary>
    public sealed class JsonValue
    {
        #region Public-Members

        /// <summary>
        /// Node kind.
        /// </summary>
        public JsonValueKindEnum Kind { get; private set; }

        /// <summary>
        /// The value of a <see cref="JsonValueKindEnum.Boolean"/> node.
        /// </summary>
        public bool Boolean { get; private set; }

        /// <summary>
        /// The value of an <see cref="JsonValueKindEnum.Integer"/> node.
        /// </summary>
        public long Integer { get; private set; }

        /// <summary>
        /// The value of an <see cref="JsonValueKindEnum.Unsigned"/> node.
        /// </summary>
        public ulong Unsigned { get; private set; }

        /// <summary>
        /// The value of a <see cref="JsonValueKindEnum.Double"/> node.
        /// </summary>
        public double Double { get; private set; }

        /// <summary>
        /// The value of a <see cref="JsonValueKindEnum.String"/> node.
        /// </summary>
        public string String { get; private set; } = System.String.Empty;

        /// <summary>
        /// The elements of an <see cref="JsonValueKindEnum.Array"/> node.
        /// </summary>
        public JsonArray Array
        {
            get
            {
                if (_Array == null) throw new InvalidOperationException("Not an array.");
                return _Array;
            }
        }

        /// <summary>
        /// The members of an <see cref="JsonValueKindEnum.Object"/> node.
        /// </summary>
        public JsonObject Object
        {
            get
            {
                if (_Object == null) throw new InvalidOperationException("Not an object.");
                return _Object;
            }
        }

        /// <summary>
        /// True for the three number kinds.
        /// </summary>
        public bool IsNumber => Kind == JsonValueKindEnum.Integer || Kind == JsonValueKindEnum.Unsigned || Kind == JsonValueKindEnum.Double;

        /// <summary>
        /// True for arrays and objects.
        /// </summary>
        public bool IsContainer => Kind == JsonValueKindEnum.Array || Kind == JsonValueKindEnum.Object;

        /// <summary>
        /// The <c>JSON.TYPE</c> name: <c>null</c>, <c>boolean</c>, <c>integer</c>, <c>number</c>, <c>string</c>,
        /// <c>array</c> or <c>object</c>. Unsigned integers are <c>integer</c>.
        /// </summary>
        public string TypeName
        {
            get
            {
                switch (Kind)
                {
                    case JsonValueKindEnum.Null: return "null";
                    case JsonValueKindEnum.Boolean: return "boolean";
                    case JsonValueKindEnum.Integer: return "integer";
                    case JsonValueKindEnum.Unsigned: return "integer";
                    case JsonValueKindEnum.Double: return "number";
                    case JsonValueKindEnum.String: return "string";
                    case JsonValueKindEnum.Array: return "array";
                    default: return "object";
                }
            }
        }

        #endregion

        #region Private-Members

        // Of a value with its place in an array that grows, of a string, of an empty array, and of an empty object.
        private const int _Size = 88;
        private const int _TextSize = 24;
        private const int _ShortText = 4096;
        private const int _ArraySize = 120;
        private const int _ObjectSize = 300;

        private JsonArray? _Array = null;
        private JsonObject? _Object = null;

        #endregion

        #region Constructors-and-Factories

        private JsonValue(JsonValueKindEnum kind, int bytes = 0)
        {
            // In Memory mode the tree is not counted: a command of a client builds the same one, and the store counts what it stores.
            CommandBudget.CountValue(_Size + bytes);
            Kind = kind;
        }

        /// <summary>
        /// A <c>null</c> node.
        /// </summary>
        /// <returns>Node.</returns>
        public static JsonValue Null()
        {
            return new JsonValue(JsonValueKindEnum.Null);
        }

        /// <summary>
        /// A boolean node.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>Node.</returns>
        public static JsonValue FromBoolean(bool value)
        {
            JsonValue v = new JsonValue(JsonValueKindEnum.Boolean);
            v.Boolean = value;
            return v;
        }

        /// <summary>
        /// A signed integer node.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>Node.</returns>
        public static JsonValue FromInteger(long value)
        {
            JsonValue v = new JsonValue(JsonValueKindEnum.Integer);
            v.Integer = value;
            return v;
        }

        /// <summary>
        /// An unsigned integer node (an <see cref="JsonValueKindEnum.Integer"/> node when it fits a signed 64-bit integer).
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>Node.</returns>
        public static JsonValue FromUnsigned(ulong value)
        {
            if (value <= (ulong)long.MaxValue) return FromInteger((long)value);
            JsonValue v = new JsonValue(JsonValueKindEnum.Unsigned);
            v.Unsigned = value;
            return v;
        }

        /// <summary>
        /// A double node.
        /// </summary>
        /// <param name="value">Value (finite).</param>
        /// <returns>Node.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Not finite.</exception>
        public static JsonValue FromDouble(double value)
        {
            if (!System.Double.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value), "JSON numbers are finite.");
            JsonValue v = new JsonValue(JsonValueKindEnum.Double);
            v.Double = value;
            return v;
        }

        /// <summary>
        /// A string node.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>Node.</returns>
        public static JsonValue FromString(string value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            JsonValue v = new JsonValue(JsonValueKindEnum.String, value.Length < _ShortText ? _TextSize + 2 * value.Length : 0);
            if (value.Length >= _ShortText) CommandBudget.HoldValue(_TextSize + 2L * value.Length);
            v.String = value;
            return v;
        }

        /// <summary>
        /// An empty array node.
        /// </summary>
        /// <returns>Node.</returns>
        public static JsonValue NewArray()
        {
            JsonValue v = new JsonValue(JsonValueKindEnum.Array, _ArraySize);
            v._Array = new JsonArray();
            return v;
        }

        /// <summary>
        /// An array node with the given elements, pushed one by one (so the storage tag follows RedisJSON).
        /// </summary>
        /// <param name="items">Elements.</param>
        /// <returns>Node.</returns>
        public static JsonValue NewArray(IEnumerable<JsonValue> items)
        {
            if (items == null) throw new ArgumentNullException(nameof(items));
            JsonValue v = NewArray();
            foreach (JsonValue item in items) v.Array.Add(item);
            return v;
        }

        /// <summary>
        /// A heterogeneous array node holding the given elements as is (no storage typing), for values that are
        /// not stored documents (JSONPath literals and computed results).
        /// </summary>
        /// <param name="items">Elements.</param>
        /// <returns>Node.</returns>
        public static JsonValue NewPlainArray(IEnumerable<JsonValue> items)
        {
            if (items == null) throw new ArgumentNullException(nameof(items));
            JsonValue v = NewArray();
            foreach (JsonValue item in items) v.Array.AddUntyped(item);
            return v;
        }

        /// <summary>
        /// An empty object node.
        /// </summary>
        /// <returns>Node.</returns>
        public static JsonValue NewObject()
        {
            JsonValue v = new JsonValue(JsonValueKindEnum.Object, _ObjectSize);
            v._Object = new JsonObject();
            return v;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The number as a double (lossy for large integers). Zero for non-numbers.
        /// </summary>
        /// <returns>Value.</returns>
        public double ToDouble()
        {
            switch (Kind)
            {
                case JsonValueKindEnum.Integer: return Integer;
                case JsonValueKindEnum.Unsigned: return Unsigned;
                case JsonValueKindEnum.Double: return Double;
                default: return 0;
            }
        }

        /// <summary>
        /// A deep copy (arrays keep their storage tag).
        /// </summary>
        /// <returns>Copy.</returns>
        public JsonValue DeepClone()
        {
            JsonValue v = new JsonValue(Kind);
            v.Boolean = Boolean;
            v.Integer = Integer;
            v.Unsigned = Unsigned;
            v.Double = Double;
            v.String = String;
            if (_Array != null) v._Array = _Array.DeepClone();
            if (_Object != null) v._Object = _Object.DeepClone();
            return v;
        }

        /// <summary>
        /// Container depth as RedisJSON counts it (<c>calculate_value_depth</c>): 0 for scalars, 1 plus the deepest
        /// child for containers (an empty container is 1).
        /// </summary>
        /// <returns>Depth.</returns>
        public int Depth()
        {
            if (Kind == JsonValueKindEnum.Array)
            {
                int max = 0;
                for (int i = 0; i < _Array!.Count; i++) max = Math.Max(max, _Array[i].Depth());
                return 1 + max;
            }
            if (Kind == JsonValueKindEnum.Object)
            {
                int max = 0;
                for (int i = 0; i < _Object!.Count; i++) max = Math.Max(max, _Object.ValueAt(i).Depth());
                return 1 + max;
            }
            return 0;
        }

        /// <summary>
        /// Number of nodes in this subtree (this node included; object keys are not nodes).
        /// </summary>
        /// <returns>Count.</returns>
        public long NodeCount()
        {
            long count = 1;
            if (Kind == JsonValueKindEnum.Array)
            {
                for (int i = 0; i < _Array!.Count; i++) count += _Array[i].NodeCount();
            }
            else if (Kind == JsonValueKindEnum.Object)
            {
                for (int i = 0; i < _Object!.Count; i++) count += _Object.ValueAt(i).NodeCount();
            }
            return count;
        }

        /// <summary>
        /// Replace this node's content with another node's (used to update a node in place, for example the root).
        /// The other node is consumed (not copied).
        /// </summary>
        /// <param name="other">Source node.</param>
        public void Assign(JsonValue other)
        {
            if (other == null) throw new ArgumentNullException(nameof(other));
            Kind = other.Kind;
            Boolean = other.Boolean;
            Integer = other.Integer;
            Unsigned = other.Unsigned;
            Double = other.Double;
            String = other.String;
            _Array = other._Array;
            _Object = other._Object;
        }

        /// <summary>
        /// Structural equality as RedisJSON's <c>SelectValue</c> comparison does it: same kind family, numbers compared
        /// by value within integer kinds and within doubles (an integer never equals a double), strings ordinally,
        /// arrays element-wise and objects by member set.
        /// </summary>
        /// <param name="other">Other node.</param>
        /// <returns>True when equal.</returns>
        public bool StructurallyEquals(JsonValue other)
        {
            if (other == null) return false;
            switch (Kind)
            {
                case JsonValueKindEnum.Null: return other.Kind == JsonValueKindEnum.Null;
                case JsonValueKindEnum.Boolean: return other.Kind == JsonValueKindEnum.Boolean && other.Boolean == Boolean;
                case JsonValueKindEnum.Integer:
                    return other.Kind == JsonValueKindEnum.Integer && other.Integer == Integer;
                case JsonValueKindEnum.Unsigned:
                    if (other.Kind == JsonValueKindEnum.Unsigned) return other.Unsigned == Unsigned;
                    return other.Kind == JsonValueKindEnum.Double && other.Double == ToDouble();
                case JsonValueKindEnum.Double:
                    if (other.Kind == JsonValueKindEnum.Unsigned) return other.ToDouble() == Double;
                    return other.Kind == JsonValueKindEnum.Double && other.Double == Double;
                case JsonValueKindEnum.String: return other.Kind == JsonValueKindEnum.String && System.String.Equals(other.String, String, StringComparison.Ordinal);
                case JsonValueKindEnum.Array:
                    if (other.Kind != JsonValueKindEnum.Array || other.Array.Count != Array.Count) return false;
                    for (int i = 0; i < Array.Count; i++)
                    {
                        if (!Array[i].StructurallyEquals(other.Array[i])) return false;
                    }
                    return true;
                default:
                    if (other.Kind != JsonValueKindEnum.Object || other.Object.Count != Object.Count) return false;
                    for (int i = 0; i < Object.Count; i++)
                    {
                        JsonValue? o = other.Object.Get(Object.KeyAt(i));
                        if (o == null || !Object.ValueAt(i).StructurallyEquals(o)) return false;
                    }
                    return true;
            }
        }

        /// <summary>
        /// Compact JSON text (as <c>JSON.GET</c> without formatting options prints it).
        /// </summary>
        /// <returns>Text.</returns>
        public override string ToString()
        {
            return JsonFormatter.Serialize(this);
        }

        /// <summary>
        /// Compact JSON text as UTF-8.
        /// </summary>
        /// <returns>Bytes.</returns>
        public byte[] ToUtf8()
        {
            return Encoding.UTF8.GetBytes(JsonFormatter.Serialize(this));
        }

        #endregion
    }
}
