import { describe, expect, it } from 'vitest';

import { applyAuth, base64Utf8, DEFAULT_AUTH, isAuthActive, loadAuth, saveAuth } from '@utils/explorerAuth.js';

function memoryStorage() {
  const values = new Map();
  return {
    getItem: (key) => (values.has(key) ? values.get(key) : null),
    setItem: (key, value) => values.set(key, String(value)),
    removeItem: (key) => values.delete(key),
    size: () => values.size,
  };
}

describe('API explorer credential', () => {
  it('adds nothing when the type is none', () => {
    expect(applyAuth({ ...DEFAULT_AUTH }, { A: '1' }, { q: '2' })).toEqual({ headers: { A: '1' }, query: { q: '2' } });
    expect(isAuthActive(DEFAULT_AUTH)).toBe(false);
  });

  it('sends a bearer token', () => {
    const auth = { ...DEFAULT_AUTH, type: 'bearer', token: 'sb_abc' };
    expect(applyAuth(auth).headers).toEqual({ Authorization: 'Bearer sb_abc' });
    expect(isAuthActive(auth)).toBe(true);
  });

  it('sends Basic credentials as base64 of their UTF-8 bytes', () => {
    const auth = { ...DEFAULT_AUTH, type: 'basic', username: 'ada', password: 'pässword' };
    expect(applyAuth(auth).headers.Authorization).toBe(`Basic ${base64Utf8('ada:pässword')}`);
    expect(base64Utf8('ada:pässword')).toBe('YWRhOnDDpHNzd29yZA==');
  });

  it('sends an API key in a named header or query parameter', () => {
    expect(applyAuth({ ...DEFAULT_AUTH, type: 'apiKeyHeader', keyValue: 'k1' }).headers).toEqual({ 'x-api-key': 'k1' });
    expect(applyAuth({ ...DEFAULT_AUTH, type: 'apiKeyQuery', keyName: 'apikey', keyValue: 'k2' }).query).toEqual({ apikey: 'k2' });
  });

  it('lets headers and query values the caller typed win', () => {
    const bearer = { ...DEFAULT_AUTH, type: 'bearer', token: 'from-credential' };
    expect(applyAuth(bearer, { authorization: 'Bearer typed' }).headers).toEqual({ authorization: 'Bearer typed' });
    const key = { ...DEFAULT_AUTH, type: 'apiKeyQuery', keyName: 'k', keyValue: 'credential' };
    expect(applyAuth(key, {}, { k: 'typed' }).query).toEqual({ k: 'typed' });
  });

  it('round-trips through storage, and none clears it', () => {
    const storage = memoryStorage();
    const auth = { ...DEFAULT_AUTH, type: 'bearer', token: 't' };
    saveAuth(auth, storage);
    expect(loadAuth(storage)).toEqual(auth);
    saveAuth({ ...auth, type: 'none' }, storage);
    expect(storage.size()).toBe(0);
    expect(loadAuth(storage)).toEqual({ ...DEFAULT_AUTH });
  });

  it('ignores unreadable or unknown stored values', () => {
    const storage = memoryStorage();
    storage.setItem('pepperx.explorer.auth', '{not json');
    expect(loadAuth(storage)).toEqual({ ...DEFAULT_AUTH });
    storage.setItem('pepperx.explorer.auth', JSON.stringify({ type: 'kerberos' }));
    expect(loadAuth(storage).type).toBe('none');
  });
});
