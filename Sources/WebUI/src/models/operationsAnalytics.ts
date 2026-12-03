import type { TaskStage } from './taskHistory'
import type { GuardMembership } from './guardMemberships'

export type OperationsAnalyticsReportType = 'room' | 'user'

export interface OperationsAnalyticsSources
{
  items: { sessionId: string; roomId: string; startedAtUtc: string; fromMs: number; toMs: number }[]
  page: number
  pageSize: number
  total: number
  nextPage?: number | null
}

export interface OperationsAnalyticsQuery
{
  roomIds: string[]
  startDate: string
  endDate: string
  parameters?: OperationsAnalyticsParameters | null
  uid?: string | null
}

export interface OperationsAnalyticsParameters
{
  operatingDayStartMinute: number
  crossRoomWindowMinutes: number
  continuousGapMinutes: number
  revisitDays: number
  payingRoomCountLimit: number
  groupDanmuSampleLimit?: number
  userDanmuSampleLimit?: number
  initialRanking: OperationsAnalyticsRankingQuery
}

export interface OperationsAnalyticsDefaults
{
  recentDays: number
  parameters: OperationsAnalyticsParameters
}

export interface OperationsAnalyticsPresetRequest
{
  name: string
  roomIds: string[]
  parameters: OperationsAnalyticsParameters
}

export interface OperationsAnalyticsPreset extends OperationsAnalyticsPresetRequest
{
  id: string
}

export interface OperationsAnalyticsPresets
{
  items: OperationsAnalyticsPreset[]
  lastUsed?: OperationsAnalyticsQuery | null
}

export interface OperationsAnalyticsRoom
{
  id: string
  name: string
  streamerId: string
  avatarUrl?: string | null
}

export interface OperationsAnalyticsRooms
{
  rooms: OperationsAnalyticsRoom[]
  archivedRoomIds: string[]
  timeZone: string
  defaultStartDate: string
  defaultEndDate: string
  defaults?: OperationsAnalyticsDefaults
}

export interface OperationsAnalyticsCoverage
{
  selectedSessions: number
  indexedSessions: number
  pendingSessions: number
  missingSessions: number
  failedSessions: number
  sourceCount: number
  missingSourceCount: number
  coverageGaps: number
}

export interface OperationsAnalyticsMetrics
{
  interactionUsers: number
  payingUsers: number
  danmuCount: number
  giftCount: number
  giftQuantity: number
  superChatCount: number
  guardCount: number
  guardQuantity: number
  redPocketCount: number
  unknownRedPocketAmountCount: number
  unknownAmountCount: number
  unknownGiftQuantity: number
  knownRedPocketAmount: number
  observedAmount: number
  superChatAmount: number
  giftAmount: number
  guardAmount: number
  quotedAmount: number
}

export interface OperationsAnalyticsReportRoom
{
  roomId: string
  metrics: OperationsAnalyticsMetrics
  exclusiveUsers: number
}

export interface OperationsAnalyticsOverlap
{
  roomId: string
  otherRoomId: string
  users: number
}

export interface OperationsAnalyticsDistribution
{
  count: number
  users: number
}

export type OperationsAnalyticsRevenueKind = 'SuperChat' | 'Gift' | 'Guard'
export type OperationsAnalyticsCohort = 'SingleRoom' | 'MultiRoom' | 'Unidentified'

export interface OperationsAnalyticsRevenueFlow
{
  cohort: OperationsAnalyticsCohort
  roomId: string
  kind: OperationsAnalyticsRevenueKind
  amount: number
}

export interface OperationsAnalyticsFirstFlow
{
  firstRoomId: string
  revenueRoomId?: string | null
  users: number
}

export interface OperationsAnalyticsReportDay
{
  date: string
  metrics: OperationsAnalyticsMetrics
}

export interface OperationsAnalyticsRevisit
{
  eligibleUsers: number
  returningUsers: number
}

export interface OperationsAnalyticsActivityCohort
{
  users: number
  activeDays: number
  activeSessions: number
  revisit: OperationsAnalyticsRevisit
}

export interface OperationsAnalyticsRoomActivity
{
  roomId: string
  speakingUsers: number
  singleRoom: OperationsAnalyticsActivityCohort
  multiRoom: OperationsAnalyticsActivityCohort
}

export interface OperationsAnalyticsContinuousBucket
{
  minMinutes: number
  maxMinutes?: number | null
  segments: number
  users: number
}

export interface OperationsAnalyticsCohortRevenue
{
  payingUsers: number
  observedAmount: number
}

export interface OperationsAnalyticsPaymentCohort
{
  key: string
  users: number
  superChat: OperationsAnalyticsCohortRevenue
  gift: OperationsAnalyticsCohortRevenue
  guard: OperationsAnalyticsCohortRevenue
}

export interface OperationsAnalyticsActivityInsights
{
  activeDays: OperationsAnalyticsDistribution[]
  activeSessions: OperationsAnalyticsDistribution[]
  revisit: OperationsAnalyticsRevisit
  crossRoomOverlaps: OperationsAnalyticsOverlap[]
  rooms: OperationsAnalyticsRoomActivity[]
  continuous: OperationsAnalyticsContinuousBucket[]
  stickinessPayments: OperationsAnalyticsPaymentCohort[]
  crossRoomPayments: OperationsAnalyticsPaymentCohort[]
}

export interface OperationsAnalyticsReport
{
  schemaVersion: number
  reportId: string
  fingerprint: string
  timeZone: string
  query: OperationsAnalyticsQuery
  fromUtc?: string | null
  toUtc?: string | null
  rooms: OperationsAnalyticsReportRoom[]
  coverage: OperationsAnalyticsCoverage
  totals: OperationsAnalyticsMetrics
  exclusiveUsers: number
  overlaps: OperationsAnalyticsOverlap[]
  roomDistribution: OperationsAnalyticsDistribution[]
  streamerDistribution: OperationsAnalyticsDistribution[]
  days: OperationsAnalyticsReportDay[]
  revenueFlows: OperationsAnalyticsRevenueFlow[]
  firstFlows: OperationsAnalyticsFirstFlow[]
  combinationCount: number
  interactionsByHour: Record<number, number>
  activityInsights?: OperationsAnalyticsActivityInsights | null
}

export type OperationsAnalyticsReportState =
  'WaitingForIndex' | 'WaitingForWorker' | 'Queued' | 'Running' | 'Completed' | 'Partial' | 'Empty' | 'Failed' | 'Stale'

export type OperationsAnalyticsStage =
  Pick<TaskStage, 'id' | 'state' | 'progress' | 'startedAtUtc' | 'finishedAtUtc' | 'elapsedMs'> & { errorCode?: string | null }

export interface OperationsAnalyticsReportStatus
{
  id: string
  status: OperationsAnalyticsReportState
  progress: number
  coverage: OperationsAnalyticsCoverage
  report?: OperationsAnalyticsReport | null
  errorCode?: string | null
  query?: OperationsAnalyticsQuery | null
  rooms?: OperationsAnalyticsRoom[] | null
  stages?: OperationsAnalyticsStage[] | null
}

export interface OperationsAnalyticsHistoryItem
{
  id: string
  title: string
  query: OperationsAnalyticsQuery
  userName?: string | null
  rooms: OperationsAnalyticsRoom[]
  timeZone: string
  createdAtUtc: string
  finishedAtUtc?: string | null
  status: OperationsAnalyticsReportState
  canDelete: boolean
}

export interface OperationsAnalyticsHistoryPage
{
  items: OperationsAnalyticsHistoryItem[]
  page: number
  pageSize: number
  total: number
}

export type OperationsAnalyticsHistoryStatus = 'InProgress' | 'Completed' | 'Partial' | 'Empty' | 'Failed' | 'Stale'

export interface OperationsAnalyticsHistoryFilters
{
  roomIds?: string[]
  uids?: string[]
  startDate?: string
  endDate?: string
  status?: OperationsAnalyticsHistoryStatus
}

export interface OperationsAnalyticsHistoryFilterOption
{
  id: string
  name?: string | null
  avatarUrl?: string | null
}

export interface OperationsAnalyticsHistoryFilterOptionsPage
{
  items: OperationsAnalyticsHistoryFilterOption[]
  page: number
  hasMore: boolean
}

export interface OperationsAnalyticsCombination
{
  roomIds: string[]
  users: number
  observedAmount: number
}

export interface OperationsAnalyticsCombinations
{
  items: OperationsAnalyticsCombination[]
  page: number
  pageSize: number
  total: number
}

export interface OperationsAnalyticsMultiRoomSharesQuery
{
  requiredRoomIds: string[]
  minRooms?: number
  maxRooms?: number
  minRevenue?: number
  minInteractions?: number
}

export interface OperationsAnalyticsMultiRoomShare
{
  roomId: string
  users: number
  userShare: number | null
  observedAmount: number
  revenueShare: number | null
}

export interface OperationsAnalyticsMultiRoomShares
{
  matchingUsers: number
  observedAmount: number
  rooms: OperationsAnalyticsMultiRoomShare[]
}

export interface OperationsAnalyticsUserRoom
{
  roomId: string
  metrics: OperationsAnalyticsMetrics
  firstInteractionAtUtc?: string | null
  firstRevenueAtUtc?: string | null
  interactionsByHour: Record<number, number>
}

export interface OperationsAnalyticsUserActivity
{
  activeDays: number
  activeSessions: number
  revisitEligible: boolean
  returned: boolean
  hasShortRoomOverlap: boolean
  continuousSegments: number
  longestContinuousDurationMs: number
}

export interface OperationsAnalyticsUserDetail
{
  uid: string
  userName?: string | null
  rooms: OperationsAnalyticsUserRoom[]
  metrics: OperationsAnalyticsMetrics
  firstInteractionAtUtc?: string | null
  firstRevenueAtUtc?: string | null
  interactionsByHour: Record<number, number>
  activity?: OperationsAnalyticsUserActivity | null
  guardMemberships?: GuardMembership[] | null
}

export const operationsAnalyticsRankMetrics = ['Revenue', 'Interactions', 'Rooms', 'SuperChat', 'Gifts', 'Guard'] as const
export type OperationsAnalyticsRankBy = (typeof operationsAnalyticsRankMetrics)[number]

export interface OperationsAnalyticsRankingQuery
{
  rankBy: OperationsAnalyticsRankBy
  page: number
  maxRank?: number
  minRevenue?: number
  minRevenueShare?: number
  minInteractions?: number
  roomId?: string
}

export interface OperationsAnalyticsRankingRoom
{
  roomId: string
  interactionCount: number
  observedAmount: number
}

export interface OperationsAnalyticsRankingItem
{
  rank: number
  uid: string
  userName?: string | null
  observedAmount: number
  revenueShare: number | null
  interactionCount: number
  roomCount: number
  superChatAmount: number
  giftAmount: number
  guardAmount: number
  rooms: OperationsAnalyticsRankingRoom[]
}

export interface OperationsAnalyticsPercentiles
{
  metric: 'Revenue' | 'Interactions' | 'Rooms'
  sampleSize: number
  p95: number | null
  p75: number | null
  p50: number | null
  p30: number | null
}

export interface OperationsAnalyticsRoomPaymentFlow
{
  interactionRooms: number
  payingRooms: number
  users: number
}

export interface OperationsAnalyticsPaymentMethodCombination
{
  methods: OperationsAnalyticsRevenueKind[]
  users: number
}

export interface OperationsAnalyticsValueInsights
{
  interactionToPayingRooms: OperationsAnalyticsRoomPaymentFlow[]
  paymentMethods: OperationsAnalyticsPaymentMethodCombination[]
  payingRoomCountLimit?: number
}

export interface OperationsAnalyticsRankingPage
{
  items: OperationsAnalyticsRankingItem[]
  page: number
  pageSize: number
  total: number
  percentiles: OperationsAnalyticsPercentiles[]
  valueInsights?: OperationsAnalyticsValueInsights | null
}
