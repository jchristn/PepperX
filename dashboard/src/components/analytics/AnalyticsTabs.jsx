/**
 * The WAI-ARIA tabs pattern, as Armada's `shared/Tabs.tsx` implements it: `role="tablist"` with an
 * `aria-label`, each `role="tab"` with `aria-selected` and `aria-controls`, a roving `tabIndex`,
 * Left/Right/Home/End (automatic activation), and one `role="tabpanel"` with `aria-labelledby`.
 *
 * The toolbar sits between the tab list and the panel (`between`), so the range control is outside
 * every chart and above the tab content. Only the active panel mounts.
 */

import React, { useEffect, useRef } from 'react';

export default function AnalyticsTabs({ tabs, activeKey, onSelect, label, between = null, children }) {
  const refs = useRef({});

  // On a narrow screen the tab list scrolls sideways; keep the selected tab in view, without moving
  // the page vertically.
  useEffect(() => {
    const tab = refs.current[activeKey];
    const list = tab?.parentElement;
    if (!tab || !list || list.scrollWidth <= list.clientWidth) return;
    const left = tab.offsetLeft - list.offsetLeft;
    if (left < list.scrollLeft || left + tab.offsetWidth > list.scrollLeft + list.clientWidth) {
      list.scrollLeft = Math.max(0, left - 16);
    }
  }, [activeKey]);

  const onKeyDown = (event) => {
    const index = tabs.findIndex((tab) => tab.key === activeKey);
    let next = -1;
    if (event.key === 'ArrowRight') next = (index + 1) % tabs.length;
    else if (event.key === 'ArrowLeft') next = (index - 1 + tabs.length) % tabs.length;
    else if (event.key === 'Home') next = 0;
    else if (event.key === 'End') next = tabs.length - 1;
    if (next < 0) return;
    event.preventDefault();
    const key = tabs[next].key;
    onSelect(key);
    refs.current[key]?.focus();
  };

  return (
    <div className="analytics-tabs">
      <div className="tabs analytics-tablist" role="tablist" aria-label={label} onKeyDown={onKeyDown}>
        {tabs.map((tab) => {
          const selected = tab.key === activeKey;
          return (
            <button
              key={tab.key}
              ref={(element) => {
                refs.current[tab.key] = element;
              }}
              type="button"
              role="tab"
              id={`analytics-tab-${tab.key}`}
              aria-selected={selected}
              aria-controls={`analytics-panel-${tab.key}`}
              tabIndex={selected ? 0 : -1}
              className={`tab${selected ? ' is-active' : ''}`}
              onClick={() => onSelect(tab.key)}
            >
              {tab.label}
            </button>
          );
        })}
      </div>
      {between}
      <div
        role="tabpanel"
        id={`analytics-panel-${activeKey}`}
        aria-labelledby={`analytics-tab-${activeKey}`}
        className="analytics-panel"
        tabIndex={0}
      >
        {children}
      </div>
    </div>
  );
}
