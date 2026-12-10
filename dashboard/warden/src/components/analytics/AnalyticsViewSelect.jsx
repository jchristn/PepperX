/**
 * The Analytics view selector: a native, labelled `<select>` with the eleven views in four
 * `<optgroup>`s (owner decision, replacing a row of tabs that scrolled sideways). A native select gets
 * keyboard, screen reader, and touch behavior from the platform; changing it navigates to
 * `/analytics/<view>` and keeps the query string, so the view stays in the route and back and forward
 * work. Focus stays on the select: the toolbar it sits in does not remount on navigation.
 * The select is named by `aria-labelledby` so its accessible name is the label alone; a label that wraps
 * a select otherwise also takes in the selected option's text.
 * The selection is also held in local state, set synchronously on change: navigation renders in a
 * transition, and until it lands React would put the old view back in the select, so native type-ahead
 * ("Lat") fired `change` again on every keystroke and pushed one history entry each. Only a different
 * view navigates.
 * `views` (Warden, PARITY.md) limits the list to the views the caller may read; groups left empty are dropped.
 */

import React, { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { ANALYTICS_VIEW_GROUPS } from '@utils/analytics.js';

export default function AnalyticsViewSelect({ value, onChange, views = null }) {
  const { t } = useTranslation();
  const [selected, setSelected] = useState(value);
  const [shown, setShown] = useState(value);
  if (value !== shown) {
    // The route changed (back, forward, a link): follow it.
    setShown(value);
    setSelected(value);
  }
  const choose = (next) => {
    if (next === selected) return;
    setSelected(next);
    onChange(next);
  };
  return (
    <label className="analytics-filter analytics-view-select" htmlFor="analytics-view">
      <span className="analytics-filter-label" id="analytics-view-label">
        {t('analytics.view.label')}
      </span>
      <select id="analytics-view" aria-labelledby="analytics-view-label" value={selected} onChange={(event) => choose(event.target.value)}>
        {ANALYTICS_VIEW_GROUPS.map((group) => ({ ...group, views: views ? group.views.filter((view) => views.includes(view)) : group.views }))
          .filter((group) => group.views.length > 0)
          .map((group) => (
          <optgroup key={group.key} label={t(`analytics.view.groups.${group.key}`)}>
            {group.views.map((view) => (
              <option key={view} value={view}>
                {t(`analytics.tabs.${view}`)}
              </option>
            ))}
          </optgroup>
        ))}
      </select>
    </label>
  );
}
