export interface ArchiveStreamer
{
  id: string
  roomId: number
  uid: number
  name: string
  isLive?: boolean
  avatarUrl: string
}

export type ArchiveMediaState = 'Available' | 'None' | 'InTrash' | 'Purged'

export interface LiveArchiveSession
{
  id: string
  streamerId: string
  roomId: number
  title: string
  startedAtUtc: string
  endedAtUtc?: string | null
  mediaState: ArchiveMediaState
  archiveState: 'Legacy' | 'Available' | 'NotCaptured' | 'Missing' | 'Purged'
  durationMs: number
  analysisDurationMs?: number | null
  hasDanmu: boolean
}

export interface LiveArchiveFilters
{
  streamerId?: string
  roomId?: number
  search?: string
  fromUtc?: string
  toUtc?: string
  before?: string
  take?: number
}
