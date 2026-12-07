namespace PepperX.Core.Memory
{
    using System;
    using System.Collections;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Reflection;

    /// <summary>
    /// Replaces the arrays inside a typed request or result with copies, in place, so that a Memory engine caller
    /// that does not share buffers (<see cref="PepperX.Core.DataTypes.Engine.DataTypeContext.SharesBuffers"/>) and
    /// the engine never hold the same array. It walks the object's fields (including those of nested PepperX types,
    /// structs, lists, arrays, dictionaries, and hash sets), copying every array of primitives (byte arrays, vectors)
    /// and rebuilding arrays of references. Only request, result, entry, and envelope types (the
    /// <c>PepperX.Core.DataTypes</c> and <c>PepperX.Core.Models</c> namespaces) and those collections are walked.
    /// </summary>
    internal static class MemoryBufferIsolation
    {
        #region Private-Members

        private static readonly ConcurrentDictionary<Type, FieldInfo[]> _Fields = new ConcurrentDictionary<Type, FieldInfo[]>();

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Replace every array reachable from an object with a copy.
        /// </summary>
        /// <param name="value">Request or result, or null.</param>
        internal static void CopyInPlace(object? value)
        {
            if (value == null) return;
            Copy(value, new HashSet<object>(ReferenceEqualityComparer.Instance));
        }

        #endregion

        #region Private-Methods

        /// <summary>
        /// The value to keep in place of <paramref name="value"/>: a copy for an array, the same object (its contents
        /// copied in place) for anything else, a boxed struct that the caller must store back.
        /// </summary>
        private static object? Copy(object? value, HashSet<object> seen)
        {
            if (value == null) return null;
            Type type = value.GetType();
            if (type.IsPrimitive || type.IsEnum || type.IsPointer || value is string || value is decimal || value is DateTime || value is TimeSpan || value is Guid) return value;

            if (value is Array array)
            {
                Type element = type.GetElementType()!;
                if (array.Length == 0) return array;
                Array copy = (Array)array.Clone();
                if (element.IsPrimitive || element.IsEnum) return copy;
                for (int i = 0; i < copy.Length; i++) copy.SetValue(Copy(copy.GetValue(i), seen), i);
                return copy;
            }

            if (!type.IsValueType && !seen.Add(value)) return value;

            if (value is IDictionary dictionary)
            {
                if (dictionary.IsReadOnly || dictionary.Count == 0) return value;
                List<DictionaryEntry> entries = new List<DictionaryEntry>(dictionary.Count);
                foreach (DictionaryEntry entry in dictionary) entries.Add(entry);
                dictionary.Clear();
                foreach (DictionaryEntry entry in entries) dictionary[Copy(entry.Key, seen)!] = Copy(entry.Value, seen);
                return value;
            }

            if (value is IList list)
            {
                if (list.IsReadOnly) return ReadOnlyListCopy(list, type, seen) ?? value;
                for (int i = 0; i < list.Count; i++)
                {
                    object? item = list[i];
                    object? copy = Copy(item, seen);
                    if (!ReferenceEquals(item, copy) || (item != null && item.GetType().IsValueType)) list[i] = copy;
                }
                return value;
            }

            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(HashSet<>))
            {
                CopyHashSet(value, type, seen);
                return value;
            }

            if (!IsPepperXType(type)) return value;
            foreach (FieldInfo field in FieldsOf(type))
            {
                object? current = field.GetValue(value);
                if (current == null) continue;
                object? copy = Copy(current, seen);
                if (!ReferenceEquals(current, copy) || field.FieldType.IsValueType) field.SetValue(value, copy);
            }

            return value;
        }

        private static object? ReadOnlyListCopy(IList list, Type type, HashSet<object> seen)
        {
            // A read-only list cannot be changed in place; the field that holds it gets an array of copies instead
            // (assigned only where the field's type accepts an array).
            Type? element = null;
            foreach (Type iface in type.GetInterfaces())
            {
                if (iface.IsGenericType && iface.GetGenericTypeDefinition() == typeof(IReadOnlyList<>))
                {
                    element = iface.GetGenericArguments()[0];
                    break;
                }
            }

            if (element == null) return null;
            Array copy = Array.CreateInstance(element, list.Count);
            for (int i = 0; i < list.Count; i++) copy.SetValue(Copy(list[i], seen), i);
            return copy;
        }

        private static void CopyHashSet(object set, Type type, HashSet<object> seen)
        {
            List<object?> items = new List<object?>();
            foreach (object? item in (IEnumerable)set) items.Add(item);
            if (items.Count == 0) return;
            type.GetMethod("Clear")!.Invoke(set, null);
            MethodInfo add = type.GetMethod("Add")!;
            foreach (object? item in items) add.Invoke(set, new object?[] { Copy(item, seen) });
        }

        private static bool IsPepperXType(Type type)
        {
            // Requests, results, and the entries and envelopes inside them; never services or engine state.
            string? ns = type.Namespace;
            return ns != null && (ns.StartsWith("PepperX.Core.DataTypes", StringComparison.Ordinal) || ns.StartsWith("PepperX.Core.Models", StringComparison.Ordinal));
        }

        private static FieldInfo[] FieldsOf(Type type)
        {
            return _Fields.GetOrAdd(type, t =>
            {
                List<FieldInfo> fields = new List<FieldInfo>();
                for (Type? current = t; current != null && IsPepperXType(current); current = current.BaseType)
                {
                    foreach (FieldInfo field in current.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    {
                        Type ft = field.FieldType;
                        if (ft.IsPrimitive || ft.IsEnum || ft == typeof(string) || ft == typeof(decimal) || ft == typeof(DateTime)) continue;
                        if (typeof(Delegate).IsAssignableFrom(ft)) continue;
                        fields.Add(field);
                    }
                }
                return fields.ToArray();
            });
        }

        #endregion
    }
}
