import {download, post, query, remove, request} from './APIBase'
import type {SessionTrashResult} from '@/models/sessionLibrary'
import {getServerUrl} from './ServerURL'
import type {EventKind, EventPage} from '@/models/media'
import type {ArchiveStreamer, LiveArchiveFilters, LiveArchiveSession} from '@/models/liveArchive'
import type {ArchiveOverview, ArchiveOverviewDays} from '@/models/archiveOverview'
import type {SessionTimeline} from '@/models/sessionTimeline'

function sessionPath(id: string): string
{
  return `live-archives/${encodeURIComponent(id)}`
}

export const LiveArchiveAPI = {
  overview: (id: string, days: ArchiveOverviewDays, timeZone: string, signal?: AbortSignal) =>
    request<ArchiveOverview>(`archives/streamers/${encodeURIComponent(id)}/overview${query({days, timeZone})}`, {signal}),
  streamers: (signal?: AbortSignal) => request<ArchiveStreamer[]>('live-archives/streamers', {signal}),
  sessions: (filters: LiveArchiveFilters, signal?: AbortSignal) =>
    request<LiveArchiveSession[]>(`live-archives${query({...filters})}`, {signal}),
  session: (id: string, signal?: AbortSignal) => request<LiveArchiveSession>(sessionPath(id), {signal}),
  cover: (id: string) => getServerUrl(`/api/${sessionPath(id)}/cover`),
  events: (id: string, options: {fromMs: number; toMs?: number; kind?: EventKind; cursor?: number; limit: number}, signal?: AbortSignal) =>
    request<EventPage>(`${sessionPath(id)}/events${query(options)}`, {signal}),
  timeline: (id: string, bucketCount: number, signal?: AbortSignal) =>
    request<SessionTimeline>(`${sessionPath(id)}/timeline${query({bucketCount})}`, {signal}),
  download: (id: string, signal?: AbortSignal) => download(`${sessionPath(id)}/events/download`, 'danmu.txt', {signal}),
  trashSessions: (sessionIds: string[]) => post<SessionTrashResult[]>('live-archives/trash', {sessionIds}),
  trash: (id: string) => remove(`${sessionPath(id)}`),
}
