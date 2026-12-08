namespace PepperX.Server.Api.Resp
{
    using System;
    using System.Net;
    using System.Net.Sockets;
    using System.Threading.Tasks;

    /// <summary>
    /// One accepted RESP connection.
    /// </summary>
    public sealed class RespConnection
    {
        #region Public-Members

        /// <summary>Connection id.</summary>
        public Guid Guid { get; }

        /// <summary>The TCP client; replies are written to its stream.</summary>
        public TcpClient TcpClient { get; }

        /// <summary>The client's address: the PROXY header's source when one was accepted, otherwise the peer.</summary>
        public IPEndPoint? RemoteEndPoint { get; }

        /// <summary>The address the client connected to: the PROXY header's destination when one was accepted, otherwise the local socket.</summary>
        public IPEndPoint? LocalEndPoint { get; }

        /// <summary>Completes when the connection is closed by the server or the client.</summary>
        public Task Closed
        {
            get
            {
                return _Closed.Task;
            }
        }

        #endregion

        #region Private-Members

        private readonly TaskCompletionSource _Closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="guid">Connection id.</param>
        /// <param name="client">TCP client.</param>
        /// <param name="remote">Client address.</param>
        /// <param name="local">Address the client connected to.</param>
        public RespConnection(Guid guid, TcpClient client, IPEndPoint? remote, IPEndPoint? local)
        {
            Guid = guid;
            TcpClient = client ?? throw new ArgumentNullException(nameof(client));
            RemoteEndPoint = remote;
            LocalEndPoint = local;
        }

        #endregion

        #region Internal-Methods

        internal void MarkClosed()
        {
            _Closed.TrySetResult();
        }

        #endregion
    }
}
