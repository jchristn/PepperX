/**
 * Command console (M16-06): runs one command through `POST /containers/{c}/command` and shows the
 * typed reply. On an object, the key is bound so the operator types `HGETALL` rather than
 * `HGETALL key`; unbound, the first argument after the command is sent as the key unless the command
 * is keyless (FT.*, TS.MGET, KEYS, ...).
 *
 * Keys are bytes (D39, D40). The line is split as redis-cli splits it, so `GET "\xff\x00"` addresses a
 * binary key (sent as `KeyBase64`) and `GET ""` addresses the empty key (sent as `"Key": ""`), while a
 * keyless command sends no key at all. Arguments that are not valid UTF-8 are sent in base64 with
 * `ArgumentEncoding: "Base64"`, and a base64 reply is decoded for display.
 *
 * The last commands are kept per browser (Up and Down recall them), because the console is where an
 * operator repeats a probe while watching a value change.
 */

import React, { useEffect, useRef, useState } from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import { utf8OrNull } from '@utils/valueTypes.js';
import { tabPath } from '@utils/navigation.js';
import { isScriptRefused } from '@utils/scripts.js';
import { encodeArguments, formatKeyRef, tokenizeCommandBytes } from '@utils/keys.js';
import ReplyView from './ReplyView.jsx';
import { PlayIcon, TrashIcon } from '../Icons.jsx';

const HISTORY_KEY = 'pepperx.console.history';
const HISTORY_LIMIT = 20;

/**
 * Commands that take no key, so an unbound console sends all of their words as arguments. A script takes its keys after their number.
 */
const KEYLESS = /^(FT\.|TS\.MGET$|TS\.MRANGE$|TS\.MREVRANGE$|TS\.QUERYINDEX$|KEYS$|SCAN$|DBSIZE$|RANDOMKEY$|FLUSHDB$|EVAL(SHA)?(_RO)?$|FCALL(_RO)?$|SCRIPT$|FUNCTION$)/i;

/** A request with its arguments in wire form; `argumentEncoding` appears only when it is base64. */
function withArguments(command, key, byteArgs) {
  const { args, argumentEncoding } = encodeArguments(byteArgs);
  return argumentEncoding ? { command, key, args, argumentEncoding } : { command, key, args };
}

/**
 * Turn a typed line into the command request: `{ command, key, args, argumentEncoding? }`, or `{ error }`
 * for an empty or unterminated line. `boundKey` is the object the console is attached to (any key
 * reference), or null. An unbound key that is valid UTF-8 is a string (`""` is the empty key); one that is
 * not is a `Uint8Array`, which the API client sends as `KeyBase64`. A null key means a keyless command.
 */
export function toCommandRequest(line, boundKey = null) {
  const tokens = tokenizeCommandBytes(line);
  if (tokens === null) return { error: 'console.unterminated' };
  if (tokens.length === 0) return { error: 'console.empty' };

  const [commandBytes, ...rest] = tokens;
  const command = utf8OrNull(commandBytes) ?? '';
  if (KEYLESS.test(command)) return withArguments(command, null, rest);
  if (boundKey !== null && boundKey !== undefined) return withArguments(command, boundKey, rest);
  if (rest.length === 0) return withArguments(command, null, rest);
  const [keyBytes, ...args] = rest;
  const text = utf8OrNull(keyBytes);
  return withArguments(command, text !== null ? text : keyBytes, args);
}

function readHistory() {
  try {
    const parsed = JSON.parse(window.localStorage.getItem(HISTORY_KEY) ?? '[]');
    return Array.isArray(parsed) ? parsed.filter((entry) => typeof entry === 'string').slice(0, HISTORY_LIMIT) : [];
  } catch {
    return [];
  }
}

function writeHistory(history) {
  try {
    window.localStorage.setItem(HISTORY_KEY, JSON.stringify(history.slice(0, HISTORY_LIMIT)));
  } catch {
    // History is a convenience; a full quota is not worth reporting.
  }
}

export default function CommandConsole({ container, objectKey = null, onExecuted = null }) {
  const { t } = useTranslation();
  const { client, warden = false } = useApp();

  const [line, setLine] = useState('');
  const [history, setHistory] = useState(readHistory);
  const [cursor, setCursor] = useState(-1);
  const [results, setResults] = useState([]);
  const [busy, setBusy] = useState(false);
  const [inputError, setInputError] = useState(null);
  const sequence = useRef(0);

  useEffect(() => {
    setResults([]);
  }, [container, objectKey]);

  const run = async () => {
    const request = toCommandRequest(line, objectKey);
    if (request.error) {
      setInputError(t(request.error));
      return;
    }

    setBusy(true);
    setInputError(null);
    const nextHistory = [line, ...history.filter((entry) => entry !== line)].slice(0, HISTORY_LIMIT);
    setHistory(nextHistory);
    writeHistory(nextHistory);
    setCursor(-1);

    sequence.current += 1;
    const id = sequence.current;
    const started = performance.now();
    try {
      const result = await client.command(container, request.key, request.command, request.args, {
        argumentEncoding: request.argumentEncoding,
      });
      setResults((previous) =>
        [{ id, line, reply: result?.Reply ?? null, encoding: result?.ReplyEncoding ?? null, ms: performance.now() - started }, ...previous].slice(0, HISTORY_LIMIT),
      );
      setLine('');
      onExecuted?.(request);
    } catch (caught) {
      setResults((previous) =>
        [{ id, line, error: caught.message, errorType: caught.errorType, refused: isScriptRefused(caught, request.command), ms: performance.now() - started }, ...previous].slice(0, HISTORY_LIMIT),
      );
    } finally {
      setBusy(false);
    }
  };

  const onKeyDown = (event) => {
    if (event.key === 'Enter') {
      event.preventDefault();
      void run();
    } else if (event.key === 'ArrowUp' && history.length > 0) {
      event.preventDefault();
      const next = Math.min(cursor + 1, history.length - 1);
      setCursor(next);
      setLine(history[next]);
    } else if (event.key === 'ArrowDown') {
      event.preventDefault();
      const next = cursor - 1;
      setCursor(Math.max(next, -1));
      setLine(next >= 0 ? history[next] : '');
    }
  };

  const boundText = objectKey !== null ? formatKeyRef(objectKey).text : null;

  return (
    <div className="console">
      <p className="field-hint">
        {objectKey !== null ? t('console.boundHint', { key: boundText }) : t('console.unboundHint')}
      </p>
      <p className="field-hint">{t('keys.consoleHint')}</p>
      <div className="console-input">
        <span className="console-prompt mono" aria-hidden="true">
          {objectKey !== null ? `${boundText} >` : `${container} >`}
        </span>
        <input
          type="text"
          className="mono"
          value={line}
          spellCheck={false}
          autoComplete="off"
          aria-label={t('console.inputLabel')}
          placeholder={objectKey !== null ? t('console.placeholderBound') : t('console.placeholder')}
          onChange={(event) => {
            setLine(event.target.value);
            setInputError(null);
          }}
          onKeyDown={onKeyDown}
          disabled={busy}
        />
        <button type="button" className="button-primary" onClick={() => void run()} disabled={busy || !line.trim()}>
          <PlayIcon size={14} />
          {t('console.run')}
        </button>
        <button
          type="button"
          className="button-secondary"
          onClick={() => setResults([])}
          disabled={results.length === 0}
          title={t('console.clear')}
          aria-label={t('console.clear')}
        >
          <TrashIcon size={14} />
        </button>
      </div>
      {inputError ? <p className="field-error">{inputError}</p> : null}

      {results.length === 0 ? (
        <p className="muted">{t('console.noResults')}</p>
      ) : (
        <ul className="console-results">
          {results.map((entry) => (
            <li key={entry.id} className={entry.error ? 'is-error' : ''}>
              <div className="console-result-head">
                <code>{entry.line}</code>
                <span className="muted">{t('console.took', { ms: Math.round(entry.ms) })}</span>
              </div>
              {entry.error ? (
                <div className="reply-error" role="alert">
                  {entry.errorType && entry.errorType !== 'CommandError' ? `${entry.errorType}: ` : ''}
                  {entry.error}
                  {entry.refused ? (
                    <>
                      {' '}
                      {warden ? `${t('warden.scripts.notAllowed')} ` : null}
                      {!warden || client?.systemAdmin ? <Link to={tabPath('node', 'settings')}>{t('scripts.allowLink')}</Link> : null}
                    </>
                  ) : null}
                </div>
              ) : (
                <>
                  {entry.encoding === 'Base64' ? <p className="field-hint">{t('console.base64Reply')}</p> : null}
                  <ReplyView reply={entry.reply} encoding={entry.encoding} />
                </>
              )}
            </li>
          ))}
        </ul>
      )}

      {history.length > 0 ? (
        <details className="console-history">
          <summary>{t('console.history', { count: history.length })}</summary>
          <ul>
            {history.map((entry) => (
              <li key={entry}>
                <button type="button" className="link-button mono" onClick={() => setLine(entry)}>
                  {entry}
                </button>
              </li>
            ))}
          </ul>
        </details>
      ) : null}
    </div>
  );
}
