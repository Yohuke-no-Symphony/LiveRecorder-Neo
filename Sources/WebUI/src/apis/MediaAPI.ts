import { download, post, put, query, remove, request } from './APIBase'
import { getServerUrl } from './ServerURL'
import type { SessionTimeline } from '@/models/sessionTimeline'
import type { SessionBookmark } from '@/models/sessionBookmark'
import type { SessionTrashResult } from '@/models/sessionLibrary'
import type { SessionGroupConfiguration } from '@/models/sessionConfiguration'
import type { Analytics, BroadcastSession, Clip, CreateJob, EventKind, EventPage, MediaJob, PlaybackEventWindow, PlaybackWindow, RecordingCaptureMode, SessionDetail, StorageVolume, Streamer, TrashEntry, TrashPurgeResult } from '@/models/media'
import type { CollectionTarget } from '@/models/dataCollection'
import type { SessionEventSnapshot } from '@/models/sessionEventSnapshot'
import type { ServerPaths, ServerSettings } from '@/models/settings'
import type { CacheCleanupOptions, CacheCleanupResult, StorageUsageReport } from '@/models/storage'
import type { PlaybackLoadOptions } from '@/models/playbackLoadOptions'
import type { ClipShareLink, ClipShareSettings, PublicClipShareCursor, PublicClipSharePage, SharedClip } from '@/models/clipShare'
import type { ClipManagementQuery, ClipTrashResult, ManagedClipPage } from '@/models/clipManagement'

function clipSharePath(id: string): string
{
  return `clips/${encodeURIComponent(id)}/share`
}

function sharedClipPath(id: string, token: string): string
{
  return `${clipSharePath(id)}/${encodeURIComponent(token)}`
}

function trashPath(management: boolean): string
{
  return management ? 'admin/trash' : 'trash'
}

export const MediaAPI = {
  streamers: () => request<Streamer[]>('streamers'),
  createStreamer: (body: { roomId: number; accountId?: string | null; enabled?: boolean; captureMode?: RecordingCaptureMode;
    videoEnabled?: boolean; liveDataEnabled?: boolean; dataCollectionEnabled?: boolean }) => post<CollectionTarget>('streamers', body),
  updateStreamer: (id: string, body: { enabled: boolean; accountId?: string | null; quality?: number | null; recordDanmu?: boolean | null; segmentBytes?: number | null; captureMode?: RecordingCaptureMode }) => put<CollectionTarget>(`streamers/${encodeURIComponent(id)}`, body),
  deleteStreamer: (id: string) => remove(`streamers/${encodeURIComponent(id)}`),
  avatar: (id: string) => getServerUrl(`/api/streamers/${encodeURIComponent(id)}/avatar`),
  sessions: (streamerId?: string, search?: string, before?: string, take = 50) => request<BroadcastSession[]>(`sessions${query({ streamerId, search, before, take })}`),
  session: (id: string, signal?: AbortSignal) => request<SessionDetail>(`sessions/${encodeURIComponent(id)}`, {signal}),
  setSessionPermanent: (id: string, isPermanent: boolean) => put<BroadcastSession>(`sessions/${encodeURIComponent(id)}/retention`, { isPermanent }),
  deleteSession: (id: string) => remove(`sessions/${encodeURIComponent(id)}`),
  deleteSegment: (id: string, segmentId: string) => remove(`sessions/${encodeURIComponent(id)}/segments/${encodeURIComponent(segmentId)}`),
  trashSessions: (sessionIds: string[]) => post<SessionTrashResult[]>('sessions/trash', { sessionIds }),
  groupSessions: (id: string, sessionIds: string[], title?: string, configuration?: SessionGroupConfiguration) => post<BroadcastSession>(`sessions/${encodeURIComponent(id)}/group`, { sessionIds, title, configuration }),
  splitSession: (id: string, beforeSegmentId: string) => post<{ sessions: BroadcastSession[] }>(`sessions/${encodeURIComponent(id)}/split`, { beforeSegmentId }),
  cover: (id: string) => getServerUrl(`/api/sessions/${encodeURIComponent(id)}/cover`),
  downloadSegment: (id: string, segmentId: string) => getServerUrl(`/api/sessions/${encodeURIComponent(id)}/segments/${encodeURIComponent(segmentId)}/download`),
  downloadSessionEvents: (id: string, translationsOnly: boolean, signal?: AbortSignal) => download(
    `sessions/${encodeURIComponent(id)}/events/download${query({ translationsOnly: translationsOnly || undefined })}`,
    translationsOnly ? 'translations.txt' : 'danmu.txt', { signal },
  ),
  playback: (id: string, offsetMs: number, options: PlaybackLoadOptions = {}) => request<PlaybackWindow | undefined>(`sessions/${encodeURIComponent(id)}/playback`, { method: 'POST', body: JSON.stringify({ offsetMs, prefetch: options.prefetch, qualityId: options.qualityId }), signal: options.signal }),
  bookmarks: (id: string, signal?: AbortSignal) => request<SessionBookmark[]>(`sessions/${encodeURIComponent(id)}/bookmarks`, { signal }),
  createBookmark: (id: string, body: { title: string; offsetMs: number }) => post<SessionBookmark>(`sessions/${encodeURIComponent(id)}/bookmarks`, body),
  updateBookmark: (id: string, bookmarkId: string, body: { title: string; offsetMs: number }) => put<SessionBookmark>(`sessions/${encodeURIComponent(id)}/bookmarks/${encodeURIComponent(bookmarkId)}`, body),
  deleteBookmark: (id: string, bookmarkId: string) => remove(`sessions/${encodeURIComponent(id)}/bookmarks/${encodeURIComponent(bookmarkId)}`),
  events: (id: string, options: { fromMs: number; toMs: number; kind?: EventKind; cursor?: number; limit?: number; translationsOnly?: boolean }, signal?: AbortSignal) => request<EventPage>(`sessions/${encodeURIComponent(id)}/events${query(options)}`, { signal }),
  playbackEvents: (id: string, options: { offsetMs: number; kind?: EventKind; limit: number }, signal?: AbortSignal) => request<PlaybackEventWindow>(`sessions/${encodeURIComponent(id)}/events/playback${query(options)}`, { signal }),
  eventSnapshot: (id: string, cursor?: string, signal?: AbortSignal) => request<SessionEventSnapshot>(`sessions/${encodeURIComponent(id)}/events/snapshot${query({ cursor })}`, { signal }),
  jobs: (signal?: AbortSignal) => request<MediaJob[]>('jobs', { signal }),
  createJob: (body: CreateJob) => post<MediaJob>('jobs', body),
  cancelJob: (id: string) => post<void>(`jobs/${encodeURIComponent(id)}/cancel`),
  retryJob: (id: string) => post<void>(`jobs/${encodeURIComponent(id)}/retry`),
  downloadJobOutput: (id: string, index: number) => getServerUrl(`/api/jobs/${encodeURIComponent(id)}/outputs/${index}`),
  clips: () => request<Clip[]>('clips'),
  managedClips: (options: ClipManagementQuery, signal?: AbortSignal) =>
    request<ManagedClipPage>(`admin/clips${query({ ...options })}`, { signal }),
  trashManagedClips: (clipIds: string[]) => post<ClipTrashResult[]>('admin/clips/trash', { clipIds }),
  deleteClip: (id: string) => remove(`clips/${encodeURIComponent(id)}`),
  downloadClip: (id: string) => getServerUrl(`/api/clips/${encodeURIComponent(id)}/download`),
  previewClip: (id: string) => getServerUrl(`/api/clips/${encodeURIComponent(id)}/media`),
  clipCover: (id: string) => getServerUrl(`/api/clips/${encodeURIComponent(id)}/cover`),
  clipShare: (id: string) => request<ClipShareLink>(clipSharePath(id)),
  publicClipShares: (userId: string, cursor: PublicClipShareCursor | null = null) =>
    request<PublicClipSharePage>(`users/${encodeURIComponent(userId)}/shares${query({ beforeUtc: cursor?.beforeUtc, beforeId: cursor?.beforeId })}`),
  saveClipShare: (id: string, settings: ClipShareSettings) => put<ClipShareLink>(clipSharePath(id) + '/settings', settings),
  revokeClipShare: (id: string, token: string) => remove(sharedClipPath(id, token)),
  sharedClip: (id: string, token: string) => request<SharedClip>(sharedClipPath(id, token)),
  sharedClipCover: (id: string, token: string) => getServerUrl(`/api/${sharedClipPath(id, token)}/cover`),
  unlockSharedClip: (id: string, token: string, password: string) => post<void>(sharedClipPath(id, token) + '/unlock', { password }),
  downloadSharedClip: (id: string, token: string) => getServerUrl(`/api/${sharedClipPath(id, token)}/download`),
  trash: (management = false) => request<TrashEntry[]>(trashPath(management)),
  restoreTrash: (id: string, management = false) => post<void>(`${trashPath(management)}/${encodeURIComponent(id)}/restore`),
  purgeTrash: (id: string, management = false) => remove(`${trashPath(management)}/${encodeURIComponent(id)}`),
  purgeTrashEntries: (entryIds: string[], management = false) => post<TrashPurgeResult[]>(`${trashPath(management)}/purge`, { entryIds }),
  storage: (refresh = false) => request<StorageVolume[]>(`storage${query({ refresh })}`),
  storageDetails: (refresh = false) => request<StorageUsageReport>(`storage/details${query({ refresh })}`),
  cleanupCache: (body: CacheCleanupOptions) => post<CacheCleanupResult>('storage/cache/cleanup', body),
  settings: () => request<ServerSettings>('settings'),
  settingsPaths: () => request<ServerPaths>('settings/paths'),
  updateSettingsPaths: (body: { dataDirectory: string; recordsDirectory: string }) => put<ServerPaths>('settings/paths', body),
  updateSettings: (body: ServerSettings) => put<ServerSettings>('settings', body),
  analytics: (id: string, range?: { fromMs: number; toMs: number }, signal?: AbortSignal) => request<Analytics>(`sessions/${encodeURIComponent(id)}/analytics${query(range ?? {})}`, { signal }),
  timeline: (id: string, bucketCount = 300, signal?: AbortSignal) => request<SessionTimeline>(`sessions/${encodeURIComponent(id)}/timeline${query({ bucketCount })}`, { signal }),
}
