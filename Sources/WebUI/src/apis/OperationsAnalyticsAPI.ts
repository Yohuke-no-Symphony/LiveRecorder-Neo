import { query, request } from './APIBase'
import type {
  OperationsAnalyticsCombinations, OperationsAnalyticsHistoryPage, OperationsAnalyticsQuery, OperationsAnalyticsRankingPage,
  OperationsAnalyticsRankingQuery, OperationsAnalyticsReportStatus, OperationsAnalyticsRooms, OperationsAnalyticsUserDetail,
} from '@/models/operationsAnalytics'

const BASE = 'operations-analytics'
const reportPath = (id: string) => BASE + '/reports/' + encodeURIComponent(id)

export const OperationsAnalyticsAPI = {
  rooms: (signal?: AbortSignal) => request<OperationsAnalyticsRooms>(BASE + '/rooms', { signal }),
  create: (scope: OperationsAnalyticsQuery, signal?: AbortSignal) =>
    request<OperationsAnalyticsReportStatus>(BASE + '/reports', { method: 'POST', body: JSON.stringify(scope), signal }),
  history: (page: number, signal?: AbortSignal) =>
    request<OperationsAnalyticsHistoryPage>(BASE + '/reports' + query({ page }), { signal }),
  remove: (id: string, signal?: AbortSignal) => request<void>(reportPath(id), { method: 'DELETE', signal }),
  get: (id: string, signal?: AbortSignal) =>
    request<OperationsAnalyticsReportStatus>(reportPath(id) + query({ snapshot: true }), { signal }),
  combinations: (id: string, page: number, signal?: AbortSignal) =>
    request<OperationsAnalyticsCombinations>(reportPath(id) + '/combinations' + query({ page, snapshot: true }), { signal }),
  lookup: (id: string, uid: string, signal?: AbortSignal) =>
    request<OperationsAnalyticsUserDetail | null | undefined>(reportPath(id) + '/users/lookup' + query({ snapshot: true }), {
      method: 'POST', body: JSON.stringify({ uid }), signal,
    }),
  rankings: (id: string, filters: OperationsAnalyticsRankingQuery, signal?: AbortSignal) =>
    request<OperationsAnalyticsRankingPage>(reportPath(id) + '/users' + query({ ...filters, snapshot: true }), { signal }),
}
