/** Where the telemetry services of the docker compose stack answer. */

/**
 * Host the observability services are reachable on.
 *
 * The compose stack publishes these ports on the same machine as the node, so we derive the host
 * from the endpoint the operator connected to (that way the links work when the console is opened
 * from another machine) and fall back to `127.0.0.1` when no usable host can be parsed.
 */
export function observabilityHost(endpoint) {
  if (!endpoint) return '127.0.0.1';
  try {
    const { hostname } = new URL(endpoint);
    return hostname || '127.0.0.1';
  } catch {
    return '127.0.0.1';
  }
}

/** Ports of the telemetry services by the REST port of the stack: the Memory stack has its own, so that it runs beside the others. */
const STACKS = {
  8100: { grafana: 3011, prometheus: 9091, tempo: 3201, loki: 3101, otlpHttp: 4328, otlpGrpc: 4327 },
  8200: { grafana: 3021 },
};
const DEFAULT_PORTS = { grafana: 3001, prometheus: 9090, tempo: 3200, loki: 3100, otlpHttp: 4318, otlpGrpc: 4317 };

/** The published ports of the stack that the endpoint belongs to. */
export function observabilityPorts(endpoint) {
  try {
    return { ...DEFAULT_PORTS, ...STACKS[new URL(endpoint).port] };
  } catch {
    return DEFAULT_PORTS;
  }
}

/** The URL of a provisioned Grafana dashboard, optionally filtered to one instance. */
export function grafanaUrl(endpoint, uid, instance = null) {
  return `http://${observabilityHost(endpoint)}:${observabilityPorts(endpoint).grafana}/d/${uid}${instance ? `?var-instance=${encodeURIComponent(instance)}` : ''}`;
}
