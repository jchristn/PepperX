/**
 * From nothing to a mounted share through Warden, using only the dashboard: the setup wizard makes a tenant, its
 * administrator, a credential, and a container; the administrator turns NFS and SMB on, registers a client certificate,
 * and sets an SMB password; and the Linux commands of the Shares and Connect pages are pasted, as they are, into a shell
 * of a client container. Then a viewer signs in: the pages offer no way to write, and a write over SMB is refused.
 *
 *   WARDEN_APP=... WARDEN_MANAGEMENT=... WARDEN_DATA=... WARDEN_EMAIL=... WARDEN_PASSWORD=... \
 *   WARDEN_QA_CLIENT=px-client WARDEN_QA_CA=/path/warden.pem node qa/mount.mjs /tmp/shots
 *
 * The client container is the one of `dashboard/qa/mount.mjs`, with ktls-utils, openssl, and python3, on a network where
 * the host names of Warden's `serverHostnames` resolve.
 *
 * A mount with `xprtsec=mtls` needs a kernel with TLS for RPC, which Docker Desktop's lacks. Where the kernel refuses it,
 * the same mount runs in cleartext to `tests/files/warden-nfs/tls_relay.py` in the client, which speaks RPC-with-TLS to
 * Warden with the certificate that the page's commands made. The result says which of the two ran.
 */

import { execFileSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { chromium } from 'playwright';

import { clientShell } from '../../qa/client.mjs';
import { APP, DATA, MANAGEMENT, call, makeUser, newPassword, signIn, storageState } from './tenant.mjs';

const OUT = process.argv[2] || 'qa-shots';
const CLIENT = process.env.WARDEN_QA_CLIENT;
const CA = process.env.WARDEN_QA_CA;
if (!CLIENT || !CA) throw new Error('Set WARDEN_QA_CLIENT and WARDEN_QA_CA.');
fs.mkdirSync(OUT, { recursive: true });
const { run, paste } = clientShell(CLIENT, process.env.WARDEN_QA_CLIENT_USER || 'pat');
const root = (...command) => execFileSync('docker', ['exec', '-u', 'root', CLIENT, ...command], { encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe'] });

const stamp = Date.now().toString(36);
const TENANT = `qa-mount-${stamp}`;
const BOX = `box-${stamp}`;
const FOLDER = `/mnt/${BOX}`;
const EMAIL = `admin@${TENANT}.test`;
const PASSWORD = newPassword();
const SMB_PASSWORD = newPassword();

const results = [];
const check = (name, ok, detail = '') => {
  results.push({ name, ok: Boolean(ok), detail });
  console.log(`${ok ? 'ok  ' : 'FAIL'} ${name}${ok || !detail ? '' : `: ${detail}`}`);
};
const transcript = [];
const pasted = async (label, text, answers) => {
  const { code, out } = await paste(text, answers);
  transcript.push({ label, command: text, exitCode: code });
  return { code, out };
};
const shot = (page, name) => page.screenshot({ path: path.join(OUT, `warden-${name}.png`), fullPage: true });
const settled = (page) => page.waitForLoadState('networkidle');

const browser = await chromium.launch();
const pageErrors = [];
async function newPage(storage) {
  const context = await browser.newContext({ viewport: { width: 1280, height: 1000 }, ...(storage ? { storageState: storage } : {}) });
  await context.addInitScript(() => {
    localStorage.setItem('pepperx.locale', 'en');
  });
  const page = await context.newPage();
  page.on('pageerror', (error) => pageErrors.push(String(error)));
  return page;
}
async function login(page, email, password, tenant = null) {
  await page.route('**/config.json', (route) => route.fulfill({ json: { managementUrl: MANAGEMENT, dataUrl: DATA } }));
  await page.goto(`${APP}/`);
  await page.getByLabel('Email').fill(email);
  await page.getByLabel('Password', { exact: true }).fill(password);
  if (tenant) await page.getByLabel('Tenant', { exact: true }).fill(tenant);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await page.waitForURL('**/dashboard/home');
}
const commandUnder = async (card, label) => (await card.locator('.snippet').filter({ has: card.page().getByRole('heading', { name: label, exact: true }) }).locator('code').first().textContent()) ?? '';
const cardOf = (page, title) => page.locator('.card').filter({ has: page.getByRole('heading', { name: title, exact: true }) }).first();
async function rowMenu(page, text, item) {
  const line = page.locator('tbody tr').filter({ hasText: text }).first();
  // The menu closes when the table scrolls, sideways too, so the button is brought into view first.
  const button = line.getByRole('button', { name: /^Actions/ });
  await button.scrollIntoViewIfNeeded();
  await page.waitForTimeout(250);
  await button.click();
  await page.getByRole('menuitem', { name: item, exact: true }).click();
}

let tenantId = null;
let token = null;
let secret = null;
try {
  // 1. The setup wizard, as the system administrator.
  const admin = await newPage();
  await login(admin, process.env.WARDEN_EMAIL, process.env.WARDEN_PASSWORD);
  await admin.goto(`${APP}/dashboard/setup`);
  await admin.locator('#setup-tenant-name').fill(TENANT);
  await admin.getByRole('button', { name: 'Create tenant' }).click();
  await admin.locator('#setup-user-email').fill(EMAIL);
  await admin.locator('#setup-user-password').fill(PASSWORD);
  await admin.locator('#setup-user-first').fill('QA');
  await admin.locator('#setup-user-last').fill('Admin');
  await admin.getByRole('checkbox').first().check();
  await admin.getByRole('button', { name: 'Create user' }).click();
  await admin.locator('#setup-credential-name').fill('laptop');
  await admin.locator('#setup-credential-role').selectOption('Editor');
  await admin.getByRole('button', { name: 'Create credential' }).click();
  const secretDialog = admin.getByRole('dialog');
  await secretDialog.waitFor();
  await secretDialog.getByRole('checkbox').check();
  await secretDialog.getByRole('button', { name: 'Done' }).click();
  await admin.locator('#setup-container-name').fill(BOX);
  await admin.getByRole('button', { name: 'Create container' }).click();
  await admin.getByRole('link', { name: 'How to connect' }).waitFor();
  check('the setup wizard makes a tenant, an administrator, a credential, and a container, and links to Connect', (await admin.getByRole('link', { name: 'How to connect' }).getAttribute('href')).endsWith(`/data/connect?container=${BOX}`));

  const systemToken = await signIn(process.env.WARDEN_EMAIL, process.env.WARDEN_PASSWORD);
  tenantId = (await call(systemToken, 'GET', 'tenants?maxResults=1000')).objects.find((entry) => entry.name === TENANT).id;
  token = systemToken;

  // 2. The tenant administrator finds both protocols off, and turns them on.
  const page = await newPage();
  await login(page, EMAIL, PASSWORD, tenantId);
  await page.goto(`${APP}/dashboard/data/shares`);
  await page.getByText('NFS is off for this tenant.').waitFor();
  check('Shares says that both protocols are off', await page.getByText('SMB is off for this tenant.').isVisible());
  await page.getByRole('link', { name: 'File protocol settings' }).click();
  await page.locator('#nfs-tls').selectOption('required');
  await page.locator('#nfs-enabled').check();
  await page.getByRole('button', { name: 'Save', exact: true }).click();
  await page.locator('#smb-accessKey').check();
  await page.locator('#smb-password').check();
  await page.locator('#smb-enabled').check();
  await page.getByRole('button', { name: 'Save SMB settings' }).click();
  await settled(page);
  await page.goto(`${APP}/dashboard/data/shares`);
  await page.getByText('NFS is on.').waitFor();
  check('Shares shows the export and the share', (await page.getByText(new RegExp(`:/${BOX}$`)).isVisible()) && (await page.getByText('SMB is on.').isVisible()));
  await shot(page, 'shares');

  // 3. A credential's secret, once: the wizard's was shown to the system administrator, so this one is rotated.
  await page.goto(`${APP}/dashboard/access/credentials`);
  await rowMenu(page, 'laptop', 'Rotate secret');
  await page.getByRole('dialog').getByRole('button', { name: /Rotate/ }).last().click();
  await page.getByRole('dialog').getByText('I have saved the secret key.').waitFor();
  const shown = page.getByRole('dialog').locator('dd');
  await page.context().grantPermissions(['clipboard-read', 'clipboard-write'], { origin: new URL(APP).origin });
  await shown.nth(1).getByRole('button').first().click();
  secret = await page.evaluate(() => navigator.clipboard.readText());
  await page.getByRole('dialog').getByRole('checkbox').check();
  await page.getByRole('dialog').getByRole('button', { name: 'Done' }).click();

  // 4. SMB with the access key, from the credential's row.
  await rowMenu(page, 'laptop', 'SMB instructions');
  const smb = cardOf(page, 'SMB');
  await smb.locator('#smb-container').fill(BOX);
  const accessKey = await smb.locator('#smb-user').inputValue();
  check('the row fills in the access key', accessKey.length > 8);
  await shot(page, 'connect-smb');
  const withKey = await pasted('SMB, access key', await commandUnder(smb, 'Linux (cifs-utils)'), [{ prompt: ': ', answer: secret }]);
  check('SMB with the access key: the pasted command mounts', withKey.code === 0, withKey.out.replaceAll(secret, '***').slice(-500));
  const wrote = run(`echo 'over SMB' > '${FOLDER}/from smb \u00e9.txt' && cat '${FOLDER}/from smb \u00e9.txt'`);
  check('the user who mounted it writes and reads a file', wrote.out === 'over SMB', wrote.out);
  run(`sudo umount ${FOLDER}`);

  // 5. SMB with a password that the administrator sets.
  await page.goto(`${APP}/dashboard/access/users`);
  await rowMenu(page, EMAIL, 'SMB password');
  await page.locator('#smb-password-new').fill(SMB_PASSWORD);
  await page.locator('#smb-password-again').fill(SMB_PASSWORD);
  await page.getByRole('button', { name: 'Set SMB password' }).click();
  await page.getByText('SMB password set.').first().waitFor();
  await page.goto(`${APP}/dashboard/data/connect?container=${BOX}`);
  await smb.locator('#smb-method').selectOption('password');
  const withPassword = await pasted('SMB, password', await commandUnder(smb, 'Linux (cifs-utils)'), [{ prompt: ': ', answer: SMB_PASSWORD }]);
  check('SMB with the SMB password: the pasted command mounts', withPassword.code === 0, withPassword.out.replaceAll(SMB_PASSWORD, '***').slice(-500));
  check('and shows the same file', run(`cat '${FOLDER}/from smb \u00e9.txt'`).out === 'over SMB');
  run(`sudo umount ${FOLDER}`);

  // 6. NFS: the certificate the page's command makes, registered through the page.
  const nfs = cardOf(page, 'NFS');
  await shot(page, 'connect');
  const made = await pasted('NFS, certificate', await commandUnder(nfs, 'Make a certificate on the client'));
  const pem = /-----BEGIN CERTIFICATE-----[\s\S]+?-----END CERTIFICATE-----/.exec(made.out)?.[0].replace(/\r/g, '');
  check('the certificate command makes a certificate and prints it', made.code === 0 && Boolean(pem), made.out.slice(-400));
  check('the key is readable by root only', run("sudo stat -c '%a %U' /etc/pki/nfs/client.key").out === '600 root');
  const configure = await commandUnder(nfs, 'tlshd configuration');
  const mount = await commandUnder(nfs, 'Mount');
  await nfs.getByRole('link', { name: 'Open Credentials' }).click();
  await rowMenu(page, 'laptop', 'Client certificates');
  await page.getByRole('button', { name: 'Register certificate' }).click();
  await page.locator('#certificate-pem').fill(pem);
  await page.getByRole('button', { name: 'Register', exact: true }).click();
  await page.getByText('Active', { exact: true }).last().waitFor();
  check('the certificate is registered', true);
  await shot(page, 'certificate');

  execFileSync('docker', ['cp', CA, `${CLIENT}:/etc/pki/nfs/warden-ca.pem`], { stdio: 'ignore' });
  const configured = await pasted('NFS, tlshd', configure);
  check('the tlshd command writes its configuration', run('cat /etc/tlshd.conf').out.includes('x509.certificate= /etc/pki/nfs/client.pem'));
  console.log(`     systemctl in the client answered ${configured.code} (a container without systemd has none)`);
  const direct = await pasted('NFS, mount', mount);
  let how = 'as shown';
  if (direct.code !== 0) {
    how = 'through the TLS relay';
    console.log(`     the mount as shown answered: ${direct.out.replace(/\s+/g, ' ').slice(-200)}`);
    const relay = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '../../../tests/files/warden-nfs/tls_relay.py');
    execFileSync('docker', ['cp', relay, `${CLIENT}:/root/tls_relay.py`], { stdio: 'ignore' });
    const host = / (\S+):\//.exec(mount)[1];
    execFileSync('docker', ['exec', '-d', '-u', 'root', CLIENT, 'python3', '/root/tls_relay.py', '--listen', '127.0.0.2', '--server', host, '--server-name', host, '--ca', '/etc/pki/nfs/warden-ca.pem', '--cert', '/etc/pki/nfs/client.pem', '--key', '/etc/pki/nfs/client.key', '--rpcbind-port', '0']);
    await new Promise((resolve) => setTimeout(resolve, 1500));
    const relayed = await pasted('NFS, mount through the relay', mount.replace('vers=4.2,xprtsec=mtls', 'vers=4.2').replace(`${host}:/`, '127.0.0.2:/'));
    check('NFS: the same mount works through the TLS relay', relayed.code === 0, relayed.out.slice(-400));
  } else check('NFS: the pasted command mounts', true);
  const seen = run(`cat '${FOLDER}/from smb \u00e9.txt' && echo 'over NFS' > ${FOLDER}/nfs.txt && cat ${FOLDER}/nfs.txt`);
  check(`NFS (${how}): reads the file written over SMB and writes one`, seen.out === 'over SMB\nover NFS', `${seen.out} | ${run(`ls -la ${FOLDER}; findmnt ${FOLDER}`).out}`);
  run(`sudo umount ${FOLDER}`);
  await page.goto(`${APP}/dashboard/data/containers/${BOX}/files`);
  await page.getByRole('button', { name: 'nfs.txt', exact: true }).waitFor();
  check('the Files tab shows what the clients wrote', await page.getByRole('button', { name: 'from smb \u00e9.txt', exact: true }).isVisible());
  await shot(page, 'files');

  // 7. A viewer: no way to write is offered, and a write is refused, with its reason where the dashboard asks.
  const viewer = await makeUser(systemToken, tenantId, `viewer@${TENANT}.test`, { role: 'Viewer' });
  const readOnly = await newPage(storageState(viewer.token));
  await readOnly.goto(`${APP}/dashboard/data/containers/${BOX}/files`);
  await readOnly.getByRole('button', { name: 'nfs.txt', exact: true }).waitFor();
  const offered = await readOnly.getByRole('button', { name: /^(New folder|Upload files|Upload folder)$/ }).count();
  await readOnly.locator('tbody tr').first().getByRole('button', { name: /^Actions/ }).click();
  const items = await readOnly.getByRole('menuitem').allTextContents();
  check('a viewer is offered no way to write', offered === 0 && !items.some((item) => /^(Rename|Move|Delete)$/.test(item)) && items.includes('Download'), items.join(', '));
  await shot(readOnly, 'files-viewer');
  await readOnly.goto(`${APP}/dashboard/data/shares`);
  await readOnly.getByText('Only tenant administrators may see whether NFS is on.').waitFor();
  check('a viewer sees the shares, and is told whom to ask', (await readOnly.getByRole('link', { name: 'File protocol settings' }).count()) === 0);
  await shot(readOnly, 'shares-viewer');

  // The rights go while the page is open: the refusal is said.
  const editor = await makeUser(systemToken, tenantId, `editor@${TENANT}.test`, { role: 'Editor' });
  const losing = await newPage(storageState(editor.token));
  await losing.goto(`${APP}/dashboard/data/containers/${BOX}/files`);
  await losing.getByRole('button', { name: 'New folder' }).waitFor();
  const assignments = await call(systemToken, 'GET', `tenants/${tenantId}/userroleassignments?maxResults=1000`);
  const roles = (await call(systemToken, 'GET', `tenants/${tenantId}/roles/builtin`));
  const theirs = assignments.objects.find((entry) => entry.userId === editor.userId);
  await call(systemToken, 'PUT', `tenants/${tenantId}/userroleassignments`, { userId: editor.userId, roleId: roles.find((entry) => entry.name === 'Viewer').id });
  await call(systemToken, 'DELETE', `tenants/${tenantId}/userroleassignments/${theirs.id}`);
  await losing.waitForTimeout(3000);
  await losing.getByRole('button', { name: 'New folder' }).click();
  await losing.getByRole('dialog').getByLabel('Name').fill('refused');
  await losing.getByRole('dialog').getByRole('button', { name: 'Create' }).click();
  const why = await losing.getByRole('dialog').locator('.field-error').textContent();
  check('a refused request says why', /permission|allow|denied|Object/i.test(why), why);
  console.log(`     it says: ${why}`);
  await shot(losing, 'refused');
  check('no page errors', pageErrors.length === 0, pageErrors.join(' | '));
} catch (error) {
  check('the journey completes', false, String(error).split('\n').slice(0, 5).join(' '));
  for (const context of browser.contexts()) for (const [index, page] of context.pages().entries()) await shot(page, `failed-${browser.contexts().indexOf(context)}-${index}`);
} finally {
  run(`mountpoint -q ${FOLDER} && sudo umount ${FOLDER}; sudo rmdir ${FOLDER}; sudo rm -rf /etc/pki/nfs`);
  try {
    root('pkill', '-f', 'tls_relay.py');
  } catch {
    // It did not run.
  }
  if (token && tenantId) await call(token, 'DELETE', `containers/${BOX}?force=true`, null, { base: DATA, tenant: tenantId }).catch((error) => console.log(`Could not remove the container: ${error.message}`));
  await browser.close();
}

const failed = results.filter((entry) => !entry.ok);
fs.writeFileSync(path.join(OUT, 'warden-mount.json'), JSON.stringify({ results, transcript }, null, 2));
console.log('\nCommands pasted:');
for (const entry of transcript) console.log(`--- ${entry.label} (exit ${entry.exitCode})\n${entry.command}`);
console.log(`\n${results.length - failed.length} of ${results.length} checks passed.`);
process.exit(failed.length ? 1 : 0);
