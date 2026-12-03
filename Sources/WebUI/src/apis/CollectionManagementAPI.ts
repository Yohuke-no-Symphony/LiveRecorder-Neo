import { post, put, query, request } from './APIBase'
import type { ArchiveSnapshotKind } from '@/models/archiveSnapshots'
import type { CollectionAccount, CollectionRefreshResult, CollectionTarget, CollectionWorker, DataCollectionSettings } from '@/models/dataCollection'

export const CollectionManagementAPI = {
  targets: (signal?: AbortSignal) => request<CollectionTarget[]>('collection/targets', { signal }),
  settings: (signal?: AbortSignal) => request<DataCollectionSettings>('collection/settings', { signal }),
  scheduleContext: (signal?: AbortSignal) => request<{ timeZone: string }>('collection/schedule-context', { signal }),
  updateSettings: (settings: DataCollectionSettings) => put<DataCollectionSettings>('collection/settings', settings),
  refresh: (kind?: ArchiveSnapshotKind) => post<CollectionRefreshResult>('collection/refresh' + query({ kind })),
  accounts: (signal?: AbortSignal) => request<CollectionAccount[]>('collection/accounts', { signal }),
  workers: (signal?: AbortSignal) => request<CollectionWorker[]>('collection/workers', { signal }),
}
