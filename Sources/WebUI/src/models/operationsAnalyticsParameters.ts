import { operationsAnalyticsRankMetrics, type OperationsAnalyticsDefaults, type OperationsAnalyticsParameters,
  type OperationsAnalyticsRankingQuery } from './operationsAnalytics'

const positiveInteger = { min: 1, max: 2_147_483_647 }

export const operationsAnalyticsLimits = {
  recentDays: positiveInteger,
  crossRoomWindowMinutes: positiveInteger,
  continuousGapMinutes: positiveInteger,
  revisitDays: positiveInteger,
  payingRoomCountLimit: positiveInteger,
  groupDanmuSampleLimit: { min: 0, max: 96 },
  userDanmuSampleLimit: { min: 0, max: 24 },
} as const

export function defaultOperationsAnalyticsParameters(dayStart = 360): OperationsAnalyticsParameters
{
  return {
    operatingDayStartMinute: dayStart,
    crossRoomWindowMinutes: 5,
    continuousGapMinutes: 30,
    revisitDays: 7,
    payingRoomCountLimit: 4,
    groupDanmuSampleLimit: 96,
    userDanmuSampleLimit: 24,
    initialRanking: { rankBy: 'Revenue', page: 1 },
  }
}

export function copyOperationsAnalyticsParameters(value?: OperationsAnalyticsParameters | null, dayStart = 360): OperationsAnalyticsParameters
{
  return value ? { ...value, initialRanking: { ...value.initialRanking, page: 1 } } : defaultOperationsAnalyticsParameters(dayStart)
}

export function isValidOperationsAnalyticsDefaults(value: OperationsAnalyticsDefaults): boolean
{
  return within(value.recentDays, operationsAnalyticsLimits.recentDays) && isValidOperationsAnalyticsParameters(value.parameters)
}

export function isValidOperationsAnalyticsParameters(value: OperationsAnalyticsParameters): boolean
{
  const { recentDays: _, ...limits } = operationsAnalyticsLimits
  const keys = Object.keys(limits) as (keyof typeof limits)[]
  return within(value.operatingDayStartMinute, { min: 0, max: 1439 }) &&
    keys.every(key => within(value[key], limits[key])) && isValidOperationsAnalyticsRanking(value.initialRanking)
}

export function isValidOperationsAnalyticsRanking(value: OperationsAnalyticsRankingQuery): boolean
{
  const { rankBy, maxRank, minInteractions, minRevenue, minRevenueShare } = value
  return operationsAnalyticsRankMetrics.includes(rankBy) &&
    (maxRank == null || within(maxRank, positiveInteger)) &&
    (minInteractions == null || within(minInteractions, { min: 0, max: Number.MAX_SAFE_INTEGER })) &&
    (minRevenue == null || Number.isFinite(minRevenue) && minRevenue >= 0) &&
    (minRevenueShare == null || Number.isFinite(minRevenueShare) && minRevenueShare >= 0 && minRevenueShare <= 1)
}

function within(value: number, bounds: { min: number; max: number }): boolean
{
  return Number.isInteger(value) && value >= bounds.min && value <= bounds.max
}

export function clockTime(minuteOfDay: number): string
{
  if (!within(minuteOfDay, { min: 0, max: 1439 })) { return '' }
  const hours = String(Math.floor(minuteOfDay / 60)).padStart(2, '0')
  const minutes = String(minuteOfDay % 60).padStart(2, '0')
  return hours + ':' + minutes
}

export function minuteOfDay(value: string): number
{
  const [hours, minutes] = value.split(':').map(Number)
  return value.match(/^\d{2}:\d{2}$/) && hours !== undefined && minutes !== undefined &&
    within(hours, { min: 0, max: 23 }) && within(minutes, { min: 0, max: 59 })
    ? hours * 60 + minutes : Number.NaN
}

export function numberFromField(value: string | number | null): number | undefined
{
  return value === null || typeof value === 'string' && !value.trim() ? undefined : Number(value)
}
