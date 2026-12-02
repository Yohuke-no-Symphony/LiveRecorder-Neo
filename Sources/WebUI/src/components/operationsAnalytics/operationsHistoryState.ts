import type { OperationsAnalyticsHistoryFilterOption, OperationsAnalyticsHistoryFilters } from '@/models/operationsAnalytics'

export interface OperationsHistoryState
{
  page: number
  filters: OperationsAnalyticsHistoryFilters
  identities: OperationsAnalyticsHistoryFilterOption[]
}

export function initialHistoryState(): OperationsHistoryState
{
  return { page: 1, filters: {}, identities: [] }
}
