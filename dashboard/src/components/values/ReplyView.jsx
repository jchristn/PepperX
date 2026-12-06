/**
 * Renders a typed command reply (the JSON the command endpoint returns) the way redis-cli prints one:
 * `(nil)`, quoted strings, numbers, booleans, numbered arrays, and maps as key and value pairs. A nested
 * error (a failed command inside a transaction) is shown as Redis's error text.
 */

import React from 'react';
import { useTranslation } from 'react-i18next';

import { replyKind } from '@utils/valueTypes.js';

export default function ReplyView({ reply, depth = 0 }) {
  const { t } = useTranslation();
  const kind = replyKind(reply);

  switch (kind) {
    case 'null':
      return <span className="reply-null">{t('console.nil')}</span>;
    case 'string':
      return <span className="reply-string">&quot;{reply}&quot;</span>;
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
              <ReplyView reply={entry} depth={depth + 1} />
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
              <dt>{key}</dt>
              <dd>
                <ReplyView reply={value} depth={depth + 1} />
              </dd>
            </React.Fragment>
          ))}
        </dl>
      );
    }
  }
}
