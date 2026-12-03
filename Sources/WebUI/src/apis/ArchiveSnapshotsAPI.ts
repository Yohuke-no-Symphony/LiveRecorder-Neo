import { post, query, request } from './APIBase'
import type { ArchiveAudienceQuery, ArchiveCleanupRequest, ArchiveCollectionStatus, ArchivePage, ArchiveSnapshot, ArchiveSnapshotAudience,
  ArchiveRefreshKind, ArchiveSnapshotComparison, ArchiveSnapshotKind, ArchiveSnapshotQuery, ArchiveVideoCommentPage, ArchiveVideoDirectory } from '@/models/archiveSnapshots'

const streamerPath = (id: string) => 'archives/streamers/' + encodeURIComponent(id)

export const ArchiveSnapshotsAPI = {
  cleanup: (id: string, scope: ArchiveCleanupRequest, preview: boolean) =>
    post<{count: number}>(streamerPath(id) + (preview ? '/cleanup/preview' : '/cleanup'), scope),
  collection: (id: string, signal?: AbortSignal) => request<ArchiveCollectionStatus>(streamerPath(id) + '/collection', { signal }),
  setCollection: (id: string, enabled: boolean, signal?: AbortSignal) =>
    request<ArchiveCollectionStatus>(streamerPath(id) + '/collection', { method: 'PUT', body: JSON.stringify({ enabled }), signal }),
  setAutomaticCollection: (id: string, kind: string, enabled: boolean, signal?: AbortSignal) =>
    request<ArchiveCollectionStatus>(streamerPath(id) + '/collection/automatic/' + encodeURIComponent(kind), {
      method: 'PUT', body: JSON.stringify({ enabled }), signal,
    }),
  refresh: (id: string, kind: ArchiveRefreshKind, signal?: AbortSignal) =>
    request<void>(streamerPath(id) + '/collection/refresh', { method: 'POST', body: JSON.stringify({ kind }), signal }),
  snapshots: (id: string, filters: ArchiveSnapshotQuery, signal?: AbortSignal) =>
    request<ArchivePage<ArchiveSnapshot>>(streamerPath(id) + '/snapshots' + query({ ...filters }), { signal }),
  compare: (id: string, kind: ArchiveSnapshotKind, beforeId: string, afterId: string, bvid?: string, signal?: AbortSignal) =>
    request<ArchiveSnapshotComparison>(streamerPath(id) + '/snapshots/compare' + query({ kind, beforeId, afterId, bvid }), { signal }),
  videos: (id: string, page: number, titleQuery: string, signal?: AbortSignal) =>
    request<ArchiveVideoDirectory>(streamerPath(id) + '/videos' + query({ page, query: titleQuery }), { signal }),
  video: async (id: string, bvid: string, signal?: AbortSignal) =>
    (await request<ArchiveVideoDirectory>(streamerPath(id) + '/videos' + query({ bvid }), { signal })).items[0],
  comments: (id: string, bvid: string, page: number, rootRpid?: string, signal?: AbortSignal) =>
    request<ArchiveVideoCommentPage>(streamerPath(id) + '/videos/' + encodeURIComponent(bvid) + '/comments'
      + query({ page, rootRpid }), { signal }),
  audience: (id: string, snapshotId: string, filters: ArchiveAudienceQuery, signal?: AbortSignal) =>
    request<ArchivePage<ArchiveSnapshotAudience>>(streamerPath(id) + '/snapshots/' + encodeURIComponent(snapshotId)
      + '/audience' + query({ ...filters }), { signal }),
}
