import type { TaskStage } from './taskHistory'

export interface OperationsAnalyticsQuery
{
  roomIds: string[]
  startDate: string
  endDate: string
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
  timeZone: string
  defaultStartDate: string
  defaultEndDate: string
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

export interface OperationsAnalyticsReport
{
  schemaVersion: number
  reportId: string
  fingerprint: string
  timeZone: string
  query: OperationsAnalyticsQuery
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

export interface OperationsAnalyticsUserRoom
{
  roomId: string
  metrics: OperationsAnalyticsMetrics
  firstInteractionAtUtc?: string | null
  firstRevenueAtUtc?: string | null
  interactionsByHour: Record<number, number>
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
}

export type OperationsAnalyticsRankBy = 'Revenue' | 'Interactions' | 'Rooms' | 'SuperChat' | 'Gifts' | 'Guard'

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
