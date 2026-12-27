namespace Test.Performance
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;

    /// <summary>
    /// One arm of the Warden benchmark (archive/WARDEN_PLAN.md W19.2): where the REST, S3, and RESP workloads are sent and
    /// with which credential. Parsed from <c>--arm</c>, a semicolon-separated list of <c>key=value</c> pairs:
    /// <c>name</c>, <c>rest</c> (base URL), <c>s3</c> (base URL), <c>resp</c> (host:port), <c>key</c> and
    /// <c>secret</c> (a Warden access key and secret key, or the node's static S3 keys), and <c>proxy=1</c> to send a
    /// PROXY protocol v2 header first on every RESP connection (a Warden replica reached without the edge). The S3
    /// benchmark (<c>--mode s3</c>, S3_IMPROVEMENTS_PLAN.md S27) also reads <c>pid</c>, a comma-separated list of
    /// <c>label:pid</c> pairs naming the server processes whose working set it samples.
    /// </summary>
    public sealed class WardenArm
    {
        #region Public-Members

        /// <summary>Arm name, for example <c>direct</c>, <c>switchboard</c>, <c>warden</c>, or <c>edge</c>.</summary>
        public string Name { get; set; } = "arm";

        /// <summary>REST base URL without a trailing slash, or null to skip the REST workloads.</summary>
        public string? RestUrl { get; set; } = null;

        /// <summary>S3 base URL, or null to skip the S3 workloads.</summary>
        public string? S3Url { get; set; } = null;

        /// <summary>WebSocket URL, or null. Only <see cref="ObjectWorkloadCatalog"/> uses it.</summary>
        public string? WebSocketUrl { get; set; } = null;

        /// <summary>MCP over HTTP URL, or null. Only <see cref="ObjectWorkloadCatalog"/> uses it.</summary>
        public string? McpUrl { get; set; } = null;

        /// <summary>RESP host, or null to skip the RESP workloads.</summary>
        public string? RespHost { get; set; } = null;

        /// <summary>RESP port.</summary>
        public int RespPort { get; set; } = 6379;

        /// <summary>Access key: Warden's <c>x-access-key</c>, RESP <c>AUTH</c> user, and S3 access key.</summary>
        public string? AccessKey { get; set; } = null;

        /// <summary>Secret key, used with <see cref="AccessKey"/>.</summary>
        public string? SecretKey { get; set; } = null;

        /// <summary>True to authenticate REST and RESP with the keys (a Warden arm); false to send them only to S3.</summary>
        public bool Authenticate { get; set; } = false;

        /// <summary>True to send a PROXY protocol v2 header at the start of every RESP connection.</summary>
        public bool ProxyV2 { get; set; } = false;

        /// <summary>Server processes to sample (S3 benchmark), by label, for example <c>node</c> and <c>warden</c>.</summary>
        public Dictionary<string, int> Pids { get; set; } = new Dictionary<string, int>(StringComparer.Ordinal);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenArm()
        {
        }

        /// <summary>
        /// Parse an arm specification.
        /// </summary>
        /// <param name="spec">For example <c>name=edge;rest=http://edge:8000;s3=http://edge:8001;resp=edge:6379;key=AK;secret=SK;auth=1</c>.</param>
        /// <returns>The arm.</returns>
        /// <exception cref="ArgumentException">An unknown key or a malformed pair.</exception>
        public static WardenArm Parse(string spec)
        {
            ArgumentException.ThrowIfNullOrEmpty(spec);
            WardenArm arm = new WardenArm();
            foreach (string part in spec.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0) throw new ArgumentException("Arm part '" + part + "' is not key=value.");
                string key = part.Substring(0, eq).ToLowerInvariant();
                string value = part.Substring(eq + 1);
                switch (key)
                {
                    case "name": arm.Name = value; break;
                    case "rest": arm.RestUrl = value.TrimEnd('/'); break;
                    case "s3": arm.S3Url = value.TrimEnd('/'); break;
                    case "ws": arm.WebSocketUrl = value; break;
                    case "mcp": arm.McpUrl = value; break;
                    case "resp":
                        string host;
                        int port;
                        BenchTarget.ParseEndpoint(value, out host, out port);
                        arm.RespHost = host;
                        arm.RespPort = port;
                        break;
                    case "key": arm.AccessKey = value; break;
                    case "secret": arm.SecretKey = value; break;
                    case "auth": arm.Authenticate = value == "1" || String.Equals(value, "true", StringComparison.OrdinalIgnoreCase); break;
                    case "proxy": arm.ProxyV2 = value == "1" || String.Equals(value, "true", StringComparison.OrdinalIgnoreCase); break;
                    case "pid":
                        foreach (string pair in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        {
                            int colon = pair.IndexOf(':');
                            string label = colon > 0 ? pair.Substring(0, colon) : "server";
                            arm.Pids[label] = Int32.Parse(colon > 0 ? pair.Substring(colon + 1) : pair, NumberStyles.Integer, CultureInfo.InvariantCulture);
                        }
                        break;
                    default: throw new ArgumentException("Unknown arm key '" + key + "'.");
                }
            }

            return arm;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public override string ToString()
        {
            return Name + " (rest " + (RestUrl ?? "-") + ", s3 " + (S3Url ?? "-") + ", resp "
                + (RespHost == null ? "-" : RespHost + ":" + RespPort.ToString(CultureInfo.InvariantCulture))
                + (Authenticate ? ", authenticated" : String.Empty) + (ProxyV2 ? ", PROXY v2" : String.Empty) + ")";
        }

        #endregion
    }
}
