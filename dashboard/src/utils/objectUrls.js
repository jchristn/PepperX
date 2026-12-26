/**
 * Addresses of a container and its objects on the REST and S3 listeners, for "Get REST URL" and "Get S3 URL".
 *
 * REST is the client's own base URL (`client.objectUrl`). S3 is path-style: `<S3 listener>/<container>/<key>`. The S3
 * listener is `s3Url` from the app context when the shell knows it (Warden's `config.json`), or else this controller's
 * S3 protocol from its settings, reached at the host the dashboard uses. When the REST port the dashboard uses differs
 * from the REST port in the settings, a proxy maps the ports (compose publishes 18000 for 8000, for example), and the
 * S3 port is moved by the same amount.
 */

import { resolveKey } from './keys.js';

function parse(url) {
  try {
    return new URL(url);
  } catch {
    return null;
  }
}

function isWildcard(hostname) {
  return !hostname || hostname === '*' || hostname === '+' || hostname === '0.0.0.0' || hostname === '::';
}

/** The port clients reach a listener on: `PublicPort`, or `Port` from a controller that does not report one. */
export function publicPortOf(protocol) {
  return Number(protocol?.PublicPort || protocol?.Port || 0);
}

/** The S3 listener's base URL from a controller's settings and the REST URL the dashboard uses, or null. */
export function s3BaseFromSettings(settings, endpoint) {
  const protocols = settings?.Protocols ?? [];
  const s3 = protocols.find((protocol) => protocol.Name === 'S3');
  const rest = protocols.find((protocol) => protocol.Name === 'REST');
  const reached = parse(endpoint);
  if (!s3 || !s3.Port || !reached) return null;
  let port = publicPortOf(s3);
  const reachedPort = Number(reached.port || (reached.protocol === 'https:' ? 443 : 80));
  if (rest?.Port && reachedPort && reachedPort !== publicPortOf(rest)) {
    const moved = port + (reachedPort - publicPortOf(rest));
    if (moved > 0 && moved < 65536) port = moved;
  }
  const scheme = String(s3.Scheme || reached.protocol.replace(':', '') || 'http').toLowerCase();
  const host = isWildcard(s3.Hostname) ? reached.hostname : s3.Hostname;
  const hostPart = host.includes(':') && !host.startsWith('[') ? `[${host}]` : host;
  return `${scheme}://${hostPart}:${port}`;
}

/** An S3 object key in a URL path: every segment encoded, the slashes kept. */
export function encodeS3Key(key) {
  return String(key).split('/').map((segment) => encodeURIComponent(segment)).join('/');
}

/** The REST URL of a container. */
export function restContainerUrl(client, container) {
  if (!client || !container) return null;
  return `${client.baseUrl}/v1.0/containers/${encodeURIComponent(container)}`;
}

/** The REST URL of an object's payload. */
export function restObjectUrl(client, container, ref) {
  if (!client || !container) return null;
  return client.objectUrl(container, ref);
}

/** The S3 URL of a bucket (container), or null without an S3 listener. */
export function s3ContainerUrl(s3Base, container) {
  if (!s3Base || !container) return null;
  return `${String(s3Base).replace(/\/+$/, '')}/${encodeURIComponent(container)}`;
}

/**
 * The S3 URL of an object, or null: S3 addresses keys as text, so a key whose bytes are not UTF-8 has none, and the
 * empty key is the bucket itself.
 */
export function s3ObjectUrl(s3Base, container, ref) {
  const bucket = s3ContainerUrl(s3Base, container);
  const resolved = resolveKey(ref);
  if (!bucket || !resolved || resolved.text === undefined || resolved.text === '') return null;
  return `${bucket}/${encodeS3Key(resolved.text)}`;
}
