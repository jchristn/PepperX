/**
 * The `Nfs` block of the settings response and the flat `Nfs*` fields of a settings update.
 */

/** RPC-with-TLS (RFC 9289) for NFS. */
export interface NfsTlsSettings {
  /** PEM file with the server certificate and its chain, or null for no TLS (`Nfs.Tls.PemCertificateFile`). */
  pemCertificateFile: string | null;
  /** PEM file with the private key, or null when the certificate file holds it (`Nfs.Tls.PemPrivateKeyFile`). */
  pemPrivateKeyFile: string | null;
  /** Whether connections without TLS are refused (`Nfs.Tls.Required`). */
  required: boolean;
  /** Whether a certificate is configured. Read-only. */
  configured: boolean;
}

/** PROXY protocol on a listener: which load balancers may say what a client's address is. */
export interface ProxyProtocolSettings {
  /** Whether a PROXY protocol header is accepted from the trusted proxies (`ProxyProtocol.Enabled`). */
  enabled: boolean;
  /** Addresses and CIDR ranges that may send a header (`ProxyProtocol.TrustedProxies`). */
  trustedProxies: string[];
  /** Milliseconds a header may take to finish once it has started (`ProxyProtocol.HeaderTimeoutMs`). */
  headerTimeoutMs: number;
}

/** The `Nfs` block of the settings response, without the file handle secret, which the server never shows. */
export interface NfsSettings {
  /** Whether the NFS listeners run (`Nfs.Enabled`). */
  enabled: boolean;
  /** Address the listeners bind, `*` for every IPv4 address (`Nfs.Hostname`). */
  hostname: string;
  /** The port of NFSv3 and every NFSv4 minor version (`Nfs.Port`). */
  port: number;
  /** The MOUNT port, for NFSv3 clients (`Nfs.MountPort`). */
  mountPort: number;
  /** The NLM (lock manager) port, for NFSv3 clients (`Nfs.LockManagerPort`). */
  lockManagerPort: number;
  /** The rpcbind (portmapper) port, for NFSv3 clients. 0 when it is off (`Nfs.RpcBindPort`). */
  rpcBindPort: number;
  /** The status monitor (NSM) port, where an NFSv3 client that restarted says so. 0 picks a free port (`Nfs.NsmPort`). */
  nsmPort: number;
  /** Whether that is heard over UDP too. Such a message can be forged, and releases the client's locks (`Nfs.EnableNsmUdp`). */
  enableNsmUdp: boolean;
  /** Names and addresses clients mount by; NFSv3 clients are told that these restarted (`Nfs.ServerHostnames`). */
  serverHostnames: string[];
  /** Whether NFSv3 is served, with MOUNT and NLM (`Nfs.EnableV3`). */
  enableV3: boolean;
  /** Whether NFSv4.0 is served (`Nfs.EnableV40`). */
  enableV40: boolean;
  /** Whether NFSv4.1 is served (`Nfs.EnableV41`). */
  enableV41: boolean;
  /** Whether NFSv4.2 is served (`Nfs.EnableV42`). */
  enableV42: boolean;
  /** RPC-with-TLS (`Nfs.Tls`). */
  tls: NfsTlsSettings;
  /** Seconds clients have to reclaim their locks after a controller fails (`Nfs.GracePeriodSeconds`). */
  gracePeriodSeconds: number;
  /** Whether every folder has a hidden `.snapshot` with the container's snapshots (`Nfs.SnapshotDirectory`). */
  snapshotDirectory: boolean;
  /** Most connections at once (`Nfs.MaxConnections`). */
  maxConnections: number;
  /** Largest read and write offered to clients, in bytes (`Nfs.MaxIoBytes`). */
  maxIoBytes: number;
  /** PROXY protocol from a load balancer (`Nfs.ProxyProtocol`). */
  proxyProtocol: ProxyProtocolSettings;
}

/** Map the `Nfs` block of the settings response. */
export function toNfsSettings(data: Record<string, any> | null | undefined): NfsSettings {
  const d = data ?? {};
  const tls = d.Tls ?? {};
  const proxy = d.ProxyProtocol ?? {};
  return {
    enabled: d.Enabled ?? false,
    hostname: d.Hostname ?? '*',
    port: d.Port ?? 2049,
    mountPort: d.MountPort ?? 20048,
    lockManagerPort: d.LockManagerPort ?? 32803,
    rpcBindPort: d.RpcBindPort ?? 111,
    nsmPort: d.NsmPort ?? 0,
    enableNsmUdp: d.EnableNsmUdp ?? false,
    serverHostnames: d.ServerHostnames ?? [],
    enableV3: d.EnableV3 ?? true,
    enableV40: d.EnableV40 ?? true,
    enableV41: d.EnableV41 ?? true,
    enableV42: d.EnableV42 ?? true,
    tls: {
      pemCertificateFile: tls.PemCertificateFile ?? null,
      pemPrivateKeyFile: tls.PemPrivateKeyFile ?? null,
      required: tls.Required ?? false,
      configured: tls.Configured ?? false,
    },
    gracePeriodSeconds: d.GracePeriodSeconds ?? 90,
    snapshotDirectory: d.SnapshotDirectory ?? true,
    maxConnections: d.MaxConnections ?? 1024,
    maxIoBytes: d.MaxIoBytes ?? 1048576,
    proxyProtocol: {
      enabled: proxy.Enabled ?? false,
      trustedProxies: proxy.TrustedProxies ?? [],
      headerTimeoutMs: proxy.HeaderTimeoutMs ?? 5000,
    },
  };
}

/** Flat settings-update names for the Nfs block, camelCase to wire. */
export const nfsSettingsUpdateNames = {
  nfsEnabled: 'NfsEnabled',
  nfsHostname: 'NfsHostname',
  nfsPort: 'NfsPort',
  nfsMountPort: 'NfsMountPort',
  nfsLockManagerPort: 'NfsLockManagerPort',
  nfsRpcBindPort: 'NfsRpcBindPort',
  nfsNsmPort: 'NfsNsmPort',
  nfsEnableNsmUdp: 'NfsEnableNsmUdp',
  nfsServerHostnames: 'NfsServerHostnames',
  nfsEnableV3: 'NfsEnableV3',
  nfsEnableV40: 'NfsEnableV40',
  nfsEnableV41: 'NfsEnableV41',
  nfsEnableV42: 'NfsEnableV42',
  nfsTlsPemCertificateFile: 'NfsTlsPemCertificateFile',
  nfsTlsPemPrivateKeyFile: 'NfsTlsPemPrivateKeyFile',
  nfsTlsRequired: 'NfsTlsRequired',
  nfsGracePeriodSeconds: 'NfsGracePeriodSeconds',
  nfsSnapshotDirectory: 'NfsSnapshotDirectory',
  nfsProxyProtocolEnabled: 'NfsProxyProtocolEnabled',
  nfsTrustedProxies: 'NfsTrustedProxies',
  nfsProxyProtocolHeaderTimeoutMs: 'NfsProxyProtocolHeaderTimeoutMs',
  nfsMaxConnections: 'NfsMaxConnections',
  nfsMaxIoBytes: 'NfsMaxIoBytes',
} as const;

/** The flat Nfs fields of a settings update; only the fields that are set are sent. */
export interface NfsSettingsUpdate {
  /** `Nfs.Enabled`: run the NFS listeners. At the next start. */
  nfsEnabled?: boolean;
  /** `Nfs.Hostname`: `*` (or an empty string) for every IPv4 address, an IP address, or a host name. At the next start. */
  nfsHostname?: string;
  /** `Nfs.Port`, 1 to 65535. At the next start. */
  nfsPort?: number;
  /** `Nfs.MountPort`, 1 to 65535. At the next start. */
  nfsMountPort?: number;
  /** `Nfs.LockManagerPort`, 1 to 65535. At the next start. */
  nfsLockManagerPort?: number;
  /** `Nfs.RpcBindPort`, 0 (off) to 65535. At the next start. */
  nfsRpcBindPort?: number;
  /** `Nfs.NsmPort`, 0 (a free port) to 65535. At the next start. */
  nfsNsmPort?: number;
  /** `Nfs.EnableNsmUdp`: hear over UDP that an NFSv3 client restarted. Such a message can be forged, and releases the client's locks. At the next start. */
  nfsEnableNsmUdp?: boolean;
  /** `Nfs.ServerHostnames`: names and addresses clients mount by. Live. */
  nfsServerHostnames?: string[];
  /** `Nfs.EnableV3`. At the next start. */
  nfsEnableV3?: boolean;
  /** `Nfs.EnableV40`. At the next start. */
  nfsEnableV40?: boolean;
  /** `Nfs.EnableV41`. At the next start. */
  nfsEnableV41?: boolean;
  /** `Nfs.EnableV42`. At the next start. */
  nfsEnableV42?: boolean;
  /** `Nfs.Tls.PemCertificateFile`: a PEM file the controller can read; an empty string clears it. At the next start. */
  nfsTlsPemCertificateFile?: string;
  /** `Nfs.Tls.PemPrivateKeyFile`: a PEM file the controller can read; an empty string clears it. At the next start. */
  nfsTlsPemPrivateKeyFile?: string;
  /** `Nfs.Tls.Required`; needs a certificate. At the next start. */
  nfsTlsRequired?: boolean;
  /** `Nfs.GracePeriodSeconds`, 15 to 600. Live, for grace periods begun afterwards. */
  nfsGracePeriodSeconds?: number;
  /** `Nfs.SnapshotDirectory`: a hidden `.snapshot` in every folder. Live. */
  nfsSnapshotDirectory?: boolean;
  /** `Nfs.ProxyProtocol.Enabled`; needs trusted proxies. At the next start. */
  nfsProxyProtocolEnabled?: boolean;
  /** `Nfs.ProxyProtocol.TrustedProxies`: addresses or CIDR ranges. At the next start. */
  nfsTrustedProxies?: string[];
  /** `Nfs.ProxyProtocol.HeaderTimeoutMs`, 100 to 60000. At the next start. */
  nfsProxyProtocolHeaderTimeoutMs?: number;
  /** `Nfs.MaxConnections`, 1 to 65536. At the next start. */
  nfsMaxConnections?: number;
  /** `Nfs.MaxIoBytes`, 65536 to 4194304. At the next start. */
  nfsMaxIoBytes?: number;
}
