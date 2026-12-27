namespace Test.Shared.Suites.Warden
{
    using System;
    using PepperX.Core.Settings;
    using PepperX.Warden.Server;
    using PepperX.Warden.Server.Settings;

    /// <summary>
    /// Options for <see cref="WardenHarness"/>. Every property has a usable default: two nodes, every data-plane
    /// surface on, Warden's database on the provider <see cref="WardenTestDatabase"/> selects.
    /// </summary>
    public sealed class WardenHarnessOptions
    {
        /// <summary>
        /// Number of in-process PepperX nodes. Default 2, minimum 1, maximum 4. Warden fronts
        /// <see cref="ActiveNode"/>; <see cref="WardenHarness.FailOverAsync"/> moves it to another.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is out of range.</exception>
        public int NodeCount
        {
            get
            {
                return _NodeCount;
            }
            set
            {
                if (value < 1 || value > 4) throw new ArgumentOutOfRangeException(nameof(NodeCount), "NodeCount must be between 1 and 4.");
                _NodeCount = value;
            }
        }

        /// <summary>
        /// Mode of the nodes. Default Memory. Durable nodes need the PostgreSQL test server, and have backups.
        /// </summary>
        public TestTargetEnum NodeTarget { get; set; } = TestTargetEnum.Memory;

        /// <summary>
        /// The node Warden fronts at start, an index into the nodes. Default 0, minimum 0, less than
        /// <see cref="NodeCount"/>.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
        public int ActiveNode
        {
            get
            {
                return _ActiveNode;
            }
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(ActiveNode), "ActiveNode cannot be negative.");
                _ActiveNode = value;
            }
        }

        /// <summary>
        /// Put every node behind Warden at once instead of one at a time: Warden gets a static node list
        /// (<c>Backend.Nodes</c>, one entry per node named <see cref="WardenHarness.NodeName"/>, each on 127.0.0.1 with
        /// its own ports), balances across the nodes, and fails over between them. Container creates and deletes go to
        /// every node (<see cref="MirroredBackendClient"/>), standing in for the shared storage of a Durable cluster;
        /// objects do not follow, so each object is only on the node that served its write. <see cref="ActiveNode"/>
        /// and <see cref="WardenHarness.FailOverAsync"/> do not apply. Default false.
        /// </summary>
        public bool Balanced { get; set; } = false;

        /// <summary>
        /// The nodes are one Durable cluster: one database and one storage, and Warden balances across them
        /// (<see cref="Balanced"/>, without copying containers). Needs the PostgreSQL test server. Default false.
        /// </summary>
        public bool Cluster { get; set; } = false;

        /// <summary>
        /// Warden's REST data plane. Default true.
        /// </summary>
        public bool Rest { get; set; } = true;

        /// <summary>
        /// Warden's S3 data plane. Default true.
        /// </summary>
        public bool S3 { get; set; } = true;

        /// <summary>
        /// Warden's WebSocket data plane. Default true.
        /// </summary>
        public bool Websockets { get; set; } = true;

        /// <summary>
        /// Warden's MCP over HTTP data plane. Default true.
        /// </summary>
        public bool McpHttp { get; set; } = true;

        /// <summary>
        /// Warden's MCP over TCP data plane. Default true.
        /// </summary>
        public bool McpTcp { get; set; } = true;

        /// <summary>
        /// Warden's RESP data plane. Default true.
        /// </summary>
        public bool Resp { get; set; } = true;

        /// <summary>
        /// Last change to every node's settings before it starts, or null.
        /// </summary>
        public Action<PepperXSettings>? ConfigureNode { get; set; } = null;

        /// <summary>
        /// Last change to Warden's settings before it starts, or null. Runs after the harness has filled in ports,
        /// keys, and the database.
        /// </summary>
        public Action<WardenSettings>? Configure { get; set; } = null;

        /// <summary>
        /// Called with each Warden instance after construction and before it runs (for example to replace a resolver),
        /// or null.
        /// </summary>
        public Action<WardenServer>? BeforeStart { get; set; } = null;

        /// <summary>
        /// Create a system administrator (<see cref="WardenHarness.AdminEmail"/>) at start. Default true.
        /// </summary>
        public bool CreateAdministrator { get; set; } = true;

        /// <summary>
        /// Seed the first-run example container (<c>Bootstrap.ExampleData</c>). Default false, so suites start with an
        /// empty default tenant; the example data suite turns it on.
        /// </summary>
        public bool ExampleData { get; set; } = false;

        private int _NodeCount = 2;
        private int _ActiveNode = 0;
    }
}
