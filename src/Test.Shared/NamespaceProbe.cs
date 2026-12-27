namespace Test.Shared
{
    using System;
    using System.Net.Http;
    using System.Net.Http.Headers;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Database.Memory;
    using PepperX.Core.Enums;
    using PepperX.Core.Memory;
    using PepperX.Core.Models;
    using Touchstone.Core;

    /// <summary>
    /// The namespace of a running <see cref="RestTestServer"/>, read the way the file protocols read it (archive/FILE_PROTOCOLS_PLAN.md
    /// FP3): the Durable server's entry tree through a driver of its own on the same database, or the Memory server's key index.
    /// Makes symbolic links the way <c>FsNamespaceService.CreateAsync</c> does: an object written over REST with the link
    /// content type and its target as content, then marked. Dispose it before the server.
    /// </summary>
    public sealed class NamespaceProbe : IAsyncDisposable
    {
        #region Private-Members

        private readonly RestTestServer _Server;
        private readonly IMetadataDatabaseDriver? _Driver;
        private readonly INamespaceMethods _Names;

        #endregion

        #region Constructors-and-Factories

        private NamespaceProbe(RestTestServer server, IMetadataDatabaseDriver? driver, INamespaceMethods names)
        {
            _Server = server;
            _Driver = driver;
            _Names = names;
        }

        /// <summary>
        /// Open the namespace of a server.
        /// </summary>
        /// <param name="server">Server.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The probe; dispose it.</returns>
        public static async Task<NamespaceProbe> OpenAsync(RestTestServer server, CancellationToken token)
        {
            if (server == null) throw new ArgumentNullException(nameof(server));
            if (server.Target == TestTargetEnum.Memory)
            {
                MemoryStore store = server.Server.MemoryStore ?? throw new InvalidOperationException("The Memory server has no store.");
                return new NamespaceProbe(server, null, new MemoryNamespaceMethods(store));
            }
            IMetadataDatabaseDriver driver = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(server.Settings!.Database, null, token).ConfigureAwait(false);
            INamespaceMethods names = driver.Namespace ?? throw new InvalidOperationException("The Durable driver has no namespace.");
            return new NamespaceProbe(server, driver, names);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Make a symbolic link at a key.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key of the link.</param>
        /// <param name="target">Link target.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task LinkAsync(string container, string key, string target, CancellationToken token)
        {
            using (ByteArrayContent body = new ByteArrayContent(Encoding.UTF8.GetBytes(target)))
            {
                body.Headers.ContentType = new MediaTypeHeaderValue(MemoryNamespaceMethods.SymlinkContentType);
                HttpResponseMessage written = await _Server.Client.PutAsync("/v1.0/containers/" + container + "/object?key=" + Uri.EscapeDataString(key), body, token).ConfigureAwait(false);
                Check.True(written.IsSuccessStatusCode, "link '" + key + "' written: " + (int)written.StatusCode);
            }
            Check.True(await _Names.MarkSymlinkAsync(await IdAsync(container, token).ConfigureAwait(false), key, target, token).ConfigureAwait(false), "link '" + key + "' marked");
        }

        /// <summary>
        /// The kind of the live name at a key, or null when there is none.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Kind, or null.</returns>
        public async Task<FsEntryKindEnum?> KindAsync(string container, string key, CancellationToken token)
        {
            FsEntry? entry = await _Names.LookupAsync(await IdAsync(container, token).ConfigureAwait(false), key, token).ConfigureAwait(false);
            return entry?.Kind;
        }

        /// <summary>
        /// The stored link target of the live name at a key (Durable mode keeps it on the entry), or null.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Target, or null.</returns>
        public async Task<string?> TargetAsync(string container, string key, CancellationToken token)
        {
            FsEntry? entry = await _Names.LookupAsync(await IdAsync(container, token).ConfigureAwait(false), key, token).ConfigureAwait(false);
            return entry?.SymlinkTarget;
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            if (_Driver != null) await _Driver.DisposeAsync().ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods

        private async Task<string> IdAsync(string container, CancellationToken token)
        {
            if (_Driver == null)
            {
                MemoryContainer found = _Server.Server.MemoryStore!.GetContainerByName(container) ?? throw new InvalidOperationException("No container '" + container + "'.");
                return found.Id;
            }
            Container? model = await _Driver.Containers.ReadByNameAsync(container, token).ConfigureAwait(false);
            return model?.Id ?? throw new InvalidOperationException("No container '" + container + "'.");
        }

        #endregion
    }
}
