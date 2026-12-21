/**
 * A container by name: type it, or choose from what the server finds for the letters typed so far. A name that is not
 * in the list is accepted too, because the list is cut off and leaves out deleted containers.
 */

import React, { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';

/** Names the list holds at most. */
export const CONTAINER_CHOICES = 50;
const SEARCH_DELAY_MS = 250;

/**
 * `onChange(name)` follows the typing. `onCommit(name)` is for a filter, which should not ask the server for every
 * letter: it comes with Enter, on leaving the field, on choosing from the list, and on emptying the field.
 */
export default function ContainerNameInput({ id, value, onChange, onCommit = null, ...rest }) {
  const { t } = useTranslation();
  const { client } = useApp();
  const [choices, setChoices] = useState({ names: [], total: 0 });
  const listId = `${id}-options`;
  const moreId = `${id}-more`;
  const typed = value.trim();

  useEffect(() => {
    if (!client) return undefined;
    let isCurrent = true;
    const timer = window.setTimeout(() => {
      client
        .enumerateContainers({ prefix: typed || undefined, pageSize: CONTAINER_CHOICES, ordering: 'KeyAscending' })
        .then((page) => {
          if (isCurrent) setChoices({ names: page.items.map((item) => item.Name), total: page.totalCount });
        })
        .catch(() => {
          if (isCurrent) setChoices({ names: [], total: 0 });
        });
    }, typed ? SEARCH_DELAY_MS : 0);
    return () => {
      isCurrent = false;
      window.clearTimeout(timer);
    };
  }, [client, typed]);

  const change = (next) => {
    onChange(next);
    if (onCommit && (next === '' || choices.names.includes(next))) onCommit(next);
  };

  const isCut = choices.total > choices.names.length && choices.names.length > 0;

  return (
    <>
      <input
        {...rest}
        id={id}
        type="text"
        list={listId}
        spellCheck={false}
        autoComplete="off"
        value={value}
        aria-describedby={[rest['aria-describedby'], isCut ? moreId : null].filter(Boolean).join(' ') || undefined}
        onChange={(event) => change(event.target.value)}
        onBlur={onCommit ? () => onCommit(typed) : undefined}
        onKeyDown={
          onCommit
            ? (event) => {
                if (event.key === 'Enter') onCommit(typed);
              }
            : undefined
        }
      />
      <datalist id={listId}>
        {choices.names.map((name) => (
          <option key={name} value={name} />
        ))}
      </datalist>
      {isCut ? (
        <span id={moreId} className="field-hint">
          {t('snapshots.containerMore', { count: choices.names.length, total: choices.total })}
        </span>
      ) : null}
    </>
  );
}
