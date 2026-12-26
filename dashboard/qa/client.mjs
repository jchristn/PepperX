// A shell in a client container, for the scripts that paste the commands a page shows (mount.mjs and Warden's).
import { spawn, execFileSync } from 'node:child_process';

/** `run` and `paste` for the user `user` of the container `container`. */
export function clientShell(container, user) {
  /** Run a command in the client as the user, without a terminal. */
  const run = (command) => {
    try {
      return { code: 0, out: execFileSync('docker', ['exec', '-u', user, container, 'bash', '-c', command], { encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe'] }).trim() };
    } catch (error) {
      return { code: error.status, out: `${error.stdout}${error.stderr}`.trim() };
    }
  };

  /** Paste `text` into an interactive shell on a terminal; `answers` are typed when their prompt shows. */
  const paste = (text, answers = []) =>
    new Promise((resolve, reject) => {
      const shell = spawn('docker', ['exec', '-i', '-u', user, '-w', `/home/${user}`, container, 'script', '-qfc', 'bash --norc -i', '/dev/null']);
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

  return { run, paste };
}
