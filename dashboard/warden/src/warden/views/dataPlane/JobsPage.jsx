/**
 * Jobs (FP3.10), for system administrators: the copied PepperX view through the admin routes that Warden forwards to
 * it unchanged. The jobs, schedules, and loops are the controllers' own and serve every tenant, which the note says.
 */

import React from 'react';
import { useTranslation } from 'react-i18next';

import JobsView from '@views/JobsView.jsx';
import { nodePage } from '../../components/DataPlane.jsx';
import NodeScopeNote from '../../components/NodeScopeNote.jsx';

function WardenJobsView() {
  const { t } = useTranslation();
  return (
    <div className="page">
      <NodeScopeNote>{t('warden.nodePages.jobsNote')}</NodeScopeNote>
      <JobsView />
    </div>
  );
}

const JobsPage = nodePage(WardenJobsView);
export default JobsPage;
