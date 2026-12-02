import type { TaskStage } from './taskHistory'

export interface AudienceMedalSettings
{
  enabled: boolean
  scanIntervalMinutes: number
  refreshAfterDays: number
  requestIntervalSeconds: number
  accountId: string | null
  workerId: string | null
}

export const defaultAudienceMedalSettings = (): AudienceMedalSettings =>
  ({ enabled: false, scanIntervalMinutes: 60, refreshAfterDays: 7, requestIntervalSeconds: 10, accountId: null, workerId: null })

export function validAudienceMedalSettings(value: AudienceMedalSettings): boolean
{
  const integerWithin = (input: number, min: number, max: number) => Number.isInteger(input) && input >= min && input <= max
  return integerWithin(value.scanIntervalMinutes, 1, 10080) && integerWithin(value.refreshAfterDays, 1, 365)
    && Number.isFinite(value.requestIntervalSeconds) && value.requestIntervalSeconds >= 0.1 && value.requestIntervalSeconds <= 86400
}

export interface AudienceMedalJob
{
  id: string
  kind: 'All' | 'Scheduled' | 'Report'
  reportId?: string | null
  state: 'Preparing' | 'Queued' | 'Running' | 'Paused' | 'Completed' | 'Cancelled' | 'Failed'
  accountId?: string | null
  workerId?: string | null
  executingWorkerId?: string | null
  waitingForWorker?: boolean
  total: number
  processed: number
  succeeded: number
  hidden: number
  failed: number
  failureReasons?: Record<string, number>
  stages: TaskStage[]
  createdAtUtc: string
  finishedAtUtc?: string | null
  error?: string | null
}

export interface AudienceMedalJobStatus
{
  job: AudienceMedalJob | null
  cooldownUntilUtc: string | null
}

export function isActiveMedalJob(job: AudienceMedalJob | null | undefined): boolean
{
  return !!job && ['Preparing', 'Queued', 'Running', 'Paused'].includes(job.state)
}

export interface AudienceMedal
{
  targetUid: string
  targetName: string
  name: string
  level: number
  wearing: boolean
}

export interface AudienceMedalChange
{
  kind: 'Added' | 'FirstSeen' | 'Removed' | 'LevelChanged' | 'Renamed'
  targetUid: string
  previousLevel?: number | null
  level?: number | null
  previousName?: string | null
  name?: string | null
}

export interface AudienceMedalMarker
{
  id: string
  observedAtUtc: string
  status: 'Complete' | 'Partial' | 'WornOnly' | 'Hidden' | 'Failed'
}

export interface AudienceMedalSnapshot extends AudienceMedalMarker
{
  uid: string
  medals: AudienceMedal[]
  changes: AudienceMedalChange[]
  error?: string | null
}

export interface MedalLevelGroup
{
  kind: 'Level' | 'NoMedal' | 'Unknown'
  fromLevel: number | null
  samples: number
  payingSamples: number
  observedAmount: number
  interactions: number
  payingRate: number | null
  amountPerSample: number | null
  interactionsPerSample: number | null
}

export interface AudienceMedalReport
{
  asOfUtc: string
  totalUsers: number
  coveredUsers: number
  staleUsers: number
  firstObservedAtUtc?: string | null
  lastObservedAtUtc?: string | null
  streamers: {
    streamerUid: string
    streamerName: string
    medalName: string
    scope: 'Report' | 'Archived' | 'Unmatched'
    users: number
    share: number | null
    levels: { fromLevel: number; users: number }[]
  }[]
  streamerLevels: MedalLevelGroup[]
  highestLevels: MedalLevelGroup[]
}
