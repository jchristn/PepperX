/** The question before a snapshot is deleted: its name, its container (`earlier` when another has that name now), and its time. */

import { useTranslation } from 'react-i18next';

import useFormatters from '@hooks/useFormatters.js';

export default function useDeleteQuestion() {
  const { t } = useTranslation();
  const formatters = useFormatters();
  return (snapshot, state) =>
    t(state === 'earlier' ? 'snapshots.deleteConfirmEarlier' : 'snapshots.deleteConfirm', {
      name: snapshot.Name,
      container: snapshot.ContainerName,
      time: formatters.dateTime(snapshot.AsOfUtc || snapshot.CreatedUtc),
    });
}
