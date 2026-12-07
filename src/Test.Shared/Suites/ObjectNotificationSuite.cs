namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Net.WebSockets;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Settings;
    using Touchstone.Core;

    /// <summary>
    /// Object change notifications: the event bus on one node, filters, the bounded per-subscriber queue and
    /// its overflow signal, cross-node fan-out over PostgreSQL LISTEN/NOTIFY, and end-to-end delivery over a
    /// WebSocket subscription.
    /// </summary>
    public static class ObjectNotificationSuite
    {
        private const string SuiteId = "ObjectNotifications";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: SuiteId,
                displayName: "Object notifications",
                cases: new List<TestCaseDescriptor>
                {
                    DbTest.StackCase(SuiteId, "LifecycleEvents", "Write, metadata update, expiry change, expiry, and delete each raise one event", async (stack, ct) =>
                    {
                        using (stack)
                        {
                            string c = await ExpiryTestHelper.NewContainerAsync(stack, null, ct);
                            using (ObjectEventSubscription sub = stack.Events.Subscribe(new ObjectEventFilter { Containers = new List<string> { c } }))
                            {
                                PepperX.Core.Responses.ObjectWriteResponse write = await ExpiryTestHelper.WriteAsync(stack, c, "k", "hello", null, ct);
                                ObjectEvent? written = await ExpiryTestHelper.NextAsync(sub);
                                Check.NotNull(written, "Written event");
                                Check.Equal(ObjectEventTypeEnum.Written, written!.EventType, "first event is Written");
                                Check.Equal(c, written.ContainerName, "container name");
                                Check.Equal("k", written.Key, "key");
                                Check.Equal(write.ExtentId, written.ExtentId, "extent id");
                                Check.Equal(5L, written.SizeBytes ?? -1, "size");
                                Check.Equal(stack.NodeId, written.NodeId, "origin node");
                                Check.True(written.EventId.StartsWith("evt_"), "event id prefix");
                                Check.True(written.Created, "the first write of a key is Created");
                                Check.NotNull(written.Version, "Written carries the version");

                                await stack.Writes.UpdateMetadataAsync(c, "k", new UpdateMetadataRequest { Labels = new List<string> { "x" } }, ct);
                                Check.Equal(ObjectEventTypeEnum.MetadataUpdated, (await ExpiryTestHelper.NextAsync(sub))!.EventType, "MetadataUpdated event");

                                DateTime when = DateTime.UtcNow.AddHours(1);
                                await stack.Expiry.SetExpiryAsync(c, "k", when, ExpiryConditionEnum.Always, ct);
                                ObjectEvent? changed = await ExpiryTestHelper.NextAsync(sub);
                                Check.Equal(ObjectEventTypeEnum.ExpiryChanged, changed!.EventType, "ExpiryChanged event");
                                Check.True(ExpiryTestHelper.Near(when, changed.ExpiresUtc, 0.01), "ExpiryChanged carries the new expiry");

                                Check.False((await stack.Expiry.SetExpiryAsync(c, "k", when, ExpiryConditionEnum.IfNoExpiry, ct)).Applied, "NX not applied");
                                await ExpiryTestHelper.ExpireNowAsync(stack, c, "k", ct);
                                ObjectEvent? expiredChange = await ExpiryTestHelper.NextAsync(sub);
                                Check.Equal(ObjectEventTypeEnum.ExpiryChanged, expiredChange!.EventType, "a condition that was not met raised no event");

                                await stack.Sweeper.RunOnceAsync(ct);
                                ObjectEvent? expired = await ExpiryTestHelper.NextOfTypeAsync(sub, ObjectEventTypeEnum.Expired);
                                Check.NotNull(expired, "Expired event after the sweep");
                                Check.Equal("k", expired!.Key, "Expired key");

                                await ExpiryTestHelper.WriteAsync(stack, c, "d", "x", null, ct);
                                await stack.Deletes.DeleteAsync(c, "d", ct);
                                ObjectEvent? deleted = await ExpiryTestHelper.NextOfTypeAsync(sub, ObjectEventTypeEnum.Deleted);
                                Check.NotNull(deleted, "Deleted event");
                                Check.Equal("d", deleted!.Key, "Deleted key");

                                await ExpiryTestHelper.WriteAsync(stack, c, "r", "one", null, ct);
                                ObjectEvent? first = await ExpiryTestHelper.NextOfTypeAsync(sub, ObjectEventTypeEnum.Written);
                                Check.True(first!.Created, "a new key is Created");
                                await ExpiryTestHelper.WriteAsync(stack, c, "r", "two", null, ct);
                                ObjectEvent? second = await ExpiryTestHelper.NextOfTypeAsync(sub, ObjectEventTypeEnum.Written);
                                Check.False(second!.Created, "an overwrite is not Created");

                                Check.True(await ExpiryTestHelper.NextAsync(sub, 300) == null, "no further events");
                            }
                        }
                    }),

                    DbTest.StackCase(SuiteId, "FiltersApply", "Container, key-prefix, and event-type filters select only matching events", async (stack, ct) =>
                    {
                        using (stack)
                        {
                            string c1 = await ExpiryTestHelper.NewContainerAsync(stack, null, ct);
                            string c2 = await ExpiryTestHelper.NewContainerAsync(stack, null, ct);
                            using (ObjectEventSubscription sub = stack.Events.Subscribe(new ObjectEventFilter
                            {
                                Containers = new List<string> { c1 },
                                KeyPrefix = "a/",
                                EventTypes = new List<ObjectEventTypeEnum> { ObjectEventTypeEnum.Deleted }
                            }))
                            {
                                await ExpiryTestHelper.WriteAsync(stack, c1, "a/1", "x", null, ct);
                                await ExpiryTestHelper.WriteAsync(stack, c1, "b/1", "x", null, ct);
                                await ExpiryTestHelper.WriteAsync(stack, c2, "a/1", "x", null, ct);
                                await stack.Deletes.DeleteAsync(c1, "b/1", ct);
                                await stack.Deletes.DeleteAsync(c2, "a/1", ct);
                                await stack.Deletes.DeleteAsync(c1, "a/1", ct);

                                ObjectEvent? only = await ExpiryTestHelper.NextAsync(sub);
                                Check.NotNull(only, "matching event delivered");
                                Check.Equal(ObjectEventTypeEnum.Deleted, only!.EventType, "type");
                                Check.Equal(c1, only.ContainerName, "container");
                                Check.Equal("a/1", only.Key, "key");
                                Check.True(await ExpiryTestHelper.NextAsync(sub, 300) == null, "nothing else delivered");
                            }
                        }
                    }),

                    DbTest.StackCase(SuiteId, "OverflowIsReported", "A subscriber that falls behind loses events and is told how many", async (stack, ct) =>
                    {
                        using (stack)
                        {
                            stack.Settings.Notifications.SubscriberQueueSize = 10;
                            string c = await ExpiryTestHelper.NewContainerAsync(stack, null, ct);
                            using (ObjectEventSubscription slow = stack.Events.Subscribe(new ObjectEventFilter { Containers = new List<string> { c } }))
                            using (ObjectEventSubscription other = stack.Events.Subscribe(new ObjectEventFilter { Containers = new List<string> { c } }))
                            {
                                foreach (string key in ExpiryTestHelper.Keys("k", 25)) await ExpiryTestHelper.WriteAsync(stack, c, key, "x", null, ct);

                                int queued = 0;
                                while (slow.Reader.TryRead(out _)) queued++;
                                Check.Equal(10, queued, "queue holds exactly its capacity");
                                Check.Equal(15L, slow.TakeOverflow(), "fifteen events reported as dropped");
                                Check.Equal(0L, slow.TakeOverflow(), "the count resets once taken");

                                await ExpiryTestHelper.WriteAsync(stack, c, "after", "x", null, ct);
                                ObjectEvent? next = await ExpiryTestHelper.NextAsync(slow);
                                Check.Equal("after", next!.Key, "delivery resumes after the overflow");

                                int otherQueued = 0;
                                while (other.Reader.TryRead(out _)) otherQueued++;
                                Check.Equal(10, otherQueued, "each subscriber has its own bound");
                            }
                        }
                    }),

                    DbTest.StackCase(SuiteId, "DisabledRefusesSubscribe", "With notifications disabled, Subscribe is refused and writes still succeed", async (stack, ct) =>
                    {
                        using (stack)
                        {
                            NotificationSettings off = new NotificationSettings { Enabled = false };
                            using (ObjectEventBus bus = new ObjectEventBus(off, "offnode"))
                            {
                                Check.False(bus.Enabled, "bus reports disabled");
                                Check.Throws<InvalidOperationException>(() => bus.Subscribe(null), "Subscribe refused");
                                bus.Publish(ObjectEventTypeEnum.Written, "ctr", "c", "k", null, null, null);
                            }
                        }
                    }),

                    ExpiryTestHelper.Case(SuiteId, "CrossNodeFanout", "An event on one node reaches a subscriber on another through PostgreSQL", async ct =>
                    {
                        IMetadataDatabaseDriver driver = await PostgresTestFixture.GetSharedAsync(ct);
                        string root = StorageTestHelper.NewRoot();
                        NotificationSettings fanout = ExpiryTestHelper.ClusterNotifications();
                        try
                        {
                            using (ServiceStack node1 = await ServiceStack.CreateAsync(driver, root, DeleteCoordinationModeEnum.Cluster, "notify-node1", ct, fanout))
                            using (ServiceStack node2 = await ServiceStack.CreateAsync(driver, root, DeleteCoordinationModeEnum.Cluster, "notify-node2", ct, CopyOf(fanout)))
                            {
                                Check.True(node1.Events.Listening && node2.Events.Listening, "both nodes listening");
                                string c = await ExpiryTestHelper.NewContainerAsync(node1, null, ct);
                                using (ObjectEventSubscription on2 = node2.Events.Subscribe(new ObjectEventFilter { Containers = new List<string> { c } }))
                                using (ObjectEventSubscription on1 = node1.Events.Subscribe(new ObjectEventFilter { Containers = new List<string> { c } }))
                                {
                                    PepperX.Core.Responses.ObjectWriteResponse written = await ExpiryTestHelper.WriteAsync(node1, c, "k", "v", ObjectExpiry.FromTtlSeconds(3600), ct);
                                    ObjectEvent? remote = await ExpiryTestHelper.NextAsync(on2);
                                    Check.NotNull(remote, "node2 received node1's write");
                                    Check.Equal(ObjectEventTypeEnum.Written, remote!.EventType, "remote event type");
                                    Check.Equal("notify-node1", remote.NodeId, "remote event names its origin");
                                    Check.True(ExpiryTestHelper.Near(written.ExpiresUtc!.Value, remote.ExpiresUtc, 0.01), "remote event carries the same expiry after crossing PostgreSQL");
                                    Check.Equal(DateTimeKind.Utc, remote.TimestampUtc.Kind, "remote timestamp is UTC");
                                    Check.True(Math.Abs((remote.TimestampUtc - DateTime.UtcNow).TotalSeconds) < 60, "remote timestamp is the current UTC time, not a local time");
                                    string wire = new PepperX.Core.Serialization.PepperXSerializer().SerializeJson(remote, false) ?? String.Empty;
                                    PepperX.Core.Events.ObjectEvent reparsed = new PepperX.Core.Serialization.PepperXSerializer().DeserializeJson<ObjectEvent>(wire);
                                    Check.True(ExpiryTestHelper.Near(written.ExpiresUtc.Value, reparsed.ExpiresUtc, 0.01), "expiry survives a second JSON round trip");

                                    ObjectEvent? local = await ExpiryTestHelper.NextAsync(on1);
                                    Check.NotNull(local, "node1 also received its own write");
                                    Check.Equal(remote.EventId, local!.EventId, "same event on both nodes");

                                    await ExpiryTestHelper.ExpireNowAsync(node2, c, "k", ct);
                                    await node2.Sweeper.RunOnceAsync(ct);
                                    ObjectEvent? expired = await ExpiryTestHelper.NextOfTypeAsync(on1, ObjectEventTypeEnum.Expired);
                                    Check.NotNull(expired, "node1 learned of the expiry swept on node2");
                                    Check.Equal("notify-node2", expired!.NodeId, "expiry origin");
                                }
                            }
                        }
                        finally
                        {
                            StorageTestHelper.Cleanup(root);
                        }
                    }),

                    ExpiryTestHelper.Case(SuiteId, "WebsocketSubscription", "A WebSocket subscriber receives pushed notifications until it unsubscribes", async ct =>
                    {
                        RestTestServer server = await SharedServer.GetAsync(ct);
                        string c = DbTest.NewContainerName();
                        HttpResponseMessage created = await server.Client.PutAsync("/v1.0/containers", new StringContent("{\"Name\":\"" + c + "\"}", Encoding.UTF8, "application/json"), ct);
                        Check.Equal(201, (int)created.StatusCode, "container created");

                        using (ClientWebSocket ws = new ClientWebSocket())
                        {
                            await ws.ConnectAsync(new Uri("ws://127.0.0.1:" + server.WsPort + "/"), ct);
                            await SendAsync(ws, "{\"RequestId\":\"s1\",\"Operation\":\"Subscribe\",\"Body\":{\"Containers\":[\"" + c + "\"],\"EventTypes\":[\"Written\",\"Deleted\",\"ExpiryChanged\"]}}", ct);
                            using (JsonDocument subscribed = await ReceiveAsync(ws, ct))
                            {
                                Check.Equal("Response", subscribed.RootElement.GetProperty("Type").GetString(), "subscribe reply is a Response");
                                Check.True(subscribed.RootElement.GetProperty("Success").GetBoolean(), "subscribe succeeded");
                            }

                            HttpResponseMessage put = await server.Client.PutAsync("/v1.0/containers/" + c + "/object?key=hello", new StringContent("world"), ct);
                            Check.Equal(201, (int)put.StatusCode, "object written over REST");
                            string subscriptionId;
                            using (JsonDocument note = await ReceiveAsync(ws, ct))
                            {
                                JsonElement root = note.RootElement;
                                Check.Equal("Notification", root.GetProperty("Type").GetString(), "pushed message is a Notification");
                                subscriptionId = root.GetProperty("SubscriptionId").GetString() ?? String.Empty;
                                Check.True(subscriptionId.StartsWith("sub_"), "notification names its subscription");
                                Check.Equal("Written", root.GetProperty("Event").GetProperty("EventType").GetString(), "Written event");
                                Check.Equal("hello", root.GetProperty("Event").GetProperty("Key").GetString(), "event key");
                            }

                            HttpRequestMessage expiry = new HttpRequestMessage(HttpMethod.Put, "/v1.0/containers/" + c + "/object/expiry?key=hello") { Content = new StringContent("{\"TtlSeconds\":600}", Encoding.UTF8, "application/json") };
                            Check.Equal(200, (int)(await server.Client.SendAsync(expiry, ct)).StatusCode, "expiry set over REST");
                            using (JsonDocument note = await ReceiveAsync(ws, ct))
                            {
                                Check.Equal("ExpiryChanged", note.RootElement.GetProperty("Event").GetProperty("EventType").GetString(), "ExpiryChanged pushed");
                            }

                            await SendAsync(ws, "{\"RequestId\":\"u1\",\"Operation\":\"Unsubscribe\",\"Body\":{\"SubscriptionId\":\"" + subscriptionId + "\"}}", ct);
                            using (JsonDocument unsubscribed = await ReceiveAsync(ws, ct))
                            {
                                Check.Equal("u1", unsubscribed.RootElement.GetProperty("RequestId").GetString(), "unsubscribe reply");
                                Check.True(unsubscribed.RootElement.GetProperty("Success").GetBoolean(), "unsubscribe succeeded");
                            }

                            await server.Client.DeleteAsync("/v1.0/containers/" + c + "/object?key=hello", ct);
                            await SendAsync(ws, "{\"RequestId\":\"h1\",\"Operation\":\"Health\"}", ct);
                            using (JsonDocument next = await ReceiveAsync(ws, ct))
                            {
                                Check.Equal("h1", next.RootElement.GetProperty("RequestId").GetString(), "no notification after unsubscribing; next message is the health reply");
                            }

                            await SendAsync(ws, "{\"RequestId\":\"u2\",\"Operation\":\"Unsubscribe\",\"Body\":{\"SubscriptionId\":\"sub_missing\"}}", ct);
                            using (JsonDocument missing = await ReceiveAsync(ws, ct))
                            {
                                Check.Equal(404, missing.RootElement.GetProperty("StatusCode").GetInt32(), "unknown subscription is 404");
                            }
                        }
                    })
                });
        }

        private static NotificationSettings CopyOf(NotificationSettings source)
        {
            return new NotificationSettings
            {
                Enabled = source.Enabled,
                ClusterFanout = source.ClusterFanout,
                Channel = source.Channel,
                SubscriberQueueSize = source.SubscriberQueueSize
            };
        }

        private static async Task SendAsync(ClientWebSocket ws, string json, CancellationToken ct)
        {
            await ws.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
        }

        private static async Task<JsonDocument> ReceiveAsync(ClientWebSocket ws, CancellationToken ct)
        {
            using (CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                byte[] buffer = new byte[65536];
                using (System.IO.MemoryStream ms = new System.IO.MemoryStream())
                {
                    WebSocketReceiveResult result;
                    do
                    {
                        result = await ws.ReceiveAsync(buffer, timeout.Token).ConfigureAwait(false);
                        ms.Write(buffer, 0, result.Count);
                    }
                    while (!result.EndOfMessage);
                    return JsonDocument.Parse(ms.ToArray());
                }
            }
        }
    }
}
