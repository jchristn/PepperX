namespace PepperX.Core.DataTypes.Json
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// The ordered members of a JSON object, with RedisJSON's (ijson) ordering: a new key is appended, setting an
    /// existing key keeps its position, and removing a key moves the last member into its position.
    /// </summary>
    public sealed class JsonObject
    {
        #region Public-Members

        /// <summary>
        /// Member count.
        /// </summary>
        public int Count => _Keys.Count;

        #endregion

        #region Private-Members

        // Places in the lists and the index, and the key.
        private const int _MemberSize = 90;
        private const int _ShortKey = 4096;

        private readonly List<string> _Keys = new List<string>();
        private readonly List<JsonValue> _Values = new List<JsonValue>();
        private readonly Dictionary<string, int> _Index = new Dictionary<string, int>(StringComparer.Ordinal);

        #endregion

        #region Public-Methods

        /// <summary>
        /// The key at a position.
        /// </summary>
        /// <param name="index">Position.</param>
        /// <returns>Key.</returns>
        public string KeyAt(int index)
        {
            return _Keys[index];
        }

        /// <summary>
        /// The value at a position.
        /// </summary>
        /// <param name="index">Position.</param>
        /// <returns>Value.</returns>
        public JsonValue ValueAt(int index)
        {
            return _Values[index];
        }

        /// <summary>
        /// Replace the value at a position.
        /// </summary>
        /// <param name="index">Position.</param>
        /// <param name="value">Value.</param>
        public void SetValueAt(int index, JsonValue value)
        {
            _Values[index] = value ?? throw new ArgumentNullException(nameof(value));
        }

        /// <summary>
        /// The position of a key, or -1.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <returns>Position.</returns>
        public int IndexOf(string key)
        {
            int index;
            return _Index.TryGetValue(key, out index) ? index : -1;
        }

        /// <summary>
        /// Whether a key exists.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <returns>True when present.</returns>
        public bool ContainsKey(string key)
        {
            return _Index.ContainsKey(key);
        }

        /// <summary>
        /// The value of a key, or null.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <returns>Value or null.</returns>
        public JsonValue? Get(string key)
        {
            int index;
            return _Index.TryGetValue(key, out index) ? _Values[index] : null;
        }

        /// <summary>
        /// Set a key: replaces the value in place when present, else appends.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <param name="value">Value.</param>
        public void Set(string key, JsonValue value)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (value == null) throw new ArgumentNullException(nameof(value));
            int index;
            if (_Index.TryGetValue(key, out index))
            {
                _Values[index] = value;
                return;
            }
            if (key.Length < _ShortKey) CommandBudget.CountValue(_MemberSize + 2 * key.Length);
            else CommandBudget.HoldValue(_MemberSize + 2L * key.Length);
            _Index[key] = _Keys.Count;
            _Keys.Add(key);
            _Values.Add(value);
        }

        /// <summary>
        /// Remove a key, moving the last member into its position. Returns the removed value or null.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <returns>Removed value or null.</returns>
        public JsonValue? Remove(string key)
        {
            int index;
            if (!_Index.TryGetValue(key, out index)) return null;
            JsonValue removed = _Values[index];
            int last = _Keys.Count - 1;
            _Index.Remove(key);
            if (index != last)
            {
                _Keys[index] = _Keys[last];
                _Values[index] = _Values[last];
                _Index[_Keys[index]] = index;
            }
            _Keys.RemoveAt(last);
            _Values.RemoveAt(last);
            return removed;
        }

        /// <summary>
        /// Remove every member.
        /// </summary>
        public void Clear()
        {
            _Keys.Clear();
            _Values.Clear();
            _Index.Clear();
        }

        /// <summary>
        /// A deep copy.
        /// </summary>
        /// <returns>Copy.</returns>
        public JsonObject DeepClone()
        {
            JsonObject copy = new JsonObject();
            for (int i = 0; i < _Keys.Count; i++) copy.Set(_Keys[i], _Values[i].DeepClone());
            return copy;
        }

        #endregion
    }
}
