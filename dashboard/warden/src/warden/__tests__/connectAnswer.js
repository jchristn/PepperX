/** What `GET .../file-protocols/connect` answers for the settings that `GET .../file-protocols` answers, for the mocked servers. */
export function connectAnswer({ nfs, smb, system }) {
  return {
    tenantId: 'ten_acme',
    nfs: { enabled: false, tls: 'off', kerberos: 'off', kerberosFlavors: [], ...nfs, listening: system.nfsListening, hostnames: system.nfsHostnames, port: system.nfsPort },
    smb: { enabled: false, accessKey: false, password: false, kerberos: false, encryption: 'preferred', ...smb, listening: Boolean(system.smbListening), hostnames: system.smbHostnames ?? [], port: system.smbPort ?? 445 },
  };
}
