namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;

    /// <summary>
    /// Redis pub/sub (D18): channel, pattern, and shard-channel subscriptions and publishing. Memory mode uses
    /// <see cref="LocalPubSubBroker"/> (one process); Durable mode uses <see cref="PostgresqlPubSubBroker"/>, which
    /// also fans each publish out to every node through PostgreSQL <c>LISTEN</c>/<c>NOTIFY</c>. Subscriptions
    /// and the introspection counts are node-local, as on a Redis Cluster node. Thread-safe.
    /// </summary>
    public interface IPubSubBroker : IDisposable
    {
        /// <summary>
        /// Whether a publish reaches subscribers on other nodes.
        /// </summary>
        bool ClusterWide { get; }

        /// <summary>
        /// The largest payload <see cref="PublishAsync"/> accepts, or null for no limit (Memory mode).
        /// </summary>
        int? MaxMessageBytes { get; }

        /// <summary>
        /// Start any cross-node listener. Safe to call more than once.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task StartAsync(CancellationToken token = default);

        /// <summary>
        /// Add a subscription.
        /// </summary>
        /// <param name="subscriber">Subscriber.</param>
        /// <param name="kind">Namespace.</param>
        /// <param name="name">Channel or pattern.</param>
        /// <returns>True when the subscriber was not already subscribed to it.</returns>
        bool Subscribe(IPubSubSubscriber subscriber, PubSubKindEnum kind, byte[] name);

        /// <summary>
        /// Remove a subscription.
        /// </summary>
        /// <param name="subscriber">Subscriber.</param>
        /// <param name="kind">Namespace.</param>
        /// <param name="name">Channel or pattern.</param>
        /// <returns>True when the subscriber had it.</returns>
        bool Unsubscribe(IPubSubSubscriber subscriber, PubSubKindEnum kind, byte[] name);

        /// <summary>
        /// Publish a message to every subscriber on this node and, when <see cref="ClusterWide"/>, on every other
        /// node.
        /// </summary>
        /// <param name="channel">Channel.</param>
        /// <param name="message">Payload.</param>
        /// <param name="shard">Publish to the shard-channel namespace (<c>SPUBLISH</c>).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The number of receivers on this node (one per matching subscription), as Redis Cluster counts.</returns>
        /// <exception cref="PepperX.Core.Exceptions.CommandException">The message is larger than
        /// <see cref="MaxMessageBytes"/>.</exception>
        Task<long> PublishAsync(byte[] channel, byte[] message, bool shard, CancellationToken token = default);

        /// <summary>
        /// How many subscriptions on this node a message would reach now, as <see cref="PublishAsync"/> counts them.
        /// </summary>
        /// <param name="channel">Channel.</param>
        /// <param name="shard">Whether it is a shard channel.</param>
        /// <returns>The number of receivers.</returns>
        long ReceiverCount(byte[] channel, bool shard);

        /// <summary>
        /// Deliver a message to this node's subscribers only (keyspace notifications, whose events already reach
        /// every node).
        /// </summary>
        /// <param name="channel">Channel.</param>
        /// <param name="message">Payload.</param>
        /// <returns>The number of receivers.</returns>
        long PublishLocal(byte[] channel, byte[] message);

        /// <summary>
        /// Whether any subscription on this node could receive a message on a channel (a channel subscriber or any
        /// pattern). Lets producers skip building messages nobody reads.
        /// </summary>
        /// <param name="channel">Channel.</param>
        /// <returns>True when a publish might be delivered.</returns>
        bool MayHaveReceivers(byte[] channel);

        /// <summary>
        /// Active channels (with at least one subscriber) matching a glob pattern (<c>PUBSUB CHANNELS</c> and
        /// <c>SHARDCHANNELS</c>).
        /// </summary>
        /// <param name="pattern">Pattern, or null for every channel.</param>
        /// <param name="shard">The shard namespace.</param>
        /// <returns>Channels.</returns>
        List<byte[]> Channels(byte[]? pattern, bool shard);

        /// <summary>
        /// Subscribers of a channel, excluding pattern subscriptions (<c>PUBSUB NUMSUB</c> and
        /// <c>SHARDNUMSUB</c>).
        /// </summary>
        /// <param name="channel">Channel.</param>
        /// <param name="shard">The shard namespace.</param>
        /// <returns>Count.</returns>
        long SubscriberCount(byte[] channel, bool shard);

        /// <summary>
        /// Distinct patterns with at least one subscriber (<c>PUBSUB NUMPAT</c>).
        /// </summary>
        /// <returns>Count.</returns>
        long PatternCount();

        /// <summary>
        /// Distinct active channels in a namespace (<c>INFO stats pubsub_channels</c>).
        /// </summary>
        /// <param name="shard">The shard namespace.</param>
        /// <returns>Count.</returns>
        long ChannelCount(bool shard);
    }
}
