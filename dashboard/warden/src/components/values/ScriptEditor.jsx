/**
 * Lua script editor: a multi-line source (or the name of a function), keys and arguments one per line, and the reply. It runs
 * `EVAL` or `FCALL` through `POST /containers/{c}/command`, which a node refuses unless `Resp.Scripting.AllowOnCommandInterface` is
 * on; the editor says so before and after a run. Through Warden, only a system administrator may read the node's settings, so others
 * learn it from the refusal. Ctrl+Enter or Cmd+Enter runs.
 */

import React, { useEffect, useRef, useState } from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import { tabPath } from '@utils/navigation.js';
import { buildScriptCall, isScriptRefused } from '@utils/scripts.js';
import { Field } from '../FilterBar.jsx';
import { PlayIcon } from '../Icons.jsx';
import ReplyView from './ReplyView.jsx';

const EXAMPLE = "-- KEYS and ARGV hold the lines below\nlocal total = redis.call('INCRBY', KEYS[1], ARGV[1])\nreturn {KEYS[1], total}\n";

export default function ScriptEditor({ container }) {
  const { t } = useTranslation();
  const { client, warden = false } = useApp();
  const readsNode = !warden || Boolean(client?.systemAdmin);

  const [form, setForm] = useState({ kind: 'script', source: EXAMPLE, name: '', keys: 'visits', args: '1', readOnly: false });
  const [functions, setFunctions] = useState([]);
  const [allowed, setAllowed] = useState(true);
  const [busy, setBusy] = useState(false);
  const [result, setResult] = useState(null);
  const latest = useRef(0);

  useEffect(() => {
    latest.current += 1;
    setResult(null);
    setBusy(false);
  }, [container]);

  useEffect(() => {
    if (!client || !readsNode) return;
    client
      .serverSettings()
      .then((settings) => setAllowed(!settings?.Scripting || (settings.Scripting.Enabled && settings.Scripting.AllowOnCommandInterface)))
      .catch(() => setAllowed(true));
    // The node lists the libraries of every tenant.
    if (warden) return;
    client
      .functionLibraries()
      .then((list) => setFunctions((list?.Libraries ?? []).flatMap((library) => (library.Functions ?? []).map((entry) => entry.Name))))
      .catch(() => setFunctions([]));
  }, [client, readsNode, warden]);

  const set = (name, value) => setForm((previous) => ({ ...previous, [name]: value }));
  const target = form.kind === 'function' ? form.name.trim() : form.source;
  const ready = !busy && target.trim() !== '';

  const run = async () => {
    if (!ready) return;
    const call = buildScriptCall({ kind: form.kind, target, keys: form.keys, args: form.args, readOnly: form.readOnly });
    latest.current += 1;
    const id = latest.current;
    const started = performance.now();
    setBusy(true);
    let next;
    try {
      const reply = await client.command(container, null, call.command, call.args);
      next = { reply: reply?.Reply ?? null, encoding: reply?.ReplyEncoding ?? null };
    } catch (caught) {
      next = { error: caught.message, refused: isScriptRefused(caught, call.command) };
    }
    // The container may have changed while the script ran.
    if (id !== latest.current) return;
    setResult({ ...next, ms: performance.now() - started });
    if (next.refused) setAllowed(false);
    else if (!next.error) setAllowed(true);
    setBusy(false);
  };

  const onKeyDown = (event) => {
    if (event.key === 'Enter' && (event.ctrlKey || event.metaKey)) {
      event.preventDefault();
      void run();
    }
  };

  return (
    <div className="card-padded query-form script-editor">
      {allowed ? null : (
        <p className="banner banner-warning" role="status">
          {warden ? t('warden.scripts.notAllowed') : t('scripts.notAllowed')}{' '}
          {readsNode ? <Link to={tabPath('node', 'settings')}>{t('nav.settings')}</Link> : null}
        </p>
      )}
      <div className="inline-filters">
        <label htmlFor="script-kind">
          <span>{t('scripts.kind')}</span>
          <select id="script-kind" value={form.kind} onChange={(event) => set('kind', event.target.value)}>
            <option value="script">{t('scripts.kindScript')}</option>
            <option value="function">{t('scripts.kindFunction')}</option>
          </select>
        </label>
        <label className="checkbox-row" htmlFor="script-read-only">
          <input id="script-read-only" type="checkbox" checked={form.readOnly} onChange={(event) => set('readOnly', event.target.checked)} />
          <span>{t('scripts.readOnly')}</span>
        </label>
      </div>

      {form.kind === 'function' ? (
        <Field id="script-function" label={t('scripts.functionName')} hint={t('scripts.functionHint')}>
          <input
            id="script-function"
            className="mono"
            type="text"
            list="script-functions"
            spellCheck={false}
            autoComplete="off"
            value={form.name}
            onChange={(event) => set('name', event.target.value)}
            onKeyDown={onKeyDown}
          />
          <datalist id="script-functions">
            {functions.map((name) => (
              <option key={name} value={name} />
            ))}
          </datalist>
        </Field>
      ) : (
        <Field id="script-source" label={t('scripts.source')} hint={t('scripts.sourceHint')}>
          <textarea
            id="script-source"
            className="mono script-source"
            rows={12}
            wrap="off"
            spellCheck={false}
            autoCapitalize="off"
            value={form.source}
            onChange={(event) => set('source', event.target.value)}
            onKeyDown={onKeyDown}
          />
        </Field>
      )}

      <div className="script-inputs">
        <Field id="script-keys" label={t('scripts.keys')} hint={t('scripts.linesHint')}>
          <textarea id="script-keys" className="mono" rows={3} spellCheck={false} value={form.keys} onChange={(event) => set('keys', event.target.value)} onKeyDown={onKeyDown} />
        </Field>
        <Field id="script-args" label={t('scripts.arguments')} hint={t('scripts.linesHint')}>
          <textarea id="script-args" className="mono" rows={3} spellCheck={false} value={form.args} onChange={(event) => set('args', event.target.value)} onKeyDown={onKeyDown} />
        </Field>
      </div>

      <div>
        <button type="button" className="button-primary" onClick={() => void run()} disabled={!ready}>
          <PlayIcon size={14} />
          {busy ? t('common.loading') : t('scripts.run')}
        </button>
      </div>

      {result ? (
        <div className="script-result" aria-live="polite">
          <p className="muted">{t('console.took', { ms: Math.round(result.ms) })}</p>
          {result.error ? (
            <div className="reply-error" role="alert">
              {result.error}
            </div>
          ) : (
            <>
              {result.encoding === 'Base64' ? <p className="field-hint">{t('console.base64Reply')}</p> : null}
              <ReplyView reply={result.reply} encoding={result.encoding} />
            </>
          )}
        </div>
      ) : null}
    </div>
  );
}
