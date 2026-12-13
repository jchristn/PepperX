namespace PepperX.Core.S3
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Globalization;
    using System.Text;
    using System.Text.Json;

    /// <summary>
    /// The policy of a browser-based POST upload (S20, Amazon S3 <c>PostObject</c>): its expiration and conditions, decoded
    /// from the base64 <c>policy</c> form field, and the checks Amazon S3 makes against the form. A node (behind no
    /// Warden) and Warden both decide from this class, so they agree. Thread-safe once parsed.
    /// </summary>
    public sealed class S3PostPolicy
    {
        #region Public-Members

        /// <summary>Amazon S3's message for a file above <c>content-length-range</c> (probe POST-9).</summary>
        public const string TooLargeMessage = "Your proposed upload exceeds the maximum allowed size";

        /// <summary>Amazon S3's message for a file below <c>content-length-range</c> (probe POST-9).</summary>
        public const string TooSmallMessage = "Your proposed upload is smaller than the minimum allowed size";

        /// <summary>When the policy stops being valid, UTC.</summary>
        public DateTime ExpirationUtc { get; private set; } = DateTime.MinValue;

        /// <summary>Conditions, in the order the policy lists them. Never null.</summary>
        public IReadOnlyList<S3PostPolicyCondition> Conditions
        {
            get
            {
                return _Conditions;
            }
        }

        /// <summary>The largest smallest size of every <c>content-length-range</c>, or null when there is none.</summary>
        public long? MinimumLength { get; private set; } = null;

        /// <summary>The smallest largest size of every <c>content-length-range</c>, or null when there is none.</summary>
        public long? MaximumLength { get; private set; } = null;

        #endregion

        #region Private-Members

        private readonly List<S3PostPolicyCondition> _Conditions = new List<S3PostPolicyCondition>();

        // Fields every form may carry without a condition naming them (Amazon S3's list), besides x-ignore-*.
        private static readonly HashSet<string> _ExemptFields = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "policy", "x-amz-signature", "signature", "AWSAccessKeyId", "file"
        };

        private const string IgnorePrefix = "x-ignore-";

        #endregion

        #region Constructors-and-Factories

        private S3PostPolicy()
        {
        }

        /// <summary>
        /// Decode a policy as the <c>policy</c> form field carries it (base64 JSON).
        /// </summary>
        /// <param name="base64">The field's value.</param>
        /// <returns>The policy.</returns>
        /// <exception cref="S3PostException"><c>400 InvalidPolicyDocument</c> with Amazon S3's message when it cannot be
        /// decoded or has no expiration.</exception>
        public static S3PostPolicy Parse(string? base64)
        {
            string json;
            try
            {
                json = Encoding.UTF8.GetString(Convert.FromBase64String(base64 ?? String.Empty));
            }
            catch (FormatException)
            {
                throw Invalid("Invalid Policy: invalid Base64 encoding.");
            }

            S3PostPolicy policy = new S3PostPolicy();
            try
            {
                using (JsonDocument doc = JsonDocument.Parse(json))
                {
                    if (doc.RootElement.ValueKind != JsonValueKind.Object) throw Invalid("Invalid Policy: Invalid JSON.");

                    JsonElement expiration;
                    if (!doc.RootElement.TryGetProperty("expiration", out expiration) || expiration.ValueKind != JsonValueKind.String)
                    {
                        throw Invalid("Invalid Policy: Policy missing expiration.");
                    }

                    DateTime expires;
                    if (!DateTime.TryParse(expiration.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out expires))
                    {
                        throw Invalid("Invalid Policy: Invalid 'expiration' value: '" + expiration.GetString() + "'");
                    }

                    policy.ExpirationUtc = DateTime.SpecifyKind(expires, DateTimeKind.Utc);

                    JsonElement conditions;
                    if (doc.RootElement.TryGetProperty("conditions", out conditions))
                    {
                        if (conditions.ValueKind != JsonValueKind.Array) throw Invalid("Invalid Policy: Invalid JSON.");
                        foreach (JsonElement c in conditions.EnumerateArray()) policy.AddCondition(c);
                    }
                }
            }
            catch (JsonException)
            {
                throw Invalid("Invalid Policy: Invalid JSON.");
            }

            return policy;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Check a form against the policy as Amazon S3 does, before the file is read: the expiration, every
        /// <c>eq</c> and <c>starts-with</c> condition, and that every form field other than <c>policy</c>,
        /// <c>x-amz-signature</c>, <c>signature</c>, <c>AWSAccessKeyId</c>, <c>file</c>, and <c>x-ignore-*</c> is named by
        /// a condition. Field names are compared without regard to case. Amazon S3 compares the values after
        /// <c>${filename}</c> is replaced (probe POST-1), so pass <see cref="S3PostForm.Substituted"/> fields.
        /// <c>content-length-range</c> is checked by <see cref="CheckLength(long, bool)"/>.
        /// </summary>
        /// <param name="fields">Form fields before the file.</param>
        /// <param name="bucket">The bucket the form was posted to, which <c>$bucket</c> conditions compare against.</param>
        /// <param name="nowUtc">The current time, UTC.</param>
        /// <exception cref="ArgumentNullException"><paramref name="fields"/> or <paramref name="bucket"/> is null.</exception>
        /// <exception cref="S3PostException"><c>403 AccessDenied</c> with Amazon S3's "Invalid according to Policy"
        /// message.</exception>
        public void Evaluate(NameValueCollection fields, string bucket, DateTime nowUtc)
        {
            ArgumentNullException.ThrowIfNull(fields);
            ArgumentNullException.ThrowIfNull(bucket);
            if (nowUtc.ToUniversalTime() > ExpirationUtc) throw Denied("Invalid according to Policy: Policy expired.");

            HashSet<string> named = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (S3PostPolicyCondition c in _Conditions)
            {
                if (c.Field == null) continue;
                named.Add(c.Field);
                string? actual = String.Equals(c.Field, "bucket", StringComparison.OrdinalIgnoreCase) ? bucket : FieldValue(fields, c.Field);
                bool ok = String.Equals(c.Operator, S3PostPolicyCondition.Equal, StringComparison.Ordinal)
                    ? String.Equals(actual ?? String.Empty, c.Value ?? String.Empty, StringComparison.Ordinal)
                    : StartsWith(c.Field, actual, c.Value ?? String.Empty);
                if (!ok) throw Denied("Invalid according to Policy: Policy Condition failed: " + c.ToString());
            }

            List<string> extra = new List<string>();
            foreach (string? name in fields.AllKeys)
            {
                if (name == null || _ExemptFields.Contains(name)) continue;
                if (name.StartsWith(IgnorePrefix, StringComparison.OrdinalIgnoreCase)) continue;
                if (!named.Contains(name)) extra.Add(name);
            }

            if (extra.Count > 0) throw Denied("Invalid according to Policy: Extra input fields: " + String.Join(", ", extra));
        }

        /// <summary>
        /// Check a file size against every <c>content-length-range</c>.
        /// </summary>
        /// <param name="length">Size in bytes (so far, or in all).</param>
        /// <param name="complete">True when <paramref name="length"/> is the whole file, so the smallest size applies.</param>
        /// <exception cref="S3PostException"><c>400 EntityTooLarge</c> or <c>400 EntityTooSmall</c>.</exception>
        public void CheckLength(long length, bool complete)
        {
            CheckLength(MinimumLength, MaximumLength, length, complete);
        }

        /// <summary>
        /// Check a file size against a smallest and a largest size, with Amazon S3's errors.
        /// </summary>
        /// <param name="minimum">Smallest size, or null.</param>
        /// <param name="maximum">Largest size, or null.</param>
        /// <param name="length">Size in bytes (so far, or in all).</param>
        /// <param name="complete">True when <paramref name="length"/> is the whole file.</param>
        /// <exception cref="S3PostException"><c>400 EntityTooLarge</c> or <c>400 EntityTooSmall</c>.</exception>
        public static void CheckLength(long? minimum, long? maximum, long length, bool complete)
        {
            // Amazon S3 adds ProposedSize and MaxSizeAllowed or MinSizeAllowed to the error (probe POST-9).
            if (maximum != null && length > maximum.Value)
            {
                S3PostException large = new S3PostException(400, S3ErrorCodes.EntityTooLarge, TooLargeMessage);
                large.Elements.Add(new KeyValuePair<string, string>("ProposedSize", length.ToString(CultureInfo.InvariantCulture)));
                large.Elements.Add(new KeyValuePair<string, string>("MaxSizeAllowed", maximum.Value.ToString(CultureInfo.InvariantCulture)));
                throw large;
            }

            if (complete && minimum != null && length < minimum.Value)
            {
                S3PostException small = new S3PostException(400, S3ErrorCodes.EntityTooSmall, TooSmallMessage);
                small.Elements.Add(new KeyValuePair<string, string>("ProposedSize", length.ToString(CultureInfo.InvariantCulture)));
                small.Elements.Add(new KeyValuePair<string, string>("MinSizeAllowed", minimum.Value.ToString(CultureInfo.InvariantCulture)));
                throw small;
            }
        }

        #endregion

        #region Private-Methods

        private void AddCondition(JsonElement c)
        {
            if (c.ValueKind == JsonValueKind.Object)
            {
                // {"field": "value"} is eq. Amazon S3 refuses an object with no property or more than one (probe POST-11).
                List<JsonProperty> properties = new List<JsonProperty>(c.EnumerateObject());
                if (properties.Count != 1) throw Invalid("Invalid Policy: Invalid Simple-Condition: Simple-Conditions must have exactly one property specified.");
                _Conditions.Add(new S3PostPolicyCondition(S3PostPolicyCondition.Equal, properties[0].Name.TrimStart('$'), ScalarText(properties[0].Value)));
                return;
            }

            if (c.ValueKind != JsonValueKind.Array) throw Invalid("Invalid Policy: Invalid JSON.");
            List<JsonElement> items = new List<JsonElement>(c.EnumerateArray());
            if (items.Count != 3) throw Invalid("Invalid Policy: Invalid JSON.");

            string op = (ScalarText(items[0]) ?? String.Empty).ToLowerInvariant();
            if (op == S3PostPolicyCondition.ContentLengthRange)
            {
                long minimum = ScalarLong(items[1]);
                long maximum = ScalarLong(items[2]);
                _Conditions.Add(new S3PostPolicyCondition(minimum, maximum));
                MinimumLength = MinimumLength == null ? minimum : Math.Max(MinimumLength.Value, minimum);
                MaximumLength = MaximumLength == null ? maximum : Math.Min(MaximumLength.Value, maximum);
                return;
            }

            if (op != S3PostPolicyCondition.Equal && op != S3PostPolicyCondition.StartsWith)
            {
                throw Invalid("Invalid Policy: Invalid Condition: unknown operation '" + ScalarText(items[0]) + "'.");
            }

            string field = ScalarText(items[1]) ?? String.Empty;
            if (!field.StartsWith("$", StringComparison.Ordinal) || field.Length < 2) throw Invalid("Invalid Policy: Invalid JSON.");
            _Conditions.Add(new S3PostPolicyCondition(op, field.Substring(1), ScalarText(items[2])));
        }

        private static string? FieldValue(NameValueCollection fields, string name)
        {
            foreach (string? key in fields.AllKeys)
            {
                if (key != null && String.Equals(key, name, StringComparison.OrdinalIgnoreCase)) return fields[key];
            }

            return null;
        }

        private static bool StartsWith(string field, string? actual, string prefix)
        {
            if (actual == null) return prefix.Length == 0;

            // Amazon S3 checks each value of a comma-separated Content-Type on its own.
            if (String.Equals(field, "Content-Type", StringComparison.OrdinalIgnoreCase))
            {
                foreach (string part in actual.Split(','))
                {
                    if (!part.Trim().StartsWith(prefix, StringComparison.Ordinal)) return false;
                }

                return true;
            }

            return actual.StartsWith(prefix, StringComparison.Ordinal);
        }

        private static string? ScalarText(JsonElement e)
        {
            if (e.ValueKind == JsonValueKind.String) return e.GetString();
            if (e.ValueKind == JsonValueKind.Null) return null;
            return e.GetRawText();
        }

        private static long ScalarLong(JsonElement e)
        {
            long n;
            if (e.ValueKind == JsonValueKind.Number && e.TryGetInt64(out n) && n >= 0) return n;
            if (e.ValueKind == JsonValueKind.String && Int64.TryParse(e.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out n)) return n;
            throw Invalid("Invalid Policy: Invalid content-length-range.");
        }

        private static S3PostException Invalid(string message)
        {
            return new S3PostException(400, S3ErrorCodes.InvalidPolicyDocument, message);
        }

        private static S3PostException Denied(string message)
        {
            return new S3PostException(403, S3ErrorCodes.AccessDenied, message);
        }

        #endregion
    }
}
