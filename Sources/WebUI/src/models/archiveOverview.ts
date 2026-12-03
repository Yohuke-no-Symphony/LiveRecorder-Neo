export type ArchiveOverviewDays = 7 | 30 | 90

export interface ArchiveLiveDay {
  date: string
  sessionCount: number
  durationMs: number
}

export interface ArchivePlatformDay {
  date: string
  followers: number | null
  medalAudience: number | null
  medalCovered: number | null
  medalHolders: number | null
  guardMembers: number | null
  publishedVideos: number | null
}

export interface ArchiveOverview {
  days: ArchiveOverviewDays
  timeZone: string
  startDate: string
  endDate: string
  fromUtc: string
  toUtc: string
  live?: {sessionCount: number; durationMs: number; daily: ArchiveLiveDay[]}
  platform?: {
    followers: {observedAtUtc: string; value: number; change: number | null; sampleCount: number} | null
    medals: {observedAtUtc: string; audience: number; covered: number; medalHolders: number; coverage: number | null} | null
    guards: {observedAtUtc: string; memberCount: number; expectedCount: number | null; coverage: number | null} | null
    videos: {publishedCount: number | null; directoryObservedAtUtc: string | null; coverageFromUtc: string | null; directoryComplete: boolean | null; isRangeCovered: boolean}
    daily: ArchivePlatformDay[]
  }
}
