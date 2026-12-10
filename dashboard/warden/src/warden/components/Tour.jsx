/**
 * The replayable tour (W16.10): a short walk through the shell (the server, the tenant switcher, each sidebar group
 * the caller can see, the tabs inside a sidebar entry, and the setup wizard). Each step outlines its target, marked with `data-tour`, and a card at the
 * bottom of the screen carries the text and the controls. Nothing starts on its own: Home, the setup page, and the
 * sidebar link start it, so it can be replayed at any time. Escape ends it.
 */

import React, { createContext, useCallback, useContext, useEffect, useMemo, useState } from 'react';
import { createPortal } from 'react-dom';
import { useTranslation } from 'react-i18next';

import { useAuth } from '../auth/AuthContext.jsx';
import { visibleGroups } from '../navigation.js';

const TourContext = createContext({ start: () => {}, active: false });

/** @returns {{start: () => void, active: boolean}} */
export function useTour() {
  return useContext(TourContext);
}

const TARGET_CLASS = 'warden-tour-target';

/**
 * The steps for this caller: the shell, then each sidebar group they can see (a group is shown when one of its
 * entries is: a page they may open, or a section with a tab left), then the tab strip of a section page.
 */
export function tourSteps(allows) {
  const groups = visibleGroups(allows).map((group) => ({
    id: `group-${group.id}`,
    target: `[data-tour="group-${group.id}"]`,
    titleKey: `warden.nav.group.${group.id}`,
    bodyKey: `warden.tour.groups.${group.id}`,
  }));
  return [
    { id: 'welcome', target: null, titleKey: 'warden.tour.welcomeTitle', bodyKey: 'warden.tour.welcome' },
    { id: 'server', target: '[data-tour="server"]', titleKey: 'warden.tour.serverTitle', bodyKey: 'warden.tour.server' },
    { id: 'tenant', target: '[data-tour="tenant"]', titleKey: 'warden.tour.tenantTitle', bodyKey: 'warden.tour.tenant' },
    ...groups,
    { id: 'tabs', target: null, titleKey: 'warden.tour.tabsTitle', bodyKey: 'warden.tour.tabs' },
    { id: 'finish', target: null, titleKey: 'warden.tour.finishTitle', bodyKey: allows('tenantAdmin') ? 'warden.tour.finishSetup' : 'warden.tour.finish' },
  ];
}

function TourCard({ steps, index, onIndex, onEnd }) {
  const { t } = useTranslation();
  const step = steps[index];
  const last = index === steps.length - 1;

  useEffect(() => {
    const element = step.target ? document.querySelector(step.target) : null;
    if (!element) return undefined;
    element.classList.add(TARGET_CLASS);
    element.scrollIntoView?.({ block: 'nearest' });
    return () => element.classList.remove(TARGET_CLASS);
  }, [step]);

  useEffect(() => {
    const onKey = (event) => {
      if (event.key === 'Escape') onEnd();
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [onEnd]);

  return createPortal(
    <section className="warden-tour" role="dialog" aria-modal="false" aria-labelledby="warden-tour-title" aria-describedby="warden-tour-body">
      <p className="warden-tour-progress">{t('warden.tour.progress', { step: index + 1, total: steps.length })}</p>
      <h2 className="warden-tour-title" id="warden-tour-title">
        {t(step.titleKey)}
      </h2>
      <p id="warden-tour-body">{t(step.bodyKey)}</p>
      <div className="row warden-tour-actions">
        <button type="button" className="button-secondary" onClick={onEnd}>
          {t('warden.tour.end')}
        </button>
        <span className="warden-tour-spacer" />
        {index > 0 ? (
          <button type="button" className="button-secondary" onClick={() => onIndex(index - 1)}>
            {t('warden.tour.back')}
          </button>
        ) : null}
        <button type="button" className="button-primary" onClick={() => (last ? onEnd() : onIndex(index + 1))} autoFocus>
          {last ? t('warden.tour.done') : t('warden.tour.next')}
        </button>
      </div>
    </section>,
    document.body,
  );
}

export function TourProvider({ children }) {
  const { allows } = useAuth();
  const [index, setIndex] = useState(null);
  const steps = useMemo(() => tourSteps(allows), [allows]);

  const start = useCallback(() => setIndex(0), []);
  const end = useCallback(() => setIndex(null), []);
  const value = useMemo(() => ({ start, active: index !== null }), [start, index]);

  return (
    <TourContext.Provider value={value}>
      {children}
      {index !== null && steps[index] ? <TourCard steps={steps} index={index} onIndex={setIndex} onEnd={end} /> : null}
    </TourContext.Provider>
  );
}
