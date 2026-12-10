/**
 * A user picker for form fields that take a user ID (UT-10): type a name or email to search the tenant's users and
 * pick one, or paste a user ID. The field's value is always the text in the box, so a picked user puts its ID there
 * and the form sends what the API expects. When the user list cannot be read (no tenant, or the caller may not list
 * users), the box still takes a pasted ID and says so.
 */

import React, { useContext, useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';

import AuthContext from '../auth/AuthContext.jsx';
import { personName } from '../format.js';

/** How many matches the list shows. */
export const USER_PICKER_LIMIT = 8;

const SEARCH_DELAY_MS = 200;

/** Whether text is a user ID rather than a search. */
export const looksLikeUserId = (text) => /^usr_\S+$/.test(String(text || '').trim());

/** A user as one line: name and email. */
export function userLabel(user) {
  const name = personName(user);
  return user?.email && name !== user.email ? `${name} <${user.email}>` : name;
}

export default function UserPicker({ id, value, onChange, disabled = false, className }) {
  const { t } = useTranslation();
  const auth = useContext(AuthContext);
  const api = auth?.api;
  const tenantId = auth?.tenantId;
  const text = String(value ?? '');
  const query = text.trim();
  const [matches, setMatches] = useState([]);
  const [known, setKnown] = useState({});
  const [unavailable, setUnavailable] = useState(false);
  const [open, setOpen] = useState(false);
  const [active, setActive] = useState(-1);

  // Search as the text changes; a pasted ID is looked up instead, so the box can say whose it is.
  useEffect(() => {
    if (!api || !tenantId) {
      setUnavailable(true);
      return undefined;
    }
    let cancelled = false;
    const timer = window.setTimeout(async () => {
      try {
        const users = api.collection('users', tenantId);
        if (looksLikeUserId(query)) {
          const user = await users.read(query).catch(() => null);
          if (cancelled) return;
          if (user?.id) setKnown((previous) => ({ ...previous, [user.id]: user }));
          setMatches(user?.id ? [user] : []);
        } else {
          const page = await users.list({ page: 1, pageSize: USER_PICKER_LIMIT, search: query || undefined });
          if (cancelled) return;
          setMatches(page.items);
          setKnown((previous) => ({ ...previous, ...Object.fromEntries(page.items.map((user) => [user.id, user])) }));
        }
        setUnavailable(false);
      } catch {
        if (cancelled) return;
        setMatches([]);
        setUnavailable(true);
      }
    }, SEARCH_DELAY_MS);
    return () => {
      cancelled = true;
      window.clearTimeout(timer);
    };
  }, [api, tenantId, query]);

  const pick = (user) => {
    setKnown((previous) => ({ ...previous, [user.id]: user }));
    onChange(user.id);
    setOpen(false);
    setActive(-1);
  };

  const selected = known[query] || null;
  const listId = `${id}-users`;
  const showList = open && !disabled && !unavailable && !(selected && selected.id === query);

  const onKeyDown = (event) => {
    if (!showList || !matches.length) {
      if (event.key === 'ArrowDown') setOpen(true);
      return;
    }
    if (event.key === 'ArrowDown') {
      event.preventDefault();
      setActive((index) => (index + 1) % matches.length);
    } else if (event.key === 'ArrowUp') {
      event.preventDefault();
      setActive((index) => (index <= 0 ? matches.length - 1 : index - 1));
    } else if (event.key === 'Enter' && active >= 0) {
      event.preventDefault();
      pick(matches[active]);
    } else if (event.key === 'Escape') {
      event.stopPropagation();
      setOpen(false);
    }
  };

  return (
    <div className="warden-user-picker">
      <input
        id={id}
        type="text"
        role="combobox"
        aria-autocomplete="list"
        aria-expanded={showList}
        aria-controls={listId}
        aria-activedescendant={showList && active >= 0 ? `${listId}-${active}` : undefined}
        value={text}
        disabled={disabled}
        autoComplete="off"
        spellCheck={false}
        placeholder={t('warden.userPicker.search')}
        className={className}
        onChange={(event) => {
          onChange(event.target.value);
          setOpen(true);
          setActive(-1);
        }}
        onFocus={() => setOpen(true)}
        onBlur={() => setOpen(false)}
        onKeyDown={onKeyDown}
      />
      {showList ? (
        <ul id={listId} role="listbox" aria-label={t('warden.userPicker.results')} className="warden-user-picker-list">
          {matches.length ? (
            matches.map((user, index) => (
              <li
                key={user.id}
                id={`${listId}-${index}`}
                role="option"
                aria-selected={index === active}
                className={index === active ? 'is-active' : undefined}
                // mousedown, not click: the input's blur would close the list before a click lands.
                onMouseDown={(event) => {
                  event.preventDefault();
                  pick(user);
                }}
              >
                <span>{userLabel(user)}</span>
                <span className="mono muted text-sm">{user.id}</span>
              </li>
            ))
          ) : (
            <li className="muted" role="presentation">
              {t('warden.userPicker.noMatches')}
            </li>
          )}
        </ul>
      ) : null}
      {selected ? <p className="field-hint">{t('warden.userPicker.selected', { name: userLabel(selected) })}</p> : null}
      {unavailable ? <p className="field-hint">{t('warden.userPicker.unavailable')}</p> : null}
    </div>
  );
}
