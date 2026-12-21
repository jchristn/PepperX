/**
 * The tab strip of a section page: related pages under one sidebar entry, one tab each.
 *
 * Every tab is a link to its own URL, so the browser's back button and bookmarks work and the active tab follows
 * the route (a detail page under a tab, such as `/data/containers/x`, keeps its tab active). A section with a single
 * tab left shows no strip: the page's own header names it. On a narrow screen the strip scrolls sideways and the
 * active tab is scrolled into view.
 *
 * `tabs` is `[{ key, to, label, end }]`, already filtered to the tabs the caller may open; `end` makes a tab active on
 * its own URL only, not on the pages under it. `className` adds a class to the strip (`is-sub` for a page's own tabs).
 */

import React, { useEffect, useRef } from 'react';
import { NavLink, useLocation } from 'react-router-dom';

export default function SectionTabs({ label, tabs, className = '' }) {
  const listRef = useRef(null);
  const location = useLocation();

  useEffect(() => {
    const active = listRef.current?.querySelector('.section-tab.is-active');
    active?.scrollIntoView?.({ block: 'nearest', inline: 'nearest' });
  }, [location.pathname]);

  if (tabs.length < 2) return null;
  return (
    <nav className={`section-tabs${className ? ` ${className}` : ''}`} aria-label={label}>
      <div className="section-tabs-list" ref={listRef}>
        {tabs.map((tab) => (
          <NavLink key={tab.key} to={tab.to} end={Boolean(tab.end)} className={({ isActive }) => `section-tab${isActive ? ' is-active' : ''}`} data-tab={tab.key}>
            {tab.label}
          </NavLink>
        ))}
      </div>
    </nav>
  );
}
