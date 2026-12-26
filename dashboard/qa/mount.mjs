// From nothing to a mounted share, using only the dashboard: make a container, export it over NFS, add an SMB account
// and a share, open Connect, and paste the Linux commands it shows into a shell of a client container, as they are.
//
// The node must serve NFS and SMB on a Docker network that the client container is on, under the host name in
// PEPPERX_ENDPOINT, so that the commands hold a name the client can reach. This browser gets there through a published
// port: PEPPERX_QA_RESOLVE="px-node:8000=127.0.0.1:18515".
//
//   PEPPERX_DASHBOARD=http://127.0.0.1:3000 PEPPERX_ENDPOINT=http://px-node:8000 \
//   PEPPERX_QA_RESOLVE=px-node:8000=127.0.0.1:18515 PEPPERX_QA_CLIENT=px-client node qa/mount.mjs /tmp/shots
//
// The client container runs privileged and has nfs-common, cifs-utils, sudo, util-linux (`script`), and a user with
// uid 1000 who may use sudo without a password (PEPPERX_QA_CLIENT_USER, default `pat`).
import { chromium } from 'playwright';
import { spawn, execFileSync } from 'node:child_process';
import { randomBytes } from 'node:crypto';
import fs from 'node:fs';
import path from 'node:path';

const OUT = process.argv[2] || 'qa-shots';
const BASE = process.env.PEPPERX_DASHBOARD || 'http://127.0.0.1:3000';
const ENDPOINT = process.env.PEPPERX_ENDPOINT;
const CLIENT = process.env.PEPPERX_QA_CLIENT;
const USER = process.env.PEPPERX_QA_CLIENT_USER || 'pat';
const NETWORKS = process.env.PEPPERX_QA_NETWORKS || '192.168.0.0/16\n172.16.0.0/12\n10.0.0.0/8';
const RESOLVE = process.env.PEPPERX_QA_RESOLVE;
if (!ENDPOINT || !CLIENT) throw new Error('Set PEPPERX_ENDPOINT and PEPPERX_QA_CLIENT.');
fs.mkdirSync(OUT, { recursive: true });

const stamp = Date.now().toString(36);
const BOX = `qa-mount-${stamp}`;
const ACCOUNT = `qa${stamp}`;
const PASSWORD = randomBytes(12).toString('base64url');

const results = [];
const check = (name, ok, detail = '') => {
  results.push({ name, ok: Boolean(ok), detail });
  console.log(`${ok ? 'ok  ' : 'FAIL'} ${name}${ok || !detail ? '' : `: ${detail}`}`);
};

/** Run a command in the client as the user, without a terminal. */
const run = (command) => {
  try {
    return { code: 0, out: execFileSync('docker', ['exec', '-u', USER, CLIENT, 'bash', '-c', command], { encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe'] }).trim() };
  } catch (error) {
    return { code: error.status, out: `${error.stdout}${error.stderr}`.trim() };
  }
};

/** Paste `text` into an interactive shell on a terminal; `answers` are typed when their prompt shows. */
const paste = (text, answers = []) =>
  new Promise((resolve, reject) => {
    const shell = spawn('docker', ['exec', '-i', '-u', USER, '-w', `/home/${USER}`, CLIENT, 'script', '-qfc', 'bash --norc -i', '/dev/null']);
    let seen = '';
    let stage = 'start';
    const waiting = [...answers];
    const timer = setTimeout(() => {
      shell.kill();
      reject(new Error(`The shell did not finish: ${seen.slice(-400)}`));
    }, 60000);
    // One thing at a time, as a person does: what is typed ahead goes to `sudo`, which has a terminal of its own.
    let from = 0;
    shell.stdout.on('data', (data) => {
      seen += data;
      const fresh = seen.slice(from);
      const isPrompt = /bash[^\n]*\$ $/.test(fresh);
      if (stage === 'start' && isPrompt) {
        stage = 'pasted';
        from = seen.length;
        shell.stdin.write(`${text}\n`);
      } else if (stage === 'pasted' && waiting.length && fresh.endsWith(waiting[0].prompt)) {
        from = seen.length;
        shell.stdin.write(`${waiting.shift().answer}\n`);
      } else if (stage === 'pasted' && !waiting.length && isPrompt) {
        stage = 'done';
        shell.stdin.write('echo "exit code $?"; exit\n');
      }
    });
    shell.on('close', () => {
      clearTimeout(timer);
      const code = /exit code (\d+)/.exec(seen.replace(/echo "exit code[^\n]*/g, ''))?.[1];
      resolve({ code: Number(code ?? -1), out: seen });
    });
  });

const browser = await chromium.launch({ args: RESOLVE ? [`--host-resolver-rules=MAP ${RESOLVE.replace('=', ' ')}`] : [] });
const context = await browser.newContext({ viewport: { width: 1280, height: 1000 } });
await context.addInitScript((endpoint) => {
  localStorage.setItem('pepperx.endpoint', endpoint);
  localStorage.setItem('pepperx.locale', 'en');
  localStorage.setItem('pepperx.setupDismissed', 'true');
}, ENDPOINT);
const page = await context.newPage();
const pageErrors = [];
page.on('pageerror', (error) => pageErrors.push(String(error)));

const commandUnder = async (card, label) => (await card.locator('.snippet').filter({ hasText: label }).locator('code').first().textContent()) ?? '';
const transcript = [];
const pasted = async (label, text, answers) => {
  const { code, out } = await paste(text, answers);
  transcript.push({ label, command: text, exitCode: code });
  check(`${label}: the pasted command succeeds`, code === 0, out.slice(-600));
  return code === 0;
};

try {
  // 1. A container, with files that belong to the person's own user ID.
  await page.goto(`${BASE}/data/containers`);
  await page.getByRole('button', { name: 'New container' }).first().click();
  const create = page.getByRole('dialog');
  await create.getByLabel('Name', { exact: true }).fill(BOX);
  await create.getByRole('button', { name: 'Files' }).click();
  await create.getByLabel('Chunk size').selectOption({ label: '1 MiB' });
  await create.getByRole('button', { name: 'Defaults for new files' }).click();
  await create.getByLabel('Owner (user ID)').fill('1000');
  await create.getByLabel('Group (group ID)').fill('1000');
  await page.screenshot({ path: path.join(OUT, 'mount-create.png') });
  await create.getByRole('button', { name: 'Create' }).click();
  await page.getByText(`Container ${BOX} created.`).waitFor();
  check('the container is created and the page says how to go on', true);

  // 2. An NFS export of it.
  await page.getByRole('link', { name: 'Export over NFS' }).click();
  const add = page.getByRole('dialog', { name: 'Add NFS export' });
  await page.waitForFunction((name) => document.getElementById('nfs-export-container')?.value === name, BOX);
  check('the export dialog knows the container', true);
  await add.getByLabel('Name', { exact: true }).fill(BOX);
  await add.getByLabel('Client networks').fill(NETWORKS);
  await add.getByRole('button', { name: 'Save' }).click();
  await page.getByRole('link', { name: 'How to connect' }).click();

  // 3. The mount commands, one version after the other.
  const nfs = page.locator('#nfs');
  await nfs.getByLabel('Version').waitFor();
  check('Connect opens at the new export', (await nfs.getByLabel('Export').inputValue()) === BOX);
  await page.screenshot({ path: path.join(OUT, 'mount-connect-nfs.png'), fullPage: true });
  const versions = await nfs.getByLabel('Version').locator('option').evaluateAll((all) => all.map((option) => option.value));
  const folder = `/mnt/${BOX}`;
  for (const version of versions) {
    await nfs.getByLabel('Version').selectOption(version);
    const label = `NFSv${version}`;
    if (!(await pasted(label, await commandUnder(nfs, 'Mount:')))) continue;
    const used = run(`findmnt -no FSTYPE,OPTIONS ${folder}`).out;
    check(`${label}: mounted with that version`, used.includes(`vers=${version === '3' ? '3' : version}`), used);
    const wrote = run(`echo 'over ${label}' > '${folder}/from ${version}.txt' && cat '${folder}/from ${version}.txt' && ls -ln ${folder} | tail -n +2`);
    check(`${label}: the user writes and reads a file`, wrote.code === 0 && wrote.out.startsWith(`over ${label}`), wrote.out);
    check(`${label}: unmounts`, run(`sudo umount ${folder}`).code === 0);
  }
  // The line for /etc/fstab, used the way the start of the system uses it.
  await nfs.getByLabel('Version').selectOption(versions[0]);
  const line = await commandUnder(nfs, '/etc/fstab');
  const fstab = run(`echo '${line}' | sudo tee -a /etc/fstab >/dev/null && sudo mount ${folder} && cat '${folder}/from ${versions[0]}.txt'; code=$?; sudo umount ${folder}; sudo sed -i '\\#${BOX}#d' /etc/fstab; exit $code`);
  transcript.push({ label: '/etc/fstab', command: line, exitCode: fstab.code });
  check('/etc/fstab: the line mounts', fstab.code === 0, fstab.out);

  // 4. What the clients wrote, in the dashboard.
  await page.goto(`${BASE}/data/containers/${BOX}/files`);
  await page.locator('tbody .file-name').first().waitFor();
  const shown = await page.locator('tbody .file-name').evaluateAll((all) => all.map((node) => node.textContent));
  check('the Files tab shows what the clients wrote', versions.every((version) => shown.includes(`from ${version}.txt`)), JSON.stringify(shown));

  // 5. An SMB account and a share.
  await page.goto(`${BASE}/files/accounts?add=1`);
  const account = page.getByRole('dialog', { name: 'Add SMB account' });
  await account.getByLabel('Name', { exact: true }).fill(ACCOUNT);
  await account.getByLabel('User ID').fill('1000');
  await account.getByLabel('Group ID').fill('1000');
  await account.getByLabel('Password', { exact: true }).fill(PASSWORD);
  await account.getByLabel('Confirm').fill(PASSWORD);
  await account.getByRole('button', { name: 'Add' }).click();
  await account.waitFor({ state: 'detached' });
  await page.goto(`${BASE}/files/shares?add=${BOX}`);
  const share = page.getByRole('dialog', { name: 'Add SMB share' });
  await share.getByRole('button', { name: 'Choose...' }).click();
  const picker = page.getByRole('dialog', { name: `Choose a folder in ${BOX}` });
  await picker.getByRole('button', { name: 'Choose this folder' }).click();
  await share.getByLabel('Name', { exact: true }).fill(BOX);
  await share.getByLabel('Client networks').fill(NETWORKS);
  await share.getByRole('button', { name: /^(Save|Add)$/ }).click();
  await page.getByRole('link', { name: 'How to connect' }).click();
  const smb = page.locator('#smb');
  await smb.getByRole('tab', { name: 'Linux' }).click();
  await smb.getByLabel('Sign in as').selectOption({ label: ACCOUNT });
  await page.screenshot({ path: path.join(OUT, 'mount-connect-smb.png'), fullPage: true });
  await pasted('SMB password file', await commandUnder(smb, 'First save the password'), [{ prompt: `Password for ${ACCOUNT}: `, answer: PASSWORD }]);
  check('SMB: only root can read the password file', run(`stat -c '%a %U' /etc/pepperx-${BOX}.cred`).out === '600 root', run(`stat -c '%a %U' /etc/pepperx-${BOX}.cred`).out);
  if (await pasted('SMB', await commandUnder(smb, 'Then mount'))) {
    const wrote = run(`cat '${folder}/from ${versions[0]}.txt' && echo smb > '${folder}/from smb.txt' && cat '${folder}/from smb.txt'`);
    check('SMB: the user reads the file written over NFS and writes one', wrote.code === 0 && wrote.out.endsWith('smb'), wrote.out);
    check('SMB: unmounts', run(`sudo umount ${folder}`).code === 0);
  }
  await smb.getByLabel('Sign in as').selectOption({ label: ACCOUNT });
  check('no page errors', pageErrors.length === 0, pageErrors.join(' | '));
} catch (error) {
  check('the journey completes', false, String(error).split('\n').slice(0, 4).join(' '));
  await page.screenshot({ path: path.join(OUT, 'mount-failed.png'), fullPage: true });
} finally {
  // What was made: over the API from the page, whose browser can reach the node under its name.
  run(`mountpoint -q /mnt/${BOX} && sudo umount /mnt/${BOX}; sudo rmdir /mnt/${BOX}; sudo rm -f /etc/pepperx-${BOX}.cred`);
  await page.evaluate(
    async ({ endpoint, box, account }) => {
      const read = async (route) => (await (await fetch(`${endpoint}/v1.0/${route}`)).json()).Objects ?? [];
      const remove = (route) => fetch(`${endpoint}/v1.0/${route}`, { method: 'DELETE' });
      for (const entry of await read(`admin/nfs/exports?container=${box}`)) await remove(`admin/nfs/exports/${entry.Id}`);
      for (const entry of await read(`admin/smb/shares?container=${box}`)) await remove(`admin/smb/shares/${entry.Id}`);
      for (const entry of await read('admin/smb/accounts')) if (entry.Name === account) await remove(`admin/smb/accounts/${entry.Id ?? entry.Name}`);
      await remove(`containers/${box}?force=true`);
    },
    { endpoint: ENDPOINT, box: BOX, account: ACCOUNT },
  ).catch((error) => console.log(`Could not clean up: ${error.message}`));
  await browser.close();
}

const failed = results.filter((entry) => !entry.ok);
fs.writeFileSync(path.join(OUT, 'mount.json'), JSON.stringify({ results, transcript }, null, 2));
console.log('\nCommands pasted:');
for (const entry of transcript) console.log(`--- ${entry.label} (exit ${entry.exitCode})\n${entry.command}`);
console.log(`\n${results.length - failed.length} of ${results.length} checks passed.`);
process.exit(failed.length ? 1 : 0);
