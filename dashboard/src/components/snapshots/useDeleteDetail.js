/** What a delete dialog says about the space it frees: `describe(snapshots)`. The figures are recomputed only now and then. */

import { useTranslation } from 'react-i18next';

import useFormatters from '@hooks/useFormatters.js';

export default function useDeleteDetail() {
  const { t } = useTranslation();
  const formatters = useFormatters();
  return (snapshots) => {
    const known = snapshots.filter((snapshot) => Number.isFinite(snapshot?.ExclusiveBytes));
    let frees = t('snapshots.deleteFreesUnknown');
    if (known.length && snapshots.length > 1) {
      // Bytes that only the chosen snapshots share are in no single figure, so the sum is a lower bound.
      frees = t('snapshots.deleteFreesMany', { bytes: formatters.bytes(known.reduce((sum, snapshot) => sum + snapshot.ExclusiveBytes, 0)) });
    } else if (known.length) {
      const [{ ExclusiveBytes: bytes, ExclusiveBytesUtc: time }] = known;
      frees = time
        ? t('snapshots.deleteFrees', { bytes: formatters.bytes(bytes), time: formatters.dateTime(time) })
        : t('snapshots.deleteFreesNoTime', { bytes: formatters.bytes(bytes) });
    }
    return `${frees} ${t('snapshots.deleteDetail')}`;
  };
}
