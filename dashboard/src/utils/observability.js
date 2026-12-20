/** Where the telemetry services of the docker compose stack answer. */

/**
 * Host the observability services are reachable on.
 *
 * The compose stack publishes these ports on the same machine as the node, so we derive the host
 * from the endpoint the operator connected to (that way the links work when the console is opened
 * from another machine) and fall back to `localhost` when no usable host can be parsed.
 */
export function observabilityHost(endpoint) {
  if (!endpoint) return 'localhost';
  try {
    const { hostname } = new URL(endpoint);
    return hostname || 'localhost';
  } catch {
    return 'localhost';
  }
}

/** The URL of a provisioned Grafana dashboard, optionally filtered to one instance. */
export function grafanaUrl(endpoint, uid, instance = null) {
  return `http://${observabilityHost(endpoint)}:3001/d/${uid}${instance ? `?var-instance=${encodeURIComponent(instance)}` : ''}`;
}
