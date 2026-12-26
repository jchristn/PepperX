/**
 * W16.9: the i18n checks run as a test, so `npm test` fails on a missing key, an orphan key, a locale that drifts
 * from English, or a catalog with bad bytes. Dynamic keys (navigation, page configurations, enums) are checked here
 * because a static scan cannot see them.
 */

import path from 'node:path';
import { describe, expect, it } from 'vitest';

import { runChecks } from '../../../scripts/i18nScan.mjs';
import de from '../../i18n/warden/de.json';
import en from '../../i18n/warden/en.json';
import es from '../../i18n/warden/es.json';
import fr from '../../i18n/warden/fr.json';
import ja from '../../i18n/warden/ja.json';
import zh from '../../i18n/warden/zh.json';
import { ROLE_BADGES } from '../auth/access.js';
import { NAV_GROUPS, NAV_ITEMS } from '../navigation.js';
import { AUDIT_EVENTS, AUTH_MODES, OPERATION_TYPES, RESOURCE_TYPES } from '../views/admin/resources.jsx';
import { KERBEROS_FLAVORS, MAPPING_RULES, NFS_METHODS, NFS_MODES, SMB_ENCRYPTION, SMB_METHODS } from '../fileProtocols.js';
import { PROTOCOLS } from '../views/RequestHistoryView.jsx';
import { enumKey } from '../format.js';
import { expand, pseudoCatalog } from '../../i18n/pseudo.js';

const SRC = path.resolve(__dirname, '../..');
const LOCALES = { en, de, es, fr, ja, zh };

describe('catalog checks', () => {
  const result = runChecks(SRC);

  it('has no missing keys', () => expect(result.missing).toEqual([]));
  it('has no orphan keys', () => expect(result.orphans).toEqual([]));
  it('has the same keys in every locale', () => expect(result.drift).toEqual([]));
  it('has clean UTF-8 with no banned dashes', () => expect(result.encoding).toEqual([]));
});

describe('dynamic keys', () => {
  it('names every navigation group and item', () => {
    for (const group of NAV_GROUPS) expect(en.nav.group[group.id], group.id).toBeTruthy();
    for (const item of NAV_ITEMS) expect(en.nav[item.id], item.id).toBeTruthy();
  });

  it('labels every enum value the forms offer', () => {
    for (const value of RESOURCE_TYPES) expect(en.enum.resourceType[enumKey(value)], value).toBeTruthy();
    for (const value of OPERATION_TYPES) expect(en.enum.operationType[enumKey(value)], value).toBeTruthy();
    for (const value of AUTH_MODES) expect(en.enum.authMode[enumKey(value)], value).toBeTruthy();
    for (const value of PROTOCOLS) expect(en.enum.protocol[enumKey(value)], value).toBeTruthy();
    for (const value of AUDIT_EVENTS) expect(en.enum.auditEvent[enumKey(value)], value).toBeTruthy();
    for (const value of NFS_MODES) expect(en.enum.fileAuthMode[value], value).toBeTruthy();
    for (const value of KERBEROS_FLAVORS) expect(en.enum.kerberosFlavor[value], value).toBeTruthy();
    for (const value of MAPPING_RULES) expect(en.enum.kerberosMappingRule[value], value).toBeTruthy();
    for (const value of NFS_METHODS) expect(en.enum.nfsMethod[value], value).toBeTruthy();
    for (const value of SMB_METHODS) expect(en.enum.smbMethod[value], value).toBeTruthy();
    for (const value of SMB_ENCRYPTION) expect(en.enum.smbEncryption[value], value).toBeTruthy();
  });

  it('labels and explains every role badge in every locale', () => {
    for (const [locale, catalog] of Object.entries(LOCALES)) {
      for (const badge of ROLE_BADGES) {
        expect(catalog.roles[badge], `${locale}: ${badge}`).toBeTruthy();
        expect(catalog.roles[`${badge}Help`], `${locale}: ${badge}Help`).toBeTruthy();
      }
    }
  });

  it('gives every record page a title, summary, noun, and empty message', () => {
    for (const id of ['tenants', 'accounts', 'administrators', 'users', 'credentials', 'registry', 'findings', 'roles', 'permissions', 'rolePermissions', 'userRoleAssignments', 'userRoleMaps', 'credentialScopeAssignments', 'sessions', 'audit', 'kerberosRealms']) {
      for (const field of ['title', 'summary', 'noun', 'empty']) expect(en.pages[id]?.[field], `${id}.${field}`).toBeTruthy();
    }
  });
});

describe('pseudo locales', () => {
  it('expands text but keeps interpolations intact', () => {
    const catalog = pseudoCatalog({ a: 'Hello {{name}}', b: { c: 'Sign in' } }, expand);
    expect(catalog.a).toContain('{{name}}');
    expect(catalog.a.length).toBeGreaterThan('Hello {{name}}'.length);
    expect(catalog.b.c).not.toBe('Sign in');
  });
});
