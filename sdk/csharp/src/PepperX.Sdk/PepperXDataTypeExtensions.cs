namespace PepperX.Sdk
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Runtime.CompilerServices;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Sdk.Models;

    /// <summary>
    /// Typed reads, member paging, and convenience wrappers for the common operations of each data type. Every
    /// wrapper is a thin call to the command interface, so it behaves exactly like the Redis command it names and
    /// works on both <see cref="PepperXRestClient"/> and <see cref="PepperXWebsocketClient"/>.
    /// </summary>
    public static class PepperXDataTypeExtensions
    {
        #region Public-Methods-Core

        /// <summary>
        /// Run one command with its arguments.
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key (<c>""</c> is the empty key), or null for a keyless command.</param>
        /// <param name="command">Command name, for example <c>HINCRBY</c>.</param>
        /// <param name="arguments">Remaining arguments: strings or numbers.</param>
        /// <returns>The typed reply.</returns>
        public static Task<CommandReply> ExecuteCommandAsync(this IPepperXCommandClient client, string container, string? key, string command, params object?[] arguments)
        {
            if (client == null) throw new ArgumentNullException(nameof(client));
            return client.ExecuteCommandAsync(container, new CommandRequest(key, command, arguments), CancellationToken.None);
        }

        /// <summary>
        /// Read a value as a specific envelope type.
        /// </summary>
        /// <typeparam name="T">Envelope type, for example <see cref="HashValue"/>.</typeparam>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="offset">Members to skip; null for none.</param>
        /// <param name="count">Members to return; null for all.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The envelope, or null when the key does not exist.</returns>
        /// <exception cref="InvalidOperationException">The key holds another type.</exception>
        public static async Task<T?> ReadValueAsync<T>(this IPepperXCommandClient client, string container, string key, long? offset = null, long? count = null, CancellationToken token = default) where T : ValueEnvelope
        {
            if (client == null) throw new ArgumentNullException(nameof(client));
            ValueReadResult? result = await client.ReadValueAsync(container, key, offset, count, token).ConfigureAwait(false);
            if (result == null) return null;
            return result.As<T>();
        }

        /// <summary>
        /// Page through a structured value's members, one page per item, until every member has been returned.
        /// Members are in the server's deterministic order (hash fields and set members by bytes, sorted sets by
        /// score, lists by position, streams by id).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="pageSize">Members per page, 1 or more.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The pages; nothing when the key does not exist.</returns>
        public static async IAsyncEnumerable<ValueReadResult> ReadValuePagesAsync(this IPepperXCommandClient client, string container, string key, long pageSize = 1000, [EnumeratorCancellation] CancellationToken token = default)
        {
            if (client == null) throw new ArgumentNullException(nameof(client));
            if (pageSize < 1) throw new ArgumentOutOfRangeException(nameof(pageSize), "Page size must be 1 or more.");

            long offset = 0;
            while (true)
            {
                ValueReadResult? page = await client.ReadValueAsync(container, key, offset, pageSize, token).ConfigureAwait(false);
                if (page == null) yield break;
                yield return page;
                if (page.Value == null) yield break;

                long returned = PageSize(page.Value);
                offset += returned;
                if (returned == 0 || offset >= page.MemberCount) yield break;
            }
        }

        /// <summary>
        /// Page through a structured value's members, one page per item, until every member has been returned.
        /// Members are in the server's deterministic order (hash fields and set members by bytes, sorted sets by
        /// score, lists by position, streams by id).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes, for a key that is not valid UTF-8; an empty array is the empty key.</param>
        /// <param name="pageSize">Members per page, 1 or more.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The pages; nothing when the key does not exist.</returns>
        public static async IAsyncEnumerable<ValueReadResult> ReadValuePagesAsync(this IPepperXCommandClient client, string container, byte[] key, long pageSize = 1000, [EnumeratorCancellation] CancellationToken token = default)
        {
            if (client == null) throw new ArgumentNullException(nameof(client));
            if (pageSize < 1) throw new ArgumentOutOfRangeException(nameof(pageSize), "Page size must be 1 or more.");

            long offset = 0;
            while (true)
            {
                ValueReadResult? page = await client.ReadValueAsync(container, key, offset, pageSize, token).ConfigureAwait(false);
                if (page == null) yield break;
                yield return page;
                if (page.Value == null) yield break;

                long returned = PageSize(page.Value);
                offset += returned;
                if (returned == 0 || offset >= page.MemberCount) yield break;
            }
        }

        /// <summary>
        /// Run one command against a key given as bytes. Bytes that are valid UTF-8 travel as <c>Key</c>, others as
        /// <c>KeyBase64</c>; an empty array is the empty key. The typed helpers in this class take text keys; use this
        /// method, <see cref="ReadValueAsync{T}(IPepperXCommandClient, string, byte[], long?, long?, CancellationToken)"/>,
        /// or <see cref="IPepperXCommandClient.WriteValueAsync(string, byte[], ValueEnvelope, WriteObjectRequest?, CancellationToken)"/>
        /// for a key that is not valid UTF-8.
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes.</param>
        /// <param name="command">Command name, for example <c>HINCRBY</c>.</param>
        /// <param name="arguments">Remaining arguments: strings or numbers.</param>
        /// <returns>The typed reply.</returns>
        public static Task<CommandReply> ExecuteKeyBytesCommandAsync(this IPepperXCommandClient client, string container, byte[] key, string command, params object?[] arguments)
        {
            if (client == null) throw new ArgumentNullException(nameof(client));
            return client.ExecuteCommandAsync(container, CommandRequest.ForKeyBytes(key, command, arguments), CancellationToken.None);
        }

        /// <summary>
        /// Read a value whose key is given as bytes as a specific envelope type.
        /// </summary>
        /// <typeparam name="T">Envelope type, for example <see cref="HashValue"/>.</typeparam>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes.</param>
        /// <param name="offset">Members to skip; null for none.</param>
        /// <param name="count">Members to return; null for all.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The envelope, or null when the key does not exist.</returns>
        /// <exception cref="InvalidOperationException">The key holds another type.</exception>
        public static async Task<T?> ReadValueAsync<T>(this IPepperXCommandClient client, string container, byte[] key, long? offset = null, long? count = null, CancellationToken token = default) where T : ValueEnvelope
        {
            if (client == null) throw new ArgumentNullException(nameof(client));
            ValueReadResult? result = await client.ReadValueAsync(container, key, offset, count, token).ConfigureAwait(false);
            if (result == null) return null;
            return result.As<T>();
        }

        /// <summary>
        /// The Redis type name of a key given as bytes (TYPE); <c>none</c> when missing.
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes; an empty array is the empty key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The type name.</returns>
        public static async Task<string> KeyTypeAsync(this IPepperXCommandClient client, string container, byte[] key, CancellationToken token = default)
        {
            if (client == null) throw new ArgumentNullException(nameof(client));
            CommandReply reply = await client.ExecuteCommandAsync(container, CommandRequest.ForKeyBytes(key, "TYPE"), token).ConfigureAwait(false);
            return reply.AsString() ?? "none";
        }

        #endregion

        #region Public-Methods-Strings-and-Keys

        /// <summary>
        /// Increment an integer string (INCRBY).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="by">Increment.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The new value.</returns>
        public static async Task<long> IncrementAsync(this IPepperXCommandClient client, string container, string key, long by = 1, CancellationToken token = default)
        {
            return (await RunAsync(client, container, key, "INCRBY", token, by).ConfigureAwait(false)).AsInteger();
        }

        /// <summary>
        /// Increment an integer string (INCRBY).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes, for a key that is not valid UTF-8; an empty array is the empty key.</param>
        /// <param name="by">Increment.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The new value.</returns>
        public static async Task<long> IncrementAsync(this IPepperXCommandClient client, string container, byte[] key, long by = 1, CancellationToken token = default)
        {
            return (await RunBytesAsync(client, container, key, "INCRBY", token, by).ConfigureAwait(false)).AsInteger();
        }

        /// <summary>
        /// The Redis type name of a key (TYPE), for example <c>hash</c> or <c>ReJSON-RL</c>; <c>none</c> when missing.
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The type name.</returns>
        public static async Task<string> KeyTypeAsync(this IPepperXCommandClient client, string container, string key, CancellationToken token = default)
        {
            return (await RunAsync(client, container, key, "TYPE", token).ConfigureAwait(false)).AsString() ?? "none";
        }

        #endregion

        #region Public-Methods-Hashes

        /// <summary>
        /// Set hash fields (HSET).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="fields">Fields and values.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The number of fields added (not updated).</returns>
        public static async Task<long> HashSetAsync(this IPepperXCommandClient client, string container, string key, IDictionary<string, string> fields, CancellationToken token = default)
        {
            if (fields == null || fields.Count == 0) throw new ArgumentException("At least one field is required.", nameof(fields));
            List<object?> args = new List<object?>();
            foreach (KeyValuePair<string, string> field in fields)
            {
                args.Add(field.Key);
                args.Add(field.Value);
            }
            return (await RunAsync(client, container, key, "HSET", token, args.ToArray()).ConfigureAwait(false)).AsInteger();
        }

        /// <summary>
        /// Set hash fields (HSET).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes, for a key that is not valid UTF-8; an empty array is the empty key.</param>
        /// <param name="fields">Fields and values.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The number of fields added (not updated).</returns>
        public static async Task<long> HashSetAsync(this IPepperXCommandClient client, string container, byte[] key, IDictionary<string, string> fields, CancellationToken token = default)
        {
            if (fields == null || fields.Count == 0) throw new ArgumentException("At least one field is required.", nameof(fields));
            List<object?> args = new List<object?>();
            foreach (KeyValuePair<string, string> field in fields)
            {
                args.Add(field.Key);
                args.Add(field.Value);
            }
            return (await RunBytesAsync(client, container, key, "HSET", token, args.ToArray()).ConfigureAwait(false)).AsInteger();
        }

        /// <summary>
        /// Get a hash field (HGET).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="field">Field.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The value, or null when the field or key does not exist.</returns>
        public static async Task<string?> HashGetAsync(this IPepperXCommandClient client, string container, string key, string field, CancellationToken token = default)
        {
            return (await RunAsync(client, container, key, "HGET", token, field).ConfigureAwait(false)).AsString();
        }

        /// <summary>
        /// Get a hash field (HGET).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes, for a key that is not valid UTF-8; an empty array is the empty key.</param>
        /// <param name="field">Field.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The value, or null when the field or key does not exist.</returns>
        public static async Task<string?> HashGetAsync(this IPepperXCommandClient client, string container, byte[] key, string field, CancellationToken token = default)
        {
            return (await RunBytesAsync(client, container, key, "HGET", token, field).ConfigureAwait(false)).AsString();
        }

        /// <summary>
        /// Get every field of a hash (HGETALL).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Fields and values; empty when the key does not exist.</returns>
        public static async Task<Dictionary<string, string>> HashGetAllAsync(this IPepperXCommandClient client, string container, string key, CancellationToken token = default)
        {
            CommandReply reply = await RunAsync(client, container, key, "HGETALL", token).ConfigureAwait(false);
            Dictionary<string, string> result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, CommandReply> entry in reply.AsMap()) result[entry.Key] = entry.Value.AsString() ?? String.Empty;
            return result;
        }

        /// <summary>
        /// Get every field of a hash (HGETALL).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes, for a key that is not valid UTF-8; an empty array is the empty key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Fields and values; empty when the key does not exist.</returns>
        public static async Task<Dictionary<string, string>> HashGetAllAsync(this IPepperXCommandClient client, string container, byte[] key, CancellationToken token = default)
        {
            CommandReply reply = await RunBytesAsync(client, container, key, "HGETALL", token).ConfigureAwait(false);
            Dictionary<string, string> result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, CommandReply> entry in reply.AsMap()) result[entry.Key] = entry.Value.AsString() ?? String.Empty;
            return result;
        }

        /// <summary>
        /// Delete hash fields (HDEL).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="fields">Fields.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The number of fields removed.</returns>
        public static async Task<long> HashDeleteAsync(this IPepperXCommandClient client, string container, string key, IEnumerable<string> fields, CancellationToken token = default)
        {
            return (await RunAsync(client, container, key, "HDEL", token, Args(fields)).ConfigureAwait(false)).AsInteger();
        }

        /// <summary>
        /// Delete hash fields (HDEL).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes, for a key that is not valid UTF-8; an empty array is the empty key.</param>
        /// <param name="fields">Fields.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The number of fields removed.</returns>
        public static async Task<long> HashDeleteAsync(this IPepperXCommandClient client, string container, byte[] key, IEnumerable<string> fields, CancellationToken token = default)
        {
            return (await RunBytesAsync(client, container, key, "HDEL", token, Args(fields)).ConfigureAwait(false)).AsInteger();
        }

        /// <summary>
        /// Increment an integer hash field (HINCRBY).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="field">Field.</param>
        /// <param name="by">Increment.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The new value.</returns>
        public static async Task<long> HashIncrementByAsync(this IPepperXCommandClient client, string container, string key, string field, long by = 1, CancellationToken token = default)
        {
            return (await RunAsync(client, container, key, "HINCRBY", token, field, by).ConfigureAwait(false)).AsInteger();
        }

        /// <summary>
        /// Increment an integer hash field (HINCRBY).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes, for a key that is not valid UTF-8; an empty array is the empty key.</param>
        /// <param name="field">Field.</param>
        /// <param name="by">Increment.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The new value.</returns>
        public static async Task<long> HashIncrementByAsync(this IPepperXCommandClient client, string container, byte[] key, string field, long by = 1, CancellationToken token = default)
        {
            return (await RunBytesAsync(client, container, key, "HINCRBY", token, field, by).ConfigureAwait(false)).AsInteger();
        }

        #endregion

        #region Public-Methods-Lists

        /// <summary>
        /// Push elements onto a list (RPUSH, or LPUSH when <paramref name="left"/>).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="values">Elements.</param>
        /// <param name="left">Push onto the head instead of the tail.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The list length after the push.</returns>
        public static async Task<long> ListPushAsync(this IPepperXCommandClient client, string container, string key, IEnumerable<string> values, bool left = false, CancellationToken token = default)
        {
            return (await RunAsync(client, container, key, left ? "LPUSH" : "RPUSH", token, Args(values)).ConfigureAwait(false)).AsInteger();
        }

        /// <summary>
        /// Push elements onto a list (RPUSH, or LPUSH when <paramref name="left"/>).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes, for a key that is not valid UTF-8; an empty array is the empty key.</param>
        /// <param name="values">Elements.</param>
        /// <param name="left">Push onto the head instead of the tail.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The list length after the push.</returns>
        public static async Task<long> ListPushAsync(this IPepperXCommandClient client, string container, byte[] key, IEnumerable<string> values, bool left = false, CancellationToken token = default)
        {
            return (await RunBytesAsync(client, container, key, left ? "LPUSH" : "RPUSH", token, Args(values)).ConfigureAwait(false)).AsInteger();
        }

        /// <summary>
        /// Pop an element from a list (LPOP, or RPOP when <paramref name="left"/> is false).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="left">Pop from the head (default) instead of the tail.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The element, or null when the list is empty or missing.</returns>
        public static async Task<string?> ListPopAsync(this IPepperXCommandClient client, string container, string key, bool left = true, CancellationToken token = default)
        {
            return (await RunAsync(client, container, key, left ? "LPOP" : "RPOP", token).ConfigureAwait(false)).AsString();
        }

        /// <summary>
        /// Pop an element from a list (LPOP, or RPOP when <paramref name="left"/> is false).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes, for a key that is not valid UTF-8; an empty array is the empty key.</param>
        /// <param name="left">Pop from the head (default) instead of the tail.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The element, or null when the list is empty or missing.</returns>
        public static async Task<string?> ListPopAsync(this IPepperXCommandClient client, string container, byte[] key, bool left = true, CancellationToken token = default)
        {
            return (await RunBytesAsync(client, container, key, left ? "LPOP" : "RPOP", token).ConfigureAwait(false)).AsString();
        }

        /// <summary>
        /// Read a range of list elements (LRANGE).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="start">Start index; negative counts from the tail.</param>
        /// <param name="stop">Stop index, inclusive; -1 is the last element.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The elements.</returns>
        public static async Task<List<string>> ListRangeAsync(this IPepperXCommandClient client, string container, string key, long start = 0, long stop = -1, CancellationToken token = default)
        {
            return Strings(await RunAsync(client, container, key, "LRANGE", token, start, stop).ConfigureAwait(false));
        }

        /// <summary>
        /// Read a range of list elements (LRANGE).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes, for a key that is not valid UTF-8; an empty array is the empty key.</param>
        /// <param name="start">Start index; negative counts from the tail.</param>
        /// <param name="stop">Stop index, inclusive; -1 is the last element.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The elements.</returns>
        public static async Task<List<string>> ListRangeAsync(this IPepperXCommandClient client, string container, byte[] key, long start = 0, long stop = -1, CancellationToken token = default)
        {
            return Strings(await RunBytesAsync(client, container, key, "LRANGE", token, start, stop).ConfigureAwait(false));
        }

        /// <summary>
        /// The length of a list (LLEN).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The length; zero when missing.</returns>
        public static async Task<long> ListLengthAsync(this IPepperXCommandClient client, string container, string key, CancellationToken token = default)
        {
            return (await RunAsync(client, container, key, "LLEN", token).ConfigureAwait(false)).AsInteger();
        }

        /// <summary>
        /// The length of a list (LLEN).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes, for a key that is not valid UTF-8; an empty array is the empty key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The length; zero when missing.</returns>
        public static async Task<long> ListLengthAsync(this IPepperXCommandClient client, string container, byte[] key, CancellationToken token = default)
        {
            return (await RunBytesAsync(client, container, key, "LLEN", token).ConfigureAwait(false)).AsInteger();
        }

        #endregion

        #region Public-Methods-Sets

        /// <summary>
        /// Add set members (SADD).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="members">Members.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The number of members added.</returns>
        public static async Task<long> SetAddAsync(this IPepperXCommandClient client, string container, string key, IEnumerable<string> members, CancellationToken token = default)
        {
            return (await RunAsync(client, container, key, "SADD", token, Args(members)).ConfigureAwait(false)).AsInteger();
        }

        /// <summary>
        /// Add set members (SADD).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes, for a key that is not valid UTF-8; an empty array is the empty key.</param>
        /// <param name="members">Members.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The number of members added.</returns>
        public static async Task<long> SetAddAsync(this IPepperXCommandClient client, string container, byte[] key, IEnumerable<string> members, CancellationToken token = default)
        {
            return (await RunBytesAsync(client, container, key, "SADD", token, Args(members)).ConfigureAwait(false)).AsInteger();
        }

        /// <summary>
        /// Remove set members (SREM).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="members">Members.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The number of members removed.</returns>
        public static async Task<long> SetRemoveAsync(this IPepperXCommandClient client, string container, string key, IEnumerable<string> members, CancellationToken token = default)
        {
            return (await RunAsync(client, container, key, "SREM", token, Args(members)).ConfigureAwait(false)).AsInteger();
        }

        /// <summary>
        /// Remove set members (SREM).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes, for a key that is not valid UTF-8; an empty array is the empty key.</param>
        /// <param name="members">Members.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The number of members removed.</returns>
        public static async Task<long> SetRemoveAsync(this IPepperXCommandClient client, string container, byte[] key, IEnumerable<string> members, CancellationToken token = default)
        {
            return (await RunBytesAsync(client, container, key, "SREM", token, Args(members)).ConfigureAwait(false)).AsInteger();
        }

        /// <summary>
        /// Every member of a set (SMEMBERS).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The members.</returns>
        public static async Task<List<string>> SetMembersAsync(this IPepperXCommandClient client, string container, string key, CancellationToken token = default)
        {
            return Strings(await RunAsync(client, container, key, "SMEMBERS", token).ConfigureAwait(false));
        }

        /// <summary>
        /// Every member of a set (SMEMBERS).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes, for a key that is not valid UTF-8; an empty array is the empty key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The members.</returns>
        public static async Task<List<string>> SetMembersAsync(this IPepperXCommandClient client, string container, byte[] key, CancellationToken token = default)
        {
            return Strings(await RunBytesAsync(client, container, key, "SMEMBERS", token).ConfigureAwait(false));
        }

        /// <summary>
        /// Whether a member is in a set (SISMEMBER).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="member">Member.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the member is in the set.</returns>
        public static async Task<bool> SetIsMemberAsync(this IPepperXCommandClient client, string container, string key, string member, CancellationToken token = default)
        {
            return (await RunAsync(client, container, key, "SISMEMBER", token, member).ConfigureAwait(false)).AsBoolean();
        }

        /// <summary>
        /// Whether a member is in a set (SISMEMBER).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes, for a key that is not valid UTF-8; an empty array is the empty key.</param>
        /// <param name="member">Member.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the member is in the set.</returns>
        public static async Task<bool> SetIsMemberAsync(this IPepperXCommandClient client, string container, byte[] key, string member, CancellationToken token = default)
        {
            return (await RunBytesAsync(client, container, key, "SISMEMBER", token, member).ConfigureAwait(false)).AsBoolean();
        }

        #endregion

        #region Public-Methods-Sorted-Sets

        /// <summary>
        /// Add or update sorted set members (ZADD).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="scores">Member to score.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The number of members added (not updated).</returns>
        public static async Task<long> SortedSetAddAsync(this IPepperXCommandClient client, string container, string key, IDictionary<string, double> scores, CancellationToken token = default)
        {
            if (scores == null || scores.Count == 0) throw new ArgumentException("At least one member is required.", nameof(scores));
            List<object?> args = new List<object?>();
            foreach (KeyValuePair<string, double> score in scores)
            {
                args.Add(ScoreArgument(score.Value));
                args.Add(score.Key);
            }
            return (await RunAsync(client, container, key, "ZADD", token, args.ToArray()).ConfigureAwait(false)).AsInteger();
        }

        /// <summary>
        /// Add or update sorted set members (ZADD).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes, for a key that is not valid UTF-8; an empty array is the empty key.</param>
        /// <param name="scores">Member to score.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The number of members added (not updated).</returns>
        public static async Task<long> SortedSetAddAsync(this IPepperXCommandClient client, string container, byte[] key, IDictionary<string, double> scores, CancellationToken token = default)
        {
            if (scores == null || scores.Count == 0) throw new ArgumentException("At least one member is required.", nameof(scores));
            List<object?> args = new List<object?>();
            foreach (KeyValuePair<string, double> score in scores)
            {
                args.Add(ScoreArgument(score.Value));
                args.Add(score.Key);
            }
            return (await RunBytesAsync(client, container, key, "ZADD", token, args.ToArray()).ConfigureAwait(false)).AsInteger();
        }

        /// <summary>
        /// Increment a member's score (ZINCRBY).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="member">Member.</param>
        /// <param name="by">Increment.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The new score.</returns>
        public static async Task<double> SortedSetIncrementByAsync(this IPepperXCommandClient client, string container, string key, string member, double by, CancellationToken token = default)
        {
            return (await RunAsync(client, container, key, "ZINCRBY", token, ScoreArgument(by), member).ConfigureAwait(false)).AsDouble();
        }

        /// <summary>
        /// Increment a member's score (ZINCRBY).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes, for a key that is not valid UTF-8; an empty array is the empty key.</param>
        /// <param name="member">Member.</param>
        /// <param name="by">Increment.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The new score.</returns>
        public static async Task<double> SortedSetIncrementByAsync(this IPepperXCommandClient client, string container, byte[] key, string member, double by, CancellationToken token = default)
        {
            return (await RunBytesAsync(client, container, key, "ZINCRBY", token, ScoreArgument(by), member).ConfigureAwait(false)).AsDouble();
        }

        /// <summary>
        /// A member's score (ZSCORE).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="member">Member.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The score, or null when the member or key does not exist.</returns>
        public static async Task<double?> SortedSetScoreAsync(this IPepperXCommandClient client, string container, string key, string member, CancellationToken token = default)
        {
            return (await RunAsync(client, container, key, "ZSCORE", token, member).ConfigureAwait(false)).AsNullableDouble();
        }

        /// <summary>
        /// A member's score (ZSCORE).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes, for a key that is not valid UTF-8; an empty array is the empty key.</param>
        /// <param name="member">Member.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The score, or null when the member or key does not exist.</returns>
        public static async Task<double?> SortedSetScoreAsync(this IPepperXCommandClient client, string container, byte[] key, string member, CancellationToken token = default)
        {
            return (await RunBytesAsync(client, container, key, "ZSCORE", token, member).ConfigureAwait(false)).AsNullableDouble();
        }

        /// <summary>
        /// A range of members with scores, by rank (ZRANGE ... WITHSCORES).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="start">Start rank.</param>
        /// <param name="stop">Stop rank, inclusive; -1 is the last.</param>
        /// <param name="descending">Highest score first (REV).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The members and scores.</returns>
        public static async Task<List<SortedSetEntry>> SortedSetRangeAsync(this IPepperXCommandClient client, string container, string key, long start = 0, long stop = -1, bool descending = false, CancellationToken token = default)
        {
            CommandReply reply = descending
                ? await RunAsync(client, container, key, "ZRANGE", token, start, stop, "REV", "WITHSCORES").ConfigureAwait(false)
                : await RunAsync(client, container, key, "ZRANGE", token, start, stop, "WITHSCORES").ConfigureAwait(false);

            List<SortedSetEntry> entries = new List<SortedSetEntry>();
            List<CommandReply> items = reply.AsArray();
            bool pairs = items.Count > 0 && items[0].ValueKind == JsonValueKind.Array;
            if (pairs)
            {
                foreach (CommandReply item in items)
                {
                    List<CommandReply> pair = item.AsArray();
                    entries.Add(new SortedSetEntry(pair[0].AsString() ?? String.Empty, pair[1].AsDouble()));
                }
            }
            else
            {
                for (int i = 0; i + 1 < items.Count; i += 2) entries.Add(new SortedSetEntry(items[i].AsString() ?? String.Empty, items[i + 1].AsDouble()));
            }
            return entries;
        }

        /// <summary>
        /// A range of members with scores, by rank (ZRANGE ... WITHSCORES).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes, for a key that is not valid UTF-8; an empty array is the empty key.</param>
        /// <param name="start">Start rank.</param>
        /// <param name="stop">Stop rank, inclusive; -1 is the last.</param>
        /// <param name="descending">Highest score first (REV).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The members and scores.</returns>
        public static async Task<List<SortedSetEntry>> SortedSetRangeAsync(this IPepperXCommandClient client, string container, byte[] key, long start = 0, long stop = -1, bool descending = false, CancellationToken token = default)
        {
            CommandReply reply = descending
                ? await RunBytesAsync(client, container, key, "ZRANGE", token, start, stop, "REV", "WITHSCORES").ConfigureAwait(false)
                : await RunBytesAsync(client, container, key, "ZRANGE", token, start, stop, "WITHSCORES").ConfigureAwait(false);

            List<SortedSetEntry> entries = new List<SortedSetEntry>();
            List<CommandReply> items = reply.AsArray();
            bool pairs = items.Count > 0 && items[0].ValueKind == JsonValueKind.Array;
            if (pairs)
            {
                foreach (CommandReply item in items)
                {
                    List<CommandReply> pair = item.AsArray();
                    entries.Add(new SortedSetEntry(pair[0].AsString() ?? String.Empty, pair[1].AsDouble()));
                }
            }
            else
            {
                for (int i = 0; i + 1 < items.Count; i += 2) entries.Add(new SortedSetEntry(items[i].AsString() ?? String.Empty, items[i + 1].AsDouble()));
            }
            return entries;
        }

        /// <summary>
        /// A member's rank (ZRANK, or ZREVRANK when <paramref name="descending"/>).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="member">Member.</param>
        /// <param name="descending">Rank from the highest score.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The zero-based rank, or null when the member or key does not exist.</returns>
        public static async Task<long?> SortedSetRankAsync(this IPepperXCommandClient client, string container, string key, string member, bool descending = false, CancellationToken token = default)
        {
            return (await RunAsync(client, container, key, descending ? "ZREVRANK" : "ZRANK", token, member).ConfigureAwait(false)).AsNullableInteger();
        }

        /// <summary>
        /// A member's rank (ZRANK, or ZREVRANK when <paramref name="descending"/>).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes, for a key that is not valid UTF-8; an empty array is the empty key.</param>
        /// <param name="member">Member.</param>
        /// <param name="descending">Rank from the highest score.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The zero-based rank, or null when the member or key does not exist.</returns>
        public static async Task<long?> SortedSetRankAsync(this IPepperXCommandClient client, string container, byte[] key, string member, bool descending = false, CancellationToken token = default)
        {
            return (await RunBytesAsync(client, container, key, descending ? "ZREVRANK" : "ZRANK", token, member).ConfigureAwait(false)).AsNullableInteger();
        }

        #endregion

        #region Public-Methods-Streams

        /// <summary>
        /// Append an entry to a stream (XADD).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="fields">Fields and values.</param>
        /// <param name="id">Entry id, or <c>*</c> to generate one.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The entry id.</returns>
        public static async Task<string> StreamAddAsync(this IPepperXCommandClient client, string container, string key, IDictionary<string, string> fields, string id = "*", CancellationToken token = default)
        {
            if (fields == null || fields.Count == 0) throw new ArgumentException("At least one field is required.", nameof(fields));
            List<object?> args = new List<object?> { id };
            foreach (KeyValuePair<string, string> field in fields)
            {
                args.Add(field.Key);
                args.Add(field.Value);
            }
            return (await RunAsync(client, container, key, "XADD", token, args.ToArray()).ConfigureAwait(false)).AsString() ?? String.Empty;
        }

        /// <summary>
        /// Append an entry to a stream (XADD).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes, for a key that is not valid UTF-8; an empty array is the empty key.</param>
        /// <param name="fields">Fields and values.</param>
        /// <param name="id">Entry id, or <c>*</c> to generate one.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The entry id.</returns>
        public static async Task<string> StreamAddAsync(this IPepperXCommandClient client, string container, byte[] key, IDictionary<string, string> fields, string id = "*", CancellationToken token = default)
        {
            if (fields == null || fields.Count == 0) throw new ArgumentException("At least one field is required.", nameof(fields));
            List<object?> args = new List<object?> { id };
            foreach (KeyValuePair<string, string> field in fields)
            {
                args.Add(field.Key);
                args.Add(field.Value);
            }
            return (await RunBytesAsync(client, container, key, "XADD", token, args.ToArray()).ConfigureAwait(false)).AsString() ?? String.Empty;
        }

        /// <summary>
        /// Read stream entries by id range (XRANGE).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="start">Start id, <c>-</c> for the first.</param>
        /// <param name="end">End id, <c>+</c> for the last.</param>
        /// <param name="count">Maximum entries, or null for all.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The entries.</returns>
        public static async Task<List<StreamEntry>> StreamRangeAsync(this IPepperXCommandClient client, string container, string key, string start = "-", string end = "+", long? count = null, CancellationToken token = default)
        {
            CommandReply reply = count.HasValue
                ? await RunAsync(client, container, key, "XRANGE", token, start, end, "COUNT", count.Value).ConfigureAwait(false)
                : await RunAsync(client, container, key, "XRANGE", token, start, end).ConfigureAwait(false);
            return Entries(reply);
        }

        /// <summary>
        /// Read stream entries by id range (XRANGE).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes, for a key that is not valid UTF-8; an empty array is the empty key.</param>
        /// <param name="start">Start id, <c>-</c> for the first.</param>
        /// <param name="end">End id, <c>+</c> for the last.</param>
        /// <param name="count">Maximum entries, or null for all.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The entries.</returns>
        public static async Task<List<StreamEntry>> StreamRangeAsync(this IPepperXCommandClient client, string container, byte[] key, string start = "-", string end = "+", long? count = null, CancellationToken token = default)
        {
            CommandReply reply = count.HasValue
                ? await RunBytesAsync(client, container, key, "XRANGE", token, start, end, "COUNT", count.Value).ConfigureAwait(false)
                : await RunBytesAsync(client, container, key, "XRANGE", token, start, end).ConfigureAwait(false);
            return Entries(reply);
        }

        /// <summary>
        /// The number of entries in a stream (XLEN).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The length.</returns>
        public static async Task<long> StreamLengthAsync(this IPepperXCommandClient client, string container, string key, CancellationToken token = default)
        {
            return (await RunAsync(client, container, key, "XLEN", token).ConfigureAwait(false)).AsInteger();
        }

        /// <summary>
        /// The number of entries in a stream (XLEN).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes, for a key that is not valid UTF-8; an empty array is the empty key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The length.</returns>
        public static async Task<long> StreamLengthAsync(this IPepperXCommandClient client, string container, byte[] key, CancellationToken token = default)
        {
            return (await RunBytesAsync(client, container, key, "XLEN", token).ConfigureAwait(false)).AsInteger();
        }

        /// <summary>
        /// Create a consumer group (XGROUP CREATE).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="group">Group name.</param>
        /// <param name="id">The last delivered id to start from: <c>$</c> for new entries only, <c>0</c> for all.</param>
        /// <param name="makeStream">Create the stream when it does not exist (MKSTREAM).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="CommandErrorException">The group already exists (BUSYGROUP).</exception>
        public static async Task StreamCreateGroupAsync(this IPepperXCommandClient client, string container, string key, string group, string id = "$", bool makeStream = true, CancellationToken token = default)
        {
            if (makeStream) await RunAsync(client, container, key, "XGROUP", token, "CREATE", group, id, "MKSTREAM").ConfigureAwait(false);
            else await RunAsync(client, container, key, "XGROUP", token, "CREATE", group, id).ConfigureAwait(false);
        }

        /// <summary>
        /// Create a consumer group (XGROUP CREATE).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes, for a key that is not valid UTF-8; an empty array is the empty key.</param>
        /// <param name="group">Group name.</param>
        /// <param name="id">The last delivered id to start from: <c>$</c> for new entries only, <c>0</c> for all.</param>
        /// <param name="makeStream">Create the stream when it does not exist (MKSTREAM).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="CommandErrorException">The group already exists (BUSYGROUP).</exception>
        public static async Task StreamCreateGroupAsync(this IPepperXCommandClient client, string container, byte[] key, string group, string id = "$", bool makeStream = true, CancellationToken token = default)
        {
            if (makeStream) await RunBytesAsync(client, container, key, "XGROUP", token, "CREATE", group, id, "MKSTREAM").ConfigureAwait(false);
            else await RunBytesAsync(client, container, key, "XGROUP", token, "CREATE", group, id).ConfigureAwait(false);
        }

        /// <summary>
        /// Read entries as a consumer of a group (XREADGROUP). Entries read with <c>&gt;</c> stay pending until
        /// acknowledged with <see cref="StreamAckAsync(IPepperXCommandClient, string, string, string, IEnumerable{string}, CancellationToken)"/>. The stream key travels after STREAMS, so this helper takes a text key; for a binary stream key, send XREADGROUP through the command interface with <c>ArgumentEncoding</c> Base64.
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="group">Group name.</param>
        /// <param name="consumer">Consumer name.</param>
        /// <param name="count">Maximum entries.</param>
        /// <param name="id"><c>&gt;</c> for new entries, or an id to re-read this consumer's pending entries.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The entries; empty when there are none.</returns>
        public static async Task<List<StreamEntry>> StreamReadGroupAsync(this IPepperXCommandClient client, string container, string key, string group, string consumer, long count = 10, string id = ">", CancellationToken token = default)
        {
            // XREADGROUP is keyless on the command interface: the stream key travels after STREAMS.
            CommandReply reply = await RunAsync(client, container, null, "XREADGROUP", token, "GROUP", group, consumer, "COUNT", count, "STREAMS", key, id).ConfigureAwait(false);
            if (reply.IsNull) return new List<StreamEntry>();
            Dictionary<string, CommandReply> streams = reply.AsMap();
            if (streams.TryGetValue(key, out CommandReply? entries)) return Entries(entries);
            return new List<StreamEntry>();
        }

        /// <summary>
        /// Acknowledge entries for a group (XACK).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="group">Group name.</param>
        /// <param name="ids">Entry ids.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The number of entries acknowledged.</returns>
        public static async Task<long> StreamAckAsync(this IPepperXCommandClient client, string container, string key, string group, IEnumerable<string> ids, CancellationToken token = default)
        {
            List<object?> args = new List<object?> { group };
            args.AddRange(Args(ids));
            return (await RunAsync(client, container, key, "XACK", token, args.ToArray()).ConfigureAwait(false)).AsInteger();
        }

        /// <summary>
        /// Acknowledge entries for a group (XACK).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes, for a key that is not valid UTF-8; an empty array is the empty key.</param>
        /// <param name="group">Group name.</param>
        /// <param name="ids">Entry ids.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The number of entries acknowledged.</returns>
        public static async Task<long> StreamAckAsync(this IPepperXCommandClient client, string container, byte[] key, string group, IEnumerable<string> ids, CancellationToken token = default)
        {
            List<object?> args = new List<object?> { group };
            args.AddRange(Args(ids));
            return (await RunBytesAsync(client, container, key, "XACK", token, args.ToArray()).ConfigureAwait(false)).AsInteger();
        }

        #endregion

        #region Public-Methods-Json

        /// <summary>
        /// Set a JSON document or a path inside one (JSON.SET).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="value">The value, serialized to JSON (a <see cref="JsonNode"/> is sent as is).</param>
        /// <param name="path">JSONPath; <c>$</c> is the whole document.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when set; false when a condition was not met.</returns>
        public static async Task<bool> JsonSetAsync(this IPepperXCommandClient client, string container, string key, object? value, string path = "$", CancellationToken token = default)
        {
            string json = value is JsonNode node ? node.ToJsonString() : JsonSerializer.Serialize(value, SdkJson.Options);
            CommandReply reply = await RunAsync(client, container, key, "JSON.SET", token, path, json).ConfigureAwait(false);
            return !reply.IsNull;
        }

        /// <summary>
        /// Set a JSON document or a path inside one (JSON.SET).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes, for a key that is not valid UTF-8; an empty array is the empty key.</param>
        /// <param name="value">The value, serialized to JSON (a <see cref="JsonNode"/> is sent as is).</param>
        /// <param name="path">JSONPath; <c>$</c> is the whole document.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when set; false when a condition was not met.</returns>
        public static async Task<bool> JsonSetAsync(this IPepperXCommandClient client, string container, byte[] key, object? value, string path = "$", CancellationToken token = default)
        {
            string json = value is JsonNode node ? node.ToJsonString() : JsonSerializer.Serialize(value, SdkJson.Options);
            CommandReply reply = await RunBytesAsync(client, container, key, "JSON.SET", token, path, json).ConfigureAwait(false);
            return !reply.IsNull;
        }

        /// <summary>
        /// Get a JSON document or the values at a path (JSON.GET). With no path the document itself is returned;
        /// with a <c>$</c> path the result is an array of the matches.
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="path">JSONPath, or null for the whole document.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The JSON, or null when the key does not exist.</returns>
        public static async Task<JsonNode?> JsonGetAsync(this IPepperXCommandClient client, string container, string key, string? path = null, CancellationToken token = default)
        {
            CommandReply reply = path == null
                ? await RunAsync(client, container, key, "JSON.GET", token).ConfigureAwait(false)
                : await RunAsync(client, container, key, "JSON.GET", token, path).ConfigureAwait(false);
            string? text = reply.AsString();
            return text == null ? null : JsonNode.Parse(text);
        }

        /// <summary>
        /// Get a JSON document or the values at a path (JSON.GET). With no path the document itself is returned;
        /// with a <c>$</c> path the result is an array of the matches.
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes, for a key that is not valid UTF-8; an empty array is the empty key.</param>
        /// <param name="path">JSONPath, or null for the whole document.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The JSON, or null when the key does not exist.</returns>
        public static async Task<JsonNode?> JsonGetAsync(this IPepperXCommandClient client, string container, byte[] key, string? path = null, CancellationToken token = default)
        {
            CommandReply reply = path == null
                ? await RunBytesAsync(client, container, key, "JSON.GET", token).ConfigureAwait(false)
                : await RunBytesAsync(client, container, key, "JSON.GET", token, path).ConfigureAwait(false);
            string? text = reply.AsString();
            return text == null ? null : JsonNode.Parse(text);
        }

        #endregion

        #region Public-Methods-Bloom

        /// <summary>
        /// Create a Bloom filter (BF.RESERVE).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="errorRate">False-positive rate, between 0 and 1.</param>
        /// <param name="capacity">Expected items.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task BloomReserveAsync(this IPepperXCommandClient client, string container, string key, double errorRate, long capacity, CancellationToken token = default)
        {
            await RunAsync(client, container, key, "BF.RESERVE", token, errorRate, capacity).ConfigureAwait(false);
        }

        /// <summary>
        /// Create a Bloom filter (BF.RESERVE).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes, for a key that is not valid UTF-8; an empty array is the empty key.</param>
        /// <param name="errorRate">False-positive rate, between 0 and 1.</param>
        /// <param name="capacity">Expected items.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task BloomReserveAsync(this IPepperXCommandClient client, string container, byte[] key, double errorRate, long capacity, CancellationToken token = default)
        {
            await RunBytesAsync(client, container, key, "BF.RESERVE", token, errorRate, capacity).ConfigureAwait(false);
        }

        /// <summary>
        /// Add an item to a Bloom filter (BF.ADD), creating it with defaults when missing.
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="item">Item.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the item was new; false when it may already have been added.</returns>
        public static async Task<bool> BloomAddAsync(this IPepperXCommandClient client, string container, string key, string item, CancellationToken token = default)
        {
            return (await RunAsync(client, container, key, "BF.ADD", token, item).ConfigureAwait(false)).AsBoolean();
        }

        /// <summary>
        /// Add an item to a Bloom filter (BF.ADD), creating it with defaults when missing.
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes, for a key that is not valid UTF-8; an empty array is the empty key.</param>
        /// <param name="item">Item.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the item was new; false when it may already have been added.</returns>
        public static async Task<bool> BloomAddAsync(this IPepperXCommandClient client, string container, byte[] key, string item, CancellationToken token = default)
        {
            return (await RunBytesAsync(client, container, key, "BF.ADD", token, item).ConfigureAwait(false)).AsBoolean();
        }

        /// <summary>
        /// Whether an item may be in a Bloom filter (BF.EXISTS).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="item">Item.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>False when the item is certainly absent; true when it may be present.</returns>
        public static async Task<bool> BloomExistsAsync(this IPepperXCommandClient client, string container, string key, string item, CancellationToken token = default)
        {
            return (await RunAsync(client, container, key, "BF.EXISTS", token, item).ConfigureAwait(false)).AsBoolean();
        }

        /// <summary>
        /// Whether an item may be in a Bloom filter (BF.EXISTS).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes, for a key that is not valid UTF-8; an empty array is the empty key.</param>
        /// <param name="item">Item.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>False when the item is certainly absent; true when it may be present.</returns>
        public static async Task<bool> BloomExistsAsync(this IPepperXCommandClient client, string container, byte[] key, string item, CancellationToken token = default)
        {
            return (await RunBytesAsync(client, container, key, "BF.EXISTS", token, item).ConfigureAwait(false)).AsBoolean();
        }

        #endregion

        #region Public-Methods-Time-Series

        /// <summary>
        /// Create a time series (TS.CREATE).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="retentionMs">Retention in milliseconds, or null to keep every sample.</param>
        /// <param name="labels">Labels, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task TimeSeriesCreateAsync(this IPepperXCommandClient client, string container, string key, long? retentionMs = null, IDictionary<string, string>? labels = null, CancellationToken token = default)
        {
            List<object?> args = new List<object?>();
            if (retentionMs.HasValue)
            {
                args.Add("RETENTION");
                args.Add(retentionMs.Value);
            }
            if (labels != null && labels.Count > 0)
            {
                args.Add("LABELS");
                foreach (KeyValuePair<string, string> label in labels)
                {
                    args.Add(label.Key);
                    args.Add(label.Value);
                }
            }
            await RunAsync(client, container, key, "TS.CREATE", token, args.ToArray()).ConfigureAwait(false);
        }

        /// <summary>
        /// Create a time series (TS.CREATE).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes, for a key that is not valid UTF-8; an empty array is the empty key.</param>
        /// <param name="retentionMs">Retention in milliseconds, or null to keep every sample.</param>
        /// <param name="labels">Labels, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task TimeSeriesCreateAsync(this IPepperXCommandClient client, string container, byte[] key, long? retentionMs = null, IDictionary<string, string>? labels = null, CancellationToken token = default)
        {
            List<object?> args = new List<object?>();
            if (retentionMs.HasValue)
            {
                args.Add("RETENTION");
                args.Add(retentionMs.Value);
            }
            if (labels != null && labels.Count > 0)
            {
                args.Add("LABELS");
                foreach (KeyValuePair<string, string> label in labels)
                {
                    args.Add(label.Key);
                    args.Add(label.Value);
                }
            }
            await RunBytesAsync(client, container, key, "TS.CREATE", token, args.ToArray()).ConfigureAwait(false);
        }

        /// <summary>
        /// Add a sample (TS.ADD), creating the series when missing.
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="value">The value.</param>
        /// <param name="timestamp">Timestamp in milliseconds since the Unix epoch, or null for the server's clock.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The sample's timestamp.</returns>
        public static async Task<long> TimeSeriesAddAsync(this IPepperXCommandClient client, string container, string key, double value, long? timestamp = null, CancellationToken token = default)
        {
            object ts = timestamp.HasValue ? (object)timestamp.Value : "*";
            return (await RunAsync(client, container, key, "TS.ADD", token, ts, value).ConfigureAwait(false)).AsInteger();
        }

        /// <summary>
        /// Add a sample (TS.ADD), creating the series when missing.
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes, for a key that is not valid UTF-8; an empty array is the empty key.</param>
        /// <param name="value">The value.</param>
        /// <param name="timestamp">Timestamp in milliseconds since the Unix epoch, or null for the server's clock.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The sample's timestamp.</returns>
        public static async Task<long> TimeSeriesAddAsync(this IPepperXCommandClient client, string container, byte[] key, double value, long? timestamp = null, CancellationToken token = default)
        {
            object ts = timestamp.HasValue ? (object)timestamp.Value : "*";
            return (await RunBytesAsync(client, container, key, "TS.ADD", token, ts, value).ConfigureAwait(false)).AsInteger();
        }

        /// <summary>
        /// Read samples in a time range (TS.RANGE), optionally aggregated into buckets.
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="from">Start timestamp in milliseconds, or null for the first sample.</param>
        /// <param name="to">End timestamp in milliseconds, or null for the last sample.</param>
        /// <param name="aggregation">Aggregation such as <c>avg</c>, <c>sum</c>, or <c>max</c>, or null for raw samples.</param>
        /// <param name="bucketMs">Bucket duration in milliseconds, required with an aggregation.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The samples.</returns>
        public static async Task<List<TimeSeriesSample>> TimeSeriesRangeAsync(this IPepperXCommandClient client, string container, string key, long? from = null, long? to = null, string? aggregation = null, long? bucketMs = null, CancellationToken token = default)
        {
            List<object?> args = new List<object?> { from.HasValue ? (object)from.Value : "-", to.HasValue ? (object)to.Value : "+" };
            if (!String.IsNullOrEmpty(aggregation))
            {
                if (!bucketMs.HasValue) throw new ArgumentException("A bucket duration is required with an aggregation.", nameof(bucketMs));
                args.Add("AGGREGATION");
                args.Add(aggregation);
                args.Add(bucketMs.Value);
            }

            CommandReply reply = await RunAsync(client, container, key, "TS.RANGE", token, args.ToArray()).ConfigureAwait(false);
            List<TimeSeriesSample> samples = new List<TimeSeriesSample>();
            foreach (CommandReply item in reply.AsArray())
            {
                List<CommandReply> pair = item.AsArray();
                if (pair.Count >= 2) samples.Add(new TimeSeriesSample(pair[0].AsInteger(), pair[1].AsDouble()));
            }
            return samples;
        }

        /// <summary>
        /// Read samples in a time range (TS.RANGE), optionally aggregated into buckets.
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes, for a key that is not valid UTF-8; an empty array is the empty key.</param>
        /// <param name="from">Start timestamp in milliseconds, or null for the first sample.</param>
        /// <param name="to">End timestamp in milliseconds, or null for the last sample.</param>
        /// <param name="aggregation">Aggregation such as <c>avg</c>, <c>sum</c>, or <c>max</c>, or null for raw samples.</param>
        /// <param name="bucketMs">Bucket duration in milliseconds, required with an aggregation.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The samples.</returns>
        public static async Task<List<TimeSeriesSample>> TimeSeriesRangeAsync(this IPepperXCommandClient client, string container, byte[] key, long? from = null, long? to = null, string? aggregation = null, long? bucketMs = null, CancellationToken token = default)
        {
            List<object?> args = new List<object?> { from.HasValue ? (object)from.Value : "-", to.HasValue ? (object)to.Value : "+" };
            if (!String.IsNullOrEmpty(aggregation))
            {
                if (!bucketMs.HasValue) throw new ArgumentException("A bucket duration is required with an aggregation.", nameof(bucketMs));
                args.Add("AGGREGATION");
                args.Add(aggregation);
                args.Add(bucketMs.Value);
            }

            CommandReply reply = await RunBytesAsync(client, container, key, "TS.RANGE", token, args.ToArray()).ConfigureAwait(false);
            List<TimeSeriesSample> samples = new List<TimeSeriesSample>();
            foreach (CommandReply item in reply.AsArray())
            {
                List<CommandReply> pair = item.AsArray();
                if (pair.Count >= 2) samples.Add(new TimeSeriesSample(pair[0].AsInteger(), pair[1].AsDouble()));
            }
            return samples;
        }

        #endregion

        #region Public-Methods-Vectors

        /// <summary>
        /// Add an element to a vector set (VADD), creating it when missing.
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="element">Element name.</param>
        /// <param name="vector">The vector; its length is the set's dimensions.</param>
        /// <param name="attributes">JSON attributes, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the element was added; false when it was updated.</returns>
        public static async Task<bool> VectorAddAsync(this IPepperXCommandClient client, string container, string key, string element, float[] vector, object? attributes = null, CancellationToken token = default)
        {
            if (vector == null || vector.Length == 0) throw new ArgumentException("A vector is required.", nameof(vector));
            List<object?> args = new List<object?> { "VALUES", vector.Length };
            foreach (float component in vector) args.Add(component);
            args.Add(element);
            if (attributes != null)
            {
                args.Add("SETATTR");
                args.Add(attributes is JsonNode node ? node.ToJsonString() : attributes is string text ? text : JsonSerializer.Serialize(attributes, SdkJson.Options));
            }
            return (await RunAsync(client, container, key, "VADD", token, args.ToArray()).ConfigureAwait(false)).AsBoolean();
        }

        /// <summary>
        /// Add an element to a vector set (VADD), creating it when missing.
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes, for a key that is not valid UTF-8; an empty array is the empty key.</param>
        /// <param name="element">Element name.</param>
        /// <param name="vector">The vector; its length is the set's dimensions.</param>
        /// <param name="attributes">JSON attributes, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the element was added; false when it was updated.</returns>
        public static async Task<bool> VectorAddAsync(this IPepperXCommandClient client, string container, byte[] key, string element, float[] vector, object? attributes = null, CancellationToken token = default)
        {
            if (vector == null || vector.Length == 0) throw new ArgumentException("A vector is required.", nameof(vector));
            List<object?> args = new List<object?> { "VALUES", vector.Length };
            foreach (float component in vector) args.Add(component);
            args.Add(element);
            if (attributes != null)
            {
                args.Add("SETATTR");
                args.Add(attributes is JsonNode node ? node.ToJsonString() : attributes is string text ? text : JsonSerializer.Serialize(attributes, SdkJson.Options));
            }
            return (await RunBytesAsync(client, container, key, "VADD", token, args.ToArray()).ConfigureAwait(false)).AsBoolean();
        }

        /// <summary>
        /// The elements most similar to a vector (VSIM ... VALUES ... WITHSCORES COUNT n).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="vector">The query vector.</param>
        /// <param name="count">Maximum matches.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The matches, most similar first.</returns>
        public static async Task<List<VectorMatch>> VectorSimilarAsync(this IPepperXCommandClient client, string container, string key, float[] vector, long count = 10, CancellationToken token = default)
        {
            if (vector == null || vector.Length == 0) throw new ArgumentException("A vector is required.", nameof(vector));
            List<object?> args = new List<object?> { "VALUES", vector.Length };
            foreach (float component in vector) args.Add(component);
            args.Add("WITHSCORES");
            args.Add("COUNT");
            args.Add(count);
            return Matches(await RunAsync(client, container, key, "VSIM", token, args.ToArray()).ConfigureAwait(false));
        }

        /// <summary>
        /// The elements most similar to a vector (VSIM ... VALUES ... WITHSCORES COUNT n).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes, for a key that is not valid UTF-8; an empty array is the empty key.</param>
        /// <param name="vector">The query vector.</param>
        /// <param name="count">Maximum matches.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The matches, most similar first.</returns>
        public static async Task<List<VectorMatch>> VectorSimilarAsync(this IPepperXCommandClient client, string container, byte[] key, float[] vector, long count = 10, CancellationToken token = default)
        {
            if (vector == null || vector.Length == 0) throw new ArgumentException("A vector is required.", nameof(vector));
            List<object?> args = new List<object?> { "VALUES", vector.Length };
            foreach (float component in vector) args.Add(component);
            args.Add("WITHSCORES");
            args.Add("COUNT");
            args.Add(count);
            return Matches(await RunBytesAsync(client, container, key, "VSIM", token, args.ToArray()).ConfigureAwait(false));
        }

        /// <summary>
        /// The elements most similar to an existing element (VSIM ... ELE ... WITHSCORES COUNT n).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="element">The element to compare against.</param>
        /// <param name="count">Maximum matches.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The matches, most similar first (the element itself included).</returns>
        public static async Task<List<VectorMatch>> VectorSimilarAsync(this IPepperXCommandClient client, string container, string key, string element, long count = 10, CancellationToken token = default)
        {
            return Matches(await RunAsync(client, container, key, "VSIM", token, "ELE", element, "WITHSCORES", "COUNT", count).ConfigureAwait(false));
        }

        /// <summary>
        /// The elements most similar to an existing element (VSIM ... ELE ... WITHSCORES COUNT n).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes, for a key that is not valid UTF-8; an empty array is the empty key.</param>
        /// <param name="element">The element to compare against.</param>
        /// <param name="count">Maximum matches.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The matches, most similar first (the element itself included).</returns>
        public static async Task<List<VectorMatch>> VectorSimilarAsync(this IPepperXCommandClient client, string container, byte[] key, string element, long count = 10, CancellationToken token = default)
        {
            return Matches(await RunBytesAsync(client, container, key, "VSIM", token, "ELE", element, "WITHSCORES", "COUNT", count).ConfigureAwait(false));
        }

        #endregion

        #region Public-Methods-Search

        /// <summary>
        /// Query a search index (FT.SEARCH). Named SearchIndexAsync because SearchAsync searches object metadata.
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name; every key the index covers must be in it.</param>
        /// <param name="index">Index name.</param>
        /// <param name="query">Query, for example <c>@name:Ada</c>.</param>
        /// <param name="arguments">Further FT.SEARCH arguments, for example <c>LIMIT 0 10</c>.</param>
        /// <returns>The raw reply.</returns>
        public static Task<CommandReply> SearchIndexAsync(this IPepperXCommandClient client, string container, string index, string query, params object?[] arguments)
        {
            return KeylessAsync(client, container, "FT.SEARCH", index, query, arguments);
        }

        /// <summary>
        /// Aggregate over a search index (FT.AGGREGATE).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="index">Index name.</param>
        /// <param name="query">Query.</param>
        /// <param name="arguments">Further FT.AGGREGATE arguments, for example <c>GROUPBY 1 @city</c>.</param>
        /// <returns>The raw reply.</returns>
        public static Task<CommandReply> AggregateIndexAsync(this IPepperXCommandClient client, string container, string index, string query, params object?[] arguments)
        {
            return KeylessAsync(client, container, "FT.AGGREGATE", index, query, arguments);
        }

        /// <summary>
        /// The search indexes in a container (FT._LIST).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Index names.</returns>
        public static async Task<List<string>> ListIndexesAsync(this IPepperXCommandClient client, string container, CancellationToken token = default)
        {
            return Strings(await RunAsync(client, container, null, "FT._LIST", token).ConfigureAwait(false));
        }

        /// <summary>
        /// A search index's details (FT.INFO).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="index">Index name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The raw reply; use <see cref="CommandReply.AsMap"/> for its fields, or
        /// <see cref="SearchIndexInfoAsync"/> for a typed report.</returns>
        public static Task<CommandReply> IndexInfoAsync(this IPepperXCommandClient client, string container, string index, CancellationToken token = default)
        {
            return RunAsync(client, container, null, "FT.INFO", token, index);
        }

        /// <summary>
        /// A search index's definition and statistics (FT.INFO), typed.
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="index">Index name or alias.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The report.</returns>
        /// <exception cref="CommandErrorException">The index does not exist (<c>SEARCH_INDEX_NOT_FOUND</c>).</exception>
        public static async Task<SearchIndexInfo> SearchIndexInfoAsync(this IPepperXCommandClient client, string container, string index, CancellationToken token = default)
        {
            return SearchIndexInfo.Parse(await RunAsync(client, container, null, "FT.INFO", token, index).ConfigureAwait(false));
        }

        #endregion

        #region Private-Methods

        private static Task<CommandReply> RunAsync(IPepperXCommandClient client, string container, string? key, string command, CancellationToken token, params object?[] arguments)
        {
            if (client == null) throw new ArgumentNullException(nameof(client));
            return client.ExecuteCommandAsync(container, new CommandRequest(key, command, arguments), token);
        }

        private static Task<CommandReply> RunBytesAsync(IPepperXCommandClient client, string container, byte[] key, string command, CancellationToken token, params object?[] arguments)
        {
            if (client == null) throw new ArgumentNullException(nameof(client));
            if (key == null) throw new ArgumentNullException(nameof(key));
            return client.ExecuteCommandAsync(container, CommandRequest.ForKeyBytes(key, command, arguments), token);
        }

        private static Task<CommandReply> KeylessAsync(IPepperXCommandClient client, string container, string command, string index, string query, object?[]? arguments)
        {
            List<object?> args = new List<object?> { index, query };
            if (arguments != null) args.AddRange(arguments);
            return RunAsync(client, container, null, command, CancellationToken.None, args.ToArray());
        }

        private static object?[] Args(IEnumerable<string> values)
        {
            if (values == null) throw new ArgumentNullException(nameof(values));
            List<object?> args = new List<object?>();
            foreach (string value in values) args.Add(value);
            if (args.Count == 0) throw new ArgumentException("At least one value is required.", nameof(values));
            return args.ToArray();
        }

        private static object ScoreArgument(double score)
        {
            if (Double.IsPositiveInfinity(score)) return "+inf";
            if (Double.IsNegativeInfinity(score)) return "-inf";
            return score;
        }

        private static List<string> Strings(CommandReply reply)
        {
            List<string> result = new List<string>();
            foreach (CommandReply item in reply.AsArray()) result.Add(item.AsString() ?? String.Empty);
            return result;
        }

        private static List<StreamEntry> Entries(CommandReply reply)
        {
            List<StreamEntry> entries = new List<StreamEntry>();
            foreach (CommandReply item in reply.AsArray())
            {
                List<CommandReply> pair = item.AsArray();
                if (pair.Count < 2) continue;
                List<string> fields = pair[1].IsNull ? new List<string>() : Strings(pair[1]);
                entries.Add(new StreamEntry(pair[0].AsString() ?? String.Empty, fields));
            }
            return entries;
        }

        private static List<VectorMatch> Matches(CommandReply reply)
        {
            List<VectorMatch> matches = new List<VectorMatch>();
            foreach (KeyValuePair<string, CommandReply> match in reply.AsMap()) matches.Add(new VectorMatch(match.Key, match.Value.AsDouble()));
            matches.Sort((a, b) => b.Score.CompareTo(a.Score));
            return matches;
        }

        private static long PageSize(ValueEnvelope value)
        {
            switch (value)
            {
                case HashValue h: return h.Fields.Count;
                case ListValue l: return l.Items.Count;
                case SetValue s: return s.Members.Count;
                case SortedSetValue z: return z.Entries.Count;
                case StreamValue x: return x.Entries.Count;
                case TimeSeriesValue t: return t.Samples.Count;
                case VectorSetValue v: return v.Elements.Count;
                default: return 0;
            }
        }

        #endregion
    }
}
