/**
 * S3 through Warden (S24): the S3 example (`examples/s3.mjs`) through Warden's S3 data plane, path-style and
 * virtual-hosted, with a tenant credential; the S3 audit filters; and the S3 data plane settings.
 *
 * `beforeAll` starts a Memory-mode node and a Warden with S3 enabled on both (see `warden-harness.ts`). The suite skips
 * when `dotnet` is not on PATH or `PEPPERX_WARDEN_TESTS=0`.
 */

import { PutObjectCommand, S3Client } from '@aws-sdk/client-s3';
import { afterAll, beforeAll, describe, expect, it } from 'vitest';

import { PepperXClient, WardenError, WardenManagementClient, type WardenAuditRecord } from '../src/index.js';
import { checkS3Summary, loadS3Example } from './s3-example.js';
import { startWardenStack, wardenSkipReason, type WardenStack } from './warden-harness.js';

let stack: WardenStack;
let admin: WardenManagementClient;
let tenantId = '';
let accessKey = '';
let secretKey = '';
const buckets: string[] = [];

/** Poll the tenant's audit until `predicate` holds for the records a filter returns (audit writes are asynchronous). */
async function auditUntil(
  list: () => Promise<WardenAuditRecord[]>,
  predicate: (records: WardenAuditRecord[]) => boolean,
): Promise<WardenAuditRecord[]> {
  const deadline = Date.now() + 10000;
  for (;;) {
    const records = await list();
    if (predicate(records) || Date.now() > deadline) return records;
    await new Promise((r) => setTimeout(r, 200));
  }
}

describe.skipIf(wardenSkipReason !== null)('S3 through Warden (live, self-started Warden)', { timeout: 60000 }, () => {
  beforeAll(async () => {
    stack = await startWardenStack();
    admin = new WardenManagementClient(stack.managementUrl, { apiKey: stack.apiKey });

    // A tenant user with the TenantAdmin role, and a Hybrid credential scoped to TenantAdmin: both grants are needed.
    const tenant = await admin.tenants.create({ name: `s3-${Date.now().toString(36)}` });
    tenantId = tenant.id;
    const scope = admin.tenant(tenantId);
    const user = await scope.users.create({ firstName: 'S3', email: `s3-${Date.now().toString(36)}@warden.test`, password: 'Tenant-Password-1!', isTenantAdmin: true });
    await scope.userRoleAssignments.create({ userId: user.id, roleName: 'TenantAdmin', resourceScope: 'tenant' });
    const secret = await scope.credentials.create({ userId: user.id, name: 's3', authMode: 'hybrid' });
    await scope.credentialScopeAssignments.create({ credentialId: secret.credential.id, roleName: 'TenantAdmin', resourceScope: 'tenant' });
    accessKey = secret.credential.accessKey;
    secretKey = secret.secretKey;
  }, 600000);

  afterAll(async () => {
    await stack?.stop();
  }, 60000);

  async function runThroughWarden(addressing: 'path' | 'virtual'): Promise<void> {
    const { runS3Example } = await loadS3Example();
    const bucket = `s24${addressing}${Date.now().toString(36)}`;
    buckets.push(bucket);
    // The same credential in direct access-key mode on Warden's REST data plane: one namespace.
    const pepperx = new PepperXClient(stack.restUrl, { auth: { accessKey, secretKey, tenantId } });
    const lines: string[] = [];
    const summary = await runS3Example({
      endpoint: addressing === 'virtual' ? stack.s3VirtualUrl : stack.s3Url,
      accessKey,
      secretKey,
      region: 'us-west-1',
      addressing,
      bucket,
      pepperx,
      log: (line: string) => lines.push(line),
    });
    checkS3Summary(summary, true);
  }

  it('runs the S3 example path-style', async () => {
    await runThroughWarden('path');
  });

  it('runs the S3 example virtual-hosted under the base domain', async () => {
    await runThroughWarden('virtual');
  });

  it('filters the audit by protocol, request type, and status code', async () => {
    const tenantAudit = admin.tenant(tenantId).audit;
    const created = await auditUntil(
      async () => (await tenantAudit.list({ protocol: 'S3', requestType: 'ContainerCreate', statusCode: 200, maxResults: 100 })).objects,
      (records) => buckets.every((b) => records.some((r) => r.statusDescription?.includes(b))),
    );
    expect(created.length).toBeGreaterThanOrEqual(2);
    for (const record of created) {
      expect([record.protocol, record.requestType, record.statusCode]).toEqual(['s3', 'ContainerCreate', 200]);
    }
    expect(created.some((r) => r.eventType === 'containerProvisioned')).toBe(true);

    // The camelCase protocol the records carry is accepted too, and the enumerate body takes the same filters.
    const deletes = await tenantAudit.enumerate({ protocol: 's3', requestType: 'ContainerDelete', statusCode: 204, maxResults: 100 });
    expect(deletes.objects.length).toBe(buckets.length);
    for (const record of deletes.objects) expect([record.protocol, record.requestType, record.eventType]).toEqual(['s3', 'ContainerDelete', 'containerDeleted']);
    expect((await tenantAudit.enumerate({ protocol: 's3', requestType: 'ContainerCreate', statusCode: 404, maxResults: 100 })).objects).toEqual([]);

    // A successful PutObject is not an audit event, but a denied one is, as request type ObjectWrite: write with a
    // credential capped to the Viewer role.
    const scope = admin.tenant(tenantId);
    const owner = (await scope.users.list({ maxResults: 10 })).objects[0];
    const viewer = await scope.credentials.create({ userId: owner.id, name: 'viewer', authMode: 'hybrid' });
    await scope.credentialScopeAssignments.create({ credentialId: viewer.credential.id, roleName: 'Viewer', resourceScope: 'tenant' });
    const s3 = new S3Client({
      endpoint: stack.s3Url,
      region: 'us-west-1',
      forcePathStyle: true,
      credentials: { accessKeyId: viewer.credential.accessKey, secretAccessKey: viewer.secretKey },
    });
    try {
      const denied = await s3.send(new PutObjectCommand({ Bucket: 'viewer-bucket', Key: 'k', Body: 'x' })).catch((e: any) => e);
      expect(denied?.$metadata?.httpStatusCode).toBe(403);
    } finally {
      s3.destroy();
    }
    const writes = await auditUntil(
      async () => (await tenantAudit.enumerate({ protocol: 's3', requestType: 'ObjectWrite', statusCode: 403, maxResults: 100 })).objects,
      (records) => records.length > 0,
    );
    expect(writes.length).toBeGreaterThan(0);
    for (const record of writes) expect([record.protocol, record.requestType, record.statusCode]).toEqual(['s3', 'ObjectWrite', 403]);
    expect(writes[0].credentialId).toBe(viewer.credential.id);

    const system = await admin.audit.list({ tenantId, protocol: 'S3', requestType: 'ContainerCreate', maxResults: 100 });
    expect(system.objects.length).toBe(created.length);

    const notNumber = await tenantAudit.list({ statusCode: 'abc' as unknown as number }).catch((e: unknown) => e);
    expect(notNumber).toBeInstanceOf(WardenError);
    expect((notNumber as WardenError).statusCode).toBe(400);
  });

  it('reads and updates the S3 settings, and reports a refused base domain by field', async () => {
    const before = await admin.getS3ProtocolSettings();
    expect(before.baseDomains).toContain(stack.s3BaseDomain);
    expect(before.regions).toContain('us-west-1');
    expect(before.postObjectEnabled).toBe(true);
    expect(Array.isArray(await admin.getOverriddenFields())).toBe(true);

    try {
      const off = await admin.updateS3ProtocolSettings({ postObjectEnabled: false });
      expect(off.appliedLive.length).toBeGreaterThan(0);
      expect((await admin.getS3ProtocolSettings()).postObjectEnabled).toBe(false);

      const error = (await admin.updateS3ProtocolSettings({ baseDomains: ['bad domain!'] }).catch((e: unknown) => e)) as WardenError;
      expect(error).toBeInstanceOf(WardenError);
      expect([error.statusCode, error.code]).toEqual([400, 'InvalidSettings']);
      expect(error.fieldErrors.map((f) => f.field)).toContain('DataPlane.S3Protocol.BaseDomains');
      expect((await admin.getS3ProtocolSettings()).baseDomains).toEqual(before.baseDomains);
    } finally {
      await admin.updateS3ProtocolSettings({ postObjectEnabled: before.postObjectEnabled });
    }
    expect(await admin.getS3ProtocolSettings()).toEqual(before);
  });
});
