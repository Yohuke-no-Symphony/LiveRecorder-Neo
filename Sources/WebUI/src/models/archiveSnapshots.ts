export const ARCHIVE_SNAPSHOT_KINDS = ['followers', 'medals', 'guards', 'videos'] as const
export type ArchiveSnapshotKind = typeof ARCHIVE_SNAPSHOT_KINDS[number]
export type ArchiveRefreshKind = ArchiveSnapshotKind | 'VideoStatistics'

export interface ArchivePage<T>
{
  items: T[]
  page: number
  pageSize: number
  total: number
  nextPage?: number | null
}

export interface ArchiveSnapshot
{
  id: string
  observedAtUtc: string
  status: string
  metrics: Record<string, number | null>
  coverage?: number | null
}

export interface ArchiveSnapshotComparison
{
  before: ArchiveSnapshot
  after: ArchiveSnapshot
  delta: Record<string, number | null>
}

export interface ArchiveSnapshotAudience
{
  uid: string
  userName?: string | null
  avatarUrl?: string | null
  guardLevel?: number | null
  accompanyDays?: number | null
  medalLevel?: number | null
}

export interface ArchiveAudienceQuery
{
  kind: 'guards' | 'medals'
  page: number
  pageSize?: number
  sortBy?: string
  sortOrder?: 'asc' | 'desc'
}

export interface ArchiveVideo
{
  bvid: string
  title: string
  publishedAtUtc: string
  observedAtUtc?: string | null
  coverUrl?: string | null
  durationSeconds?: number | null
  latestViews?: number | null
}

export interface ArchiveCollectionStatus
{
  enabled: boolean
  jobs: { kind: string; status: string; automaticEnabled: boolean; observedAtUtc?: string | null; dueAtUtc?: string | null; error?: string | null }[]
}

export interface ArchiveVideoDirectory extends ArchivePage<ArchiveVideo>
{
  status: string
  observedAtUtc?: string | null
  fromUtc?: string | null
  directoryComplete?: boolean | null
}

export interface ArchiveSnapshotQuery
{
  kind: ArchiveSnapshotKind
  bvid?: string
  fromUtc?: string
  toUtc?: string
  page: number
}

export interface ArchivedVideoComment
{
  isClearedParent?: boolean
  rpid: string
  rootRpid: string | null
  parentRpid: string | null
  uid: string
  name: string
  text: string
  publishedAtUtc: string
  observedAtUtc: string
  likes: number | null
  replyCount: number | null
  emoticons?: { text: string; url: string }[] | null
}

export interface ArchiveVideoCommentPage extends ArchivePage<ArchivedVideoComment>
{
  archivedCount: number
  coverage: 'NotCollected' | 'Partial' | 'Unavailable' | 'Complete'
  archivedReplies: Record<string, number>
}

export type ArchiveCleanupKind = 'medals' | 'guards' | 'videos'

export interface ArchiveCleanupRequest {
  kind: ArchiveCleanupKind
  all: boolean
  expectedCount?: number
  beforeUtc?: string
}
