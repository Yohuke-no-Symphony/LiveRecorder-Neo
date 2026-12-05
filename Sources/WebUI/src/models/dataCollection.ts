import type { BilibiliAccount } from './auth'
import type { Streamer } from './media'
import { isCollectionCron } from './collectionCron'

export type CollectionTarget = Pick<Streamer, 'id' | 'name' | 'roomId' | 'isMonitored' | 'enabled' | 'state' | 'accountId' |
  'quality' | 'recordDanmu' | 'segmentBytes' | 'captureMode' | 'error'> & {
  videoEnabled: boolean
  liveDataEnabled: boolean
  dataCollectionEnabled?: boolean
}

export interface CollectionCapturePatch
{
  videoEnabled?: boolean
  liveDataEnabled?: boolean
  accountId?: string | null
  quality?: number | null
  segmentBytes?: number | null
}

export type CollectionAccount = Pick<BilibiliAccount, 'id' | 'userName' | 'status' | 'isEffectiveDefault'>

export interface CollectionWorker
{
  id: string
  name: string
  isOnline: boolean
  capabilities: {
    audienceMedalExecutionVersion: number
    guardRosterExecutionVersion: number
    platformCommentExecutionVersion?: number
    platformCollectionExecutionVersion: number
    parallelPlatformCollectionVersion?: number
  }
}

export interface CollectionRefreshResult
{
  queued: number
  skipped: number
}

export interface DataCollectionSettings
{
  workerId: string | null
  accountId: string | null
  requestIntervalSeconds: number
  parallelCollectionEnabled: boolean
  collectionAccountIds: string[]
  rateLimitRetryMinutes: number | null
  medalsEnabled: boolean
  collectMedalsAfterUpload: boolean
  medalRefreshAfterDays: number
  guardsEnabled: boolean
  guardIntervalHours: number
  guardCron?: string | null
  guardCollectDuringRecording: boolean
  guardRecordingIntervalMinutes: number
  guardRecordingCron?: string | null
  followersEnabled: boolean
  followerIntervalHours: number
  followerCron?: string | null
  videoCommentsEnabled?: boolean
  videosEnabled: boolean
  videoIntervalHours: number
  videoCron?: string | null
  videoLookbackDays: number | null
}

export function defaultDataCollectionSettings(): DataCollectionSettings
{
  return {
    workerId: null, accountId: null, requestIntervalSeconds: 10,
    parallelCollectionEnabled: false, collectionAccountIds: [], rateLimitRetryMinutes: null,
    medalsEnabled: true, collectMedalsAfterUpload: true, medalRefreshAfterDays: 7,
    guardsEnabled: true, guardIntervalHours: 24, guardCollectDuringRecording: true, guardRecordingIntervalMinutes: 60,
    followersEnabled: false, followerIntervalHours: 24, videosEnabled: false, videoCommentsEnabled: false, videoIntervalHours: 24, videoLookbackDays: 90,
  }
}

export type DataCollectionSettingsResponse = Omit<DataCollectionSettings, 'parallelCollectionEnabled' | 'collectionAccountIds' | 'rateLimitRetryMinutes'>
  & Partial<Pick<DataCollectionSettings, 'parallelCollectionEnabled' | 'collectionAccountIds' | 'rateLimitRetryMinutes'>>

export function normalizeDataCollectionSettings(value: DataCollectionSettingsResponse): DataCollectionSettings
{
  return { parallelCollectionEnabled: false, collectionAccountIds: [], rateLimitRetryMinutes: null, ...value }
}

export function validDataCollectionSettings(value: DataCollectionSettings): boolean
{
  const integer = (number: number, min: number, max: number) => Number.isInteger(number) && number >= min && number <= max
  return [value.medalsEnabled, value.collectMedalsAfterUpload, value.guardsEnabled, value.guardCollectDuringRecording,
    value.followersEnabled, value.videosEnabled, value.parallelCollectionEnabled].every(flag => typeof flag === 'boolean')
    && (value.videoCommentsEnabled === undefined || typeof value.videoCommentsEnabled === 'boolean')
    && (value.accountId === null || typeof value.accountId === 'string')
    && (value.workerId === null || typeof value.workerId === 'string')
    && Number.isFinite(value.requestIntervalSeconds) && value.requestIntervalSeconds >= .1 && value.requestIntervalSeconds <= 86400
    && Array.isArray(value.collectionAccountIds) && value.collectionAccountIds.every(id => typeof id === 'string' && id.trim().length > 0)
    && new Set(value.collectionAccountIds).size === value.collectionAccountIds.length
    && (value.rateLimitRetryMinutes === null || integer(value.rateLimitRetryMinutes, 1, 1440))
    && integer(value.medalRefreshAfterDays, 1, 365) && integer(value.guardIntervalHours, 1, 720)
    && integer(value.guardRecordingIntervalMinutes, 15, 1440) && integer(value.followerIntervalHours, 1, 720)
    && integer(value.videoIntervalHours, 1, 720)
    && [value.guardCron, value.guardRecordingCron, value.followerCron, value.videoCron]
      .every(expression => expression == null || isCollectionCron(expression))
    && (value.videoLookbackDays === null || integer(value.videoLookbackDays, 1, 36500))
}
