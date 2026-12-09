namespace PepperX.Warden.Core.Security
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One HTTP route of the operation scope map: a method and a path template such as
    /// <c>/v1.0/containers/{container}/object</c>, where a <c>{name}</c> segment matches one non-empty path segment.
    /// Literal segments compare ignoring case. Immutable and thread-safe.
    /// </summary>
    public sealed class RouteTemplate
    {
        /// <summary>
        /// HTTP method, upper case. Never null.
        /// </summary>
        public string Method { get; }

        /// <summary>
        /// Path template. Never null.
        /// </summary>
        public string Template { get; }

        /// <summary>
        /// The operation the route costs. Never null.
        /// </summary>
        public OperationScope Scope { get; }

        /// <summary>
        /// Number of literal segments; a more literal template wins over a less literal one.
        /// </summary>
        public int LiteralCount { get; }

        private readonly string[] _Segments;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="method">HTTP method.</param>
        /// <param name="template">Path template beginning with <c>/</c>.</param>
        /// <param name="scope">Operation scope.</param>
        /// <exception cref="ArgumentException">The method or template is null or empty, or the template does not begin
        /// with <c>/</c>.</exception>
        /// <exception cref="ArgumentNullException"><paramref name="scope"/> is null.</exception>
        public RouteTemplate(string method, string template, OperationScope scope)
        {
            ArgumentException.ThrowIfNullOrEmpty(method);
            ArgumentException.ThrowIfNullOrEmpty(template);
            if (template[0] != '/') throw new ArgumentException("A template begins with '/'.", nameof(template));
            Method = method.ToUpperInvariant();
            Template = template;
            Scope = scope ?? throw new ArgumentNullException(nameof(scope));
            _Segments = Split(template);
            int literals = 0;
            foreach (string s in _Segments)
            {
                if (!IsParameter(s)) literals++;
            }

            LiteralCount = literals;
        }

        /// <summary>
        /// Match a request.
        /// </summary>
        /// <param name="method">HTTP method.</param>
        /// <param name="path">Request path, with or without a query string.</param>
        /// <param name="parameters">The template parameters (URL-decoded) on a match, otherwise null.</param>
        /// <returns>True on a match.</returns>
        public bool TryMatch(string method, string path, out Dictionary<string, string>? parameters)
        {
            parameters = null;
            if (String.IsNullOrEmpty(method) || String.IsNullOrEmpty(path)) return false;
            if (!String.Equals(method, Method, StringComparison.OrdinalIgnoreCase)) return false;
            string[] segments = Split(StripQuery(path));
            if (segments.Length != _Segments.Length) return false;
            Dictionary<string, string> found = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i < segments.Length; i++)
            {
                if (IsParameter(_Segments[i]))
                {
                    if (segments[i].Length == 0) return false;
                    found[_Segments[i].Substring(1, _Segments[i].Length - 2)] = Uri.UnescapeDataString(segments[i]);
                }
                else if (!String.Equals(_Segments[i], segments[i], StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            parameters = found;
            return true;
        }

        /// <inheritdoc />
        public override string ToString()
        {
            return Method + " " + Template;
        }

        private static bool IsParameter(string segment)
        {
            return segment.Length > 2 && segment[0] == '{' && segment[segment.Length - 1] == '}';
        }

        private static string StripQuery(string path)
        {
            int q = path.IndexOf('?');
            return q < 0 ? path : path.Substring(0, q);
        }

        private static string[] Split(string path)
        {
            string trimmed = path.Trim('/');
            if (trimmed.Length == 0) return new string[0];
            return trimmed.Split('/');
        }
    }
}
