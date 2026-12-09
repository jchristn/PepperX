/**
 * Renders a typed command reply (the JSON the command endpoint returns) the way redis-cli prints one:
 * `(nil)`, quoted strings, numbers, booleans, numbered arrays, and maps as key and value pairs. A nested
 * error (a failed command inside a transaction) is shown as Redis's error text.
 *
 * With `encoding="Base64"` (the server sends `"ReplyEncoding": "Base64"` when any string is not valid
 * UTF-8, such as a SCAN over binary keys), every string is decoded: valid UTF-8 shows as text, anything
 * else in redis-cli's quoted form with a "binary" badge.
 */

import React from 'react';
import { useTranslation } from 'react-i18next';

import { replyKind, utf8OrNull } from '@utils/valueTypes.js';
import { decodeBase64, quoteBytes } from '@utils/keys.js';
import { Badge } from '../Badges.jsx';

/** A reply string as shown: `{ text, binary }`, decoding base64 when the reply is base64. */
export function replyText(value, encoding = null) {
  if (encoding !== 'Base64') return { text: `"${value}"`, binary: false };
  const bytes = decodeBase64(value);
  if (bytes === null) return { text: `"${value}"`, binary: false };
  const text = utf8OrNull(bytes);
  return text !== null ? { text: `"${text}"`, binary: false } : { text: quoteBytes(bytes), binary: true };
}

export default function ReplyView({ reply, depth = 0, encoding = null }) {
  const { t } = useTranslation();
  const kind = replyKind(reply);

  switch (kind) {
    case 'null':
      return <span className="reply-null">{t('console.nil')}</span>;
    case 'string': {
      const shown = replyText(reply, encoding);
      return (
        <span className="reply-string">
          {shown.text}
          {shown.binary ? (
            <>
              {' '}
              <Badge tone="info" title={t('keys.binaryHint')}>
                {t('keys.binary')}
              </Badge>
            </>
          ) : null}
        </span>
      );
    }
    case 'number':
      return <span className="reply-number">{String(reply)}</span>;
    case 'boolean':
      return <span className="reply-boolean">{reply ? t('console.true') : t('console.false')}</span>;
    case 'error':
      return <span className="reply-error">{reply.Error}</span>;
    case 'array':
      if (reply.length === 0) return <span className="reply-null">{t('console.emptyArray')}</span>;
      return (
        <ol className="reply-array" data-depth={depth}>
          {reply.map((entry, index) => (
            // Array replies are positional; the index is the identity.
            // eslint-disable-next-line react/no-array-index-key
            <li key={index}>
              <ReplyView reply={entry} depth={depth + 1} encoding={encoding} />
            </li>
          ))}
        </ol>
      );
    default: {
      const entries = Object.entries(reply);
      if (entries.length === 0) return <span className="reply-null">{t('console.emptyMap')}</span>;
      return (
        <dl className="reply-map" data-depth={depth}>
          {entries.map(([key, value]) => (
            <React.Fragment key={key}>
              <dt>{encoding === 'Base64' ? replyText(key, encoding).text.slice(1, -1) : key}</dt>
              <dd>
                <ReplyView reply={value} depth={depth + 1} encoding={encoding} />
              </dd>
            </React.Fragment>
          ))}
        </dl>
      );
    }
  }
}
