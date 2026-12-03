import { post, query, request } from './APIBase'
import type { AudienceMedalJob, AudienceMedalJobStatus, AudienceMedalReport, AudienceMedalSnapshot, AudienceMedalMarker, AudienceMedalChange } from '@/models/audienceMedals'

const jobsPath = 'collection/audience-medals/jobs'
const reportPath = (id: string) => 'operations-analytics/reports/' + encodeURIComponent(id) + '/medals'
const historyPath = (uid: string) => 'operations-analytics/audience/' + encodeURIComponent(uid) + '/medals'

export const AudienceMedalsAPI = {
  currentJob: (signal?: AbortSignal) => request<AudienceMedalJobStatus>(jobsPath + '/current', { signal }),
  job: (id: string, signal?: AbortSignal) => request<AudienceMedalJobStatus>(jobsPath + '/' + encodeURIComponent(id), { signal }),
  fetchAll: (accountId: string | null, workerId: string | null) => post<AudienceMedalJob>(jobsPath, { accountId, workerId }),
  resume: (id: string, accountId: string | null) => post<AudienceMedalJob>(jobsPath + '/' + encodeURIComponent(id) + '/resume', { accountId }),
  cancel: (id: string) => post<AudienceMedalJob>(jobsPath + '/' + encodeURIComponent(id) + '/cancel'),
  report: (id: string, signal?: AbortSignal) => request<AudienceMedalReport>(reportPath(id) + '?snapshot=true', { signal }),
  reportJob: (id: string, signal?: AbortSignal) => request<AudienceMedalJob | undefined>(reportPath(id) + '/sync?snapshot=true', { signal }),
  syncReport: (id: string) => post<AudienceMedalJob>(reportPath(id) + '/sync?snapshot=true'),
  timeline: (uid: string, signal?: AbortSignal) =>
    request<AudienceMedalMarker[]>(historyPath(uid) + '/timeline', { signal }),
  observation: (uid: string, id: string, signal?: AbortSignal) =>
    request<AudienceMedalSnapshot>(historyPath(uid) + '/observations/' + encodeURIComponent(id), { signal }),
  history: (uid: string, page: number, signal?: AbortSignal) => request<{
    items: AudienceMedalSnapshot[]; page: number; pageSize: number; total: number; nextPage?: number | null
  }>(historyPath(uid) + query({ page }), { signal }),
  compare: (uid: string, beforeId: string, afterId: string, signal?: AbortSignal) => request<{
    beforeId: string; afterId: string; beforeObservedAtUtc: string; afterObservedAtUtc: string; changes: AudienceMedalChange[]
  }>(historyPath(uid) + '/compare' + query({ beforeId, afterId }), { signal }),
}
