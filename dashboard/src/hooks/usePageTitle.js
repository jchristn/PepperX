/**
 * Keeps `document.title` in step with the route and the language ("PepperX | Home"). See `utils/pageTitle.js`.
 */

import { useEffect } from 'react';
import { useLocation } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { formatPageTitle, pageLabelKey } from '@utils/pageTitle.js';

export default function usePageTitle() {
  const { t } = useTranslation();
  const { pathname } = useLocation();
  useEffect(() => {
    const key = pageLabelKey(pathname);
    document.title = formatPageTitle(key ? t(key) : null);
  }, [pathname, t]);
}
