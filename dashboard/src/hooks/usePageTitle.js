/**
 * Keeps `document.title` in step with the route and the language ("PepperX | Home"). See `utils/pageTitle.js`.
 */

import { useEffect } from 'react';
import { useLocation } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { formatPageTitle, pageLabel } from '@utils/pageTitle.js';

export default function usePageTitle() {
  const { t } = useTranslation();
  const { pathname } = useLocation();
  useEffect(() => {
    document.title = formatPageTitle(pageLabel(t, pathname));
  }, [pathname, t]);
}
