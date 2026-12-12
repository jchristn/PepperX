namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Net.Http;
    using System.Text;

    /// <summary>
    /// An S3 request whose body is an XML document (<c>DeleteObjects</c>, tagging, bucket configuration), as the
    /// <c>Content-MD5</c> cases through Warden send it. Immutable.
    /// </summary>
    public sealed class S3DocumentRequest
    {
        #region Public-Members

        /// <summary>
        /// Operation name, for messages.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// HTTP method.
        /// </summary>
        public HttpMethod Method { get; }

        /// <summary>
        /// Path, starting with <c>/</c>.
        /// </summary>
        public string Path { get; }

        /// <summary>
        /// Query string without the leading <c>?</c>, as signed.
        /// </summary>
        public string Query { get; }

        /// <summary>
        /// The document, UTF-8.
        /// </summary>
        public byte[] Body { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the request.
        /// </summary>
        /// <param name="name">Operation name.</param>
        /// <param name="method">HTTP method.</param>
        /// <param name="path">Path, starting with <c>/</c>.</param>
        /// <param name="query">Query string without the leading <c>?</c>.</param>
        /// <param name="xml">The document.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public S3DocumentRequest(string name, HttpMethod method, string path, string query, string xml)
        {
            Name = name ?? throw new ArgumentNullException(nameof(name));
            Method = method ?? throw new ArgumentNullException(nameof(method));
            Path = path ?? throw new ArgumentNullException(nameof(path));
            Query = query ?? throw new ArgumentNullException(nameof(query));
            Body = Encoding.UTF8.GetBytes(xml ?? throw new ArgumentNullException(nameof(xml)));
        }

        #endregion
    }
}
