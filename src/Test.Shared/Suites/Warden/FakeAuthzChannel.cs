namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Security;

    /// <summary>
    /// An in-process authorization channel shared by several replicas' monitors: a publish on one reaches every
    /// channel in the same group at once, like the shared store's pub/sub (D11), without a node.
    /// </summary>
    public sealed class FakeAuthzChannel : IAuthzVersionChannel
    {
        /// <inheritdoc />
        public event EventHandler<AuthzVersionChangedEventArgs>? Received;

        /// <summary>
        /// Messages published through this channel.
        /// </summary>
        public int Published
        {
            get
            {
                return _Published;
            }
        }

        private readonly List<FakeAuthzChannel> _Group;
        private int _Published = 0;

        /// <summary>
        /// Instantiate a channel in a new group.
        /// </summary>
        public FakeAuthzChannel()
        {
            _Group = new List<FakeAuthzChannel> { this };
        }

        private FakeAuthzChannel(List<FakeAuthzChannel> group)
        {
            _Group = group;
            lock (_Group) _Group.Add(this);
        }

        /// <summary>
        /// Another channel in the same group (another replica).
        /// </summary>
        /// <returns>The channel.</returns>
        public FakeAuthzChannel Join()
        {
            return new FakeAuthzChannel(_Group);
        }

        /// <inheritdoc />
        public Task PublishAsync(string scope, long version, CancellationToken token = default)
        {
            Interlocked.Increment(ref _Published);
            List<FakeAuthzChannel> members;
            lock (_Group) members = new List<FakeAuthzChannel>(_Group);
            AuthzVersionChangedEventArgs e = new AuthzVersionChangedEventArgs(scope, version);
            foreach (FakeAuthzChannel member in members) member.Received?.Invoke(member, e);
            return Task.CompletedTask;
        }
    }
}
