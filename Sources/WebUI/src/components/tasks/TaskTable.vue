<template>
  <v-table class="task-table" density="compact" :aria-busy="initialLoading" :aria-label="initialLoading ? t('taskHistory.loading') : undefined">
    <thead>
    <tr>
      <th>{{ t('taskHistory.status') }}</th>
      <th>{{ t('taskHistory.task') }}</th>
      <th>{{ t('taskHistory.creator') }}</th>
      <th>{{ t('taskHistory.stagesLabel') }}</th>
      <th v-if="!readOnly" class="task-actions-heading">{{ t('taskHistory.actions') }}</th>
    </tr>
    </thead>
    <tbody v-if="initialLoading" aria-hidden="true">
      <tr v-for="row in 4" :key="row">
        <td class="task-status"><SkeletonBlock width="4em" height="24px" rounded="12px"/><div class="task-time"><SkeletonBlock width="7em"/></div></td>
        <td class="task-description"><SkeletonBlock width="76%"/><div class="task-badges"><SkeletonBlock width="6em" height="20px" rounded="10px"/></div></td>
        <td class="task-creator"><div class="task-person"><SkeletonBlock width="26px" height="26px" rounded="50%"/><SkeletonBlock width="4em"/></div></td>
        <td class="task-stage-cell"><SkeletonBlock width="65%" height="6px"/></td>
        <td v-if="!readOnly" class="task-actions"><div class="action-buttons"><SkeletonBlock width="32px" height="32px" rounded="50%"/></div></td>
      </tr>
    </tbody>
    <tbody v-else>
    <tr v-for="task in items" :key="taskKey(task)" :data-job-id="task.id" :data-job-kind="task.kind">
      <td class="task-status">
        <v-chip v-if="task.recordingUploadAbandonmentState" size="small"
                :color="task.recordingUploadAbandonmentState === 'Pending' ? 'warning' : 'secondary'"
                :prepend-icon="task.recordingUploadAbandonmentState === 'Pending' ? 'mdi-timer-outline' : undefined">
          {{ t(`taskHistory.recordingUploadAbandonment.${task.recordingUploadAbandonmentState}`) }}
        </v-chip>
        <StatusChip context="task" v-else :status="task.state"/>
        <div class="task-time mono" :title="t('taskHistory.duration')">{{ duration(task) }}</div>
        <time class="task-time" :datetime="task.createdAtUtc">{{ formatDate(task.createdAtUtc) }}</time>
      </td>
      <td class="task-description">
        <a v-if="task.canViewResults && task.sessionId && !isCollectionTask(task)" class="task-title"
           :title="rowTitle(task)" :href="recordingUrl(task)" target="_blank"
           rel="noopener noreferrer">{{ rowTitle(task) }}</a>
        <strong v-else class="task-title" :title="rowTitle(task)">{{ rowTitle(task) }}</strong>
        <MedalSessionLink v-if="task.audienceMedalKind === 'Session' && task.sessionId" :session-id="task.sessionId" :session-title="task.title"/>
        <div class="task-badges">
          <v-chip size="x-small">{{ taskTypeLabel(task.type) }}</v-chip>
          <v-chip size="x-small" variant="outlined">{{ t(`taskHistory.origins.${task.origin}`) }}</v-chip>
          <v-chip v-if="task.profileName" size="x-small">{{ task.profileName }}</v-chip>
          <v-chip v-if="task.mode" size="x-small">{{ t(`taskHistory.modes.${task.mode}`) }}</v-chip>
          <v-chip v-if="task.workerId" size="x-small" :color="task.workerOnline === false ? 'warning' : undefined"
                  :title="task.workerOnline === false ? t('taskHistory.workerOffline') : undefined">{{ task.workerId ===
            'local' ? t('taskHistory.localWorker') : task.workerName || task.workerId }}<v-icon v-if="task.workerOnline === false" icon="mdi-lan-disconnect" size="12" class="ml-1"/>
          </v-chip>
          <v-chip v-else-if="isCollectionTask(task) && ['Preparing', 'Queued', 'Running', 'Paused'].includes(task.state)"
                  size="x-small">{{ t('taskHistory.unassignedWorker') }}</v-chip>
        </div>
      </td>
      <td class="task-creator">
        <UserIdentityLink v-if="task.origin === 'User'" :user-id="task.initiatorProfileId"
                          :name="task.initiatorName || t('taskHistory.unknownCreator')"
                          :avatar-url="task.initiatorAvatarUrl" :size="26"/>
        <div v-else class="task-person muted">
          <v-icon :icon="task.origin === 'Automatic' ? 'mdi-robot-outline' : 'mdi-history'" size="22"/>
          <span>{{ t(task.origin === 'Automatic' ? 'taskHistory.systemCreator' : 'taskHistory.legacyCreator') }}</span>
        </div>
      </td>
      <td class="task-stage-cell">
        <TaskStages :stages="task.stages" :task-type="task.type" @select="emit('stage', task, $event)"/>
      </td>
      <td v-if="!readOnly" class="task-actions">
        <div class="action-buttons">
          <v-tooltip v-for="action in actions(task)" :key="action.key" :text="action.label">
            <template #activator="{ props: tooltipProps }">
              <v-btn v-bind="tooltipProps" class="job-action-button" :icon="action.icon" :href="action.href"
                     :target="action.external ? '_blank' : undefined"
                     :rel="action.external ? 'noopener noreferrer' : undefined" :color="action.color" variant="text"
                     size="small" :aria-label="action.label"
                     :disabled="!action.href && (!!actionKey || (action.key === 'cancel' && task.cancelRequested))"
                     :loading="actionKey === `${taskKey(task)}:${action.key}`" @click="activate(task, action.key)"/>
            </template>
          </v-tooltip>
        </div>
      </td>
    </tr>
    </tbody>
  </v-table>
</template>

<script setup lang="ts">
import {useI18n} from 'vue-i18n'
import {MediaAPI} from '@/apis/MediaAPI'
import {useAuthStore} from '@/stores/auth'
import type {TaskSummary} from '@/models/taskHistory'
import {taskKey, taskTitle, taskTypeLabel} from '@/utilities/taskHistory'
import {formatDate, formatDuration} from '@/utilities/format'
import StatusChip from '@/components/common/StatusChip.vue'
import SkeletonBlock from '@/components/common/SkeletonBlock.vue'
import UserIdentityLink from '@/components/common/UserIdentityLink.vue'
import TaskStages from './TaskStages.vue'
import MedalSessionLink from '@/components/operationsAnalytics/MedalSessionLink.vue'

const props = defineProps<{ items: TaskSummary[]; actionKey?: string; administration: boolean; initialLoading?: boolean; readOnly?: boolean }>()
const rowTitle = (task: TaskSummary): string => props.readOnly && task.title ? task.title : taskTitle(task)
const isCollectionTask = (task: TaskSummary): boolean => task.kind === 'audienceMedal' || task.kind === 'platformCollection'
const emit = defineEmits<{
  stage: [task: TaskSummary, id: string];
  action: [task: TaskSummary, action: 'cancel' | 'retry'];
  delete: [task: TaskSummary];
  interrupt: [task: TaskSummary];
  'abandon-upload': [task: TaskSummary]
}>()
const {t} = useI18n()
const auth = useAuthStore()

interface TaskAction {
  key: string;
  label: string;
  icon: string;
  color?: string;
  href?: string;
  external?: boolean
}

const recordingUrl = (task: TaskSummary) => `/sessions/${encodeURIComponent(task.sessionId)}`

function actions(task: TaskSummary): TaskAction[] {
  const result: TaskAction[] = []
  if (task.type === 'BuildReport' && task.canViewResults && auth.canViewOperationsAnalytics) {
    result.push({
      key: 'results', label: t('taskHistory.viewAnalysis'), icon: 'mdi-chart-box-outline', external: true,
      href: '/operations-analytics?' + new URLSearchParams({report: task.id}).toString()
    })
  } else if (task.type === 'LiveMarkers' && task.canViewResults && auth.canViewRecordings) {
    result.push({
      key: 'results', label: t('taskHistory.viewMarkers'), icon: 'mdi-format-list-bulleted', external: true,
      href: `${recordingUrl(task)}?panel=markers${task.liveMarkerFileId ? `&liveMarkerFileId=${encodeURIComponent(task.liveMarkerFileId)}` : ''}`
    })
  }
  const retired = task.kind === 'ai' && task.type !== 'LiveMarkers'
  if (task.canCancel && !retired) {
    result.push({
      key: 'cancel',
      label: t(task.cancelRequested ? 'taskHistory.cancelling' : 'taskHistory.cancel'),
      icon: 'mdi-close'
    })
  }
  if (task.canRetry && !retired) {
    result.push({key: 'retry', label: t('taskHistory.retry'), icon: 'mdi-refresh', color: 'primary'})
  }
  if (props.administration && auth.isAdmin && task.kind === 'audienceMedal') {
    if (task.canResume) {
      result.push({key: 'resume', label: t('audienceMedals.resume'), icon: 'mdi-play', color: 'primary'})
    } else if (!task.stages.length) {
      result.push({key: 'details', label: t('audienceMedals.taskDetails'), icon: 'mdi-information-outline'})
    }
  }
  if (task.type === 'Merge' && task.state === 'Completed' && auth.canDownloadRecordings) {
    for (let index = 0; index < task.outputCount; index++) {
      result.push({
        key: `download-${index}`,
        label: task.outputCount > 1 ? t('taskHistory.downloadNumbered', {number: index + 1}) : t('taskHistory.download'),
        icon: 'mdi-download',
        href: MediaAPI.downloadJobOutput(task.id, index)
      })
    }
  }
  if (task.canInterruptRecording) {
    result.push({
      key: 'interrupt',
      label: t('taskHistory.interruptRecording'),
      icon: 'mdi-stop-circle-outline',
      color: 'warning'
    })
  }
  if (props.administration && auth.isAdmin && task.kind === 'recording' && task.canAbandonRecordingUpload
    && !task.recordingUploadAbandonmentState) {
    result.push({key: 'abandon-upload', label: t('taskHistory.abandonRecordingUpload'), icon: 'mdi-cloud-off-outline', color: 'error'})
  }
  if (task.canDelete) {
    result.push({key: 'delete', label: t('taskHistory.delete'), icon: 'mdi-delete-outline', color: 'error'})
  }
  return result
}

function activate(task: TaskSummary, action: string): void {
  if (action === 'cancel' || action === 'retry') {
    emit('action', task, action)
  } else if (action === 'resume') {
    emit('stage', task, 'CollectingMedals')
  } else if (action === 'details') {
    emit('stage', task, '')
  } else if (action === 'delete') {
    emit('delete', task)
  } else if (action === 'interrupt') {
    emit('interrupt', task)
  } else if (action === 'abandon-upload') {
    emit('abandon-upload', task)
  }
}

function duration(task: TaskSummary): string {
  const start = Date.parse(task.createdAtUtc)
  const finish = task.finishedAtUtc ? Date.parse(task.finishedAtUtc) : Date.now()
  return Number.isFinite(start) && Number.isFinite(finish) ? formatDuration(Math.max(0, finish - start), true) : '—'
}
</script>

<style scoped>
.task-table :deep(table) {
  width: 100%;
  table-layout: fixed;
}

.task-table {
  container: task-table / inline-size;
}

.task-table :deep(th:first-child) {
  width: 170px;
}

.task-table :deep(th:nth-child(2)) {
  width: 32%;
}

.task-table :deep(th:nth-child(3)) {
  width: 150px;
}

.task-table :deep(td) {
  padding: 12px 16px !important;
  vertical-align: middle;
}

.task-title {
  display: block;
  font-weight: 600;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

a.task-title:hover {
  color: rgb(var(--v-theme-primary));
}

.task-badges {
  display: flex;
  flex-wrap: wrap;
  gap: 4px;
  margin-top: 6px;
}

.task-time {
  display: block;
  font-size: .7rem;
  color: rgba(var(--v-theme-on-surface), .56);
  margin-top: 5px;
  white-space: nowrap;
}

.task-person {
  display: flex;
  align-items: center;
  gap: 7px;
  font-size: .8rem;
  min-width: 0;
}

.task-person span {
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.task-actions .action-buttons {
  justify-content: flex-end;
  flex-wrap: wrap;
}

.task-actions-heading {
  width: 120px;
  text-align: right !important;
}

@container task-table (max-width: 960px) {
  .task-table :deep(thead) {
    display: none;
  }

  .task-table :deep(table), .task-table :deep(tbody) {
    display: block;
  }

  .task-table :deep(tr) {
    display: grid;
    grid-template-columns: minmax(0, 1fr) auto;
    padding: 12px 16px;
    gap: 10px 12px;
    border-bottom: 1px solid rgba(var(--v-theme-on-surface), .08);
  }

  .task-table :deep(td) {
    display: block;
    padding: 0 !important;
    border: 0 !important;
    min-width: 0;
    height: auto !important;
  }

  .task-description {
    grid-column: 1 / -1;
    grid-row: 1;
  }

  .task-status {
    grid-column: 1;
    grid-row: 2;
  }

  .task-creator {
    grid-column: 2;
    grid-row: 2;
    align-self: start;
    max-width: 150px;
  }

  .task-stage-cell {
    grid-column: 1;
    grid-row: 3;
    align-self: center;
  }

  .task-stage-cell:last-child {
    grid-column: 1 / -1;
  }

  .task-actions {
    grid-column: 2;
    grid-row: 3;
  }
}

@container task-table (max-width: 600px) {
  .task-table :deep(tr) {
    grid-template-columns: minmax(0, 1fr);
  }

  .task-creator {
    grid-column: 1;
    grid-row: 3;
  }

  .task-stage-cell {
    grid-column: 1;
    grid-row: 4;
  }

  .task-actions {
    grid-column: 1;
    grid-row: 5;
  }
}
</style>
