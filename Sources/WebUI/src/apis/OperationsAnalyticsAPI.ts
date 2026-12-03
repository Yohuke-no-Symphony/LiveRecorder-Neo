import { query, request } from './APIBase'
import type { GuardMembershipPage } from '@/models/guardMemberships'
import type { OperationsAnalyticsSources } from '@/models/operationsAnalytics'
import type {
  OperationsAnalyticsCombinations, OperationsAnalyticsHistoryFilterOptionsPage, OperationsAnalyticsHistoryFilters,
  OperationsAnalyticsHistoryPage, OperationsAnalyticsMultiRoomShares,
  OperationsAnalyticsMultiRoomSharesQuery, OperationsAnalyticsPreset, OperationsAnalyticsPresetRequest,
  OperationsAnalyticsPresets, OperationsAnalyticsQuery, OperationsAnalyticsRankingPage, OperationsAnalyticsRankingQuery,
  OperationsAnalyticsReportStatus, OperationsAnalyticsReportType, OperationsAnalyticsRooms, OperationsAnalyticsUserDetail,
} from '@/models/operationsAnalytics'

const BASE = 'operations-analytics'
const reportPath = (id: string) => BASE + '/reports/' + encodeURIComponent(id)
const presetsPath = BASE + '/presets'
const presetPath = (id: string) => presetsPath + '/' + encodeURIComponent(id)

export const OperationsAnalyticsAPI = {
  sessionScope: (sessionId: string, signal?: AbortSignal) =>
    request<Pick<OperationsAnalyticsQuery, 'roomIds' | 'startDate' | 'endDate'>>(BASE + '/session-scope/' + encodeURIComponent(sessionId), { signal }),
  sources: (id: string, page: number, signal?: AbortSignal) =>
    request<OperationsAnalyticsSources>(reportPath(id) + '/sources' + query({ snapshot: true, page }), { signal }),
  rooms: (signal?: AbortSignal) => request<OperationsAnalyticsRooms>(BASE + '/rooms', { signal }),
  presets: (signal?: AbortSignal) => request<OperationsAnalyticsPresets>(presetsPath, { signal }),
  savePreset: (preset: OperationsAnalyticsPresetRequest, id?: string, signal?: AbortSignal) =>
    request<OperationsAnalyticsPreset>(id ? presetPath(id) : presetsPath, {
      method: id ? 'PUT' : 'POST', body: JSON.stringify(preset), signal,
    }),
  removePreset: (id: string, signal?: AbortSignal) => request<void>(presetPath(id), { method: 'DELETE', signal }),
  create: (scope: OperationsAnalyticsQuery, signal?: AbortSignal) =>
    request<OperationsAnalyticsReportStatus>(BASE + '/reports', { method: 'POST', body: JSON.stringify(scope), signal }),
  history: (page: number, type: OperationsAnalyticsReportType, signal?: AbortSignal, filters: OperationsAnalyticsHistoryFilters = {}) =>
    request<OperationsAnalyticsHistoryPage>(BASE + '/reports' + query({ page, type, ...filters }), { signal }),
  historyFilterOptions: (type: OperationsAnalyticsReportType, q: string, page: number, signal?: AbortSignal) =>
    request<OperationsAnalyticsHistoryFilterOptionsPage>(BASE + '/reports/filter-options' + query({ type, q, page }), { signal }),
  remove: (id: string, signal?: AbortSignal) => request<void>(reportPath(id), { method: 'DELETE', signal }),
  get: (id: string, signal?: AbortSignal) =>
    request<OperationsAnalyticsReportStatus>(reportPath(id) + query({ snapshot: true }), { signal }),
  combinations: (id: string, page: number, signal?: AbortSignal) =>
    request<OperationsAnalyticsCombinations>(reportPath(id) + '/combinations' + query({ page, snapshot: true }), { signal }),
  guards: (id: string, page: number, signal?: AbortSignal) =>
    request<GuardMembershipPage>(reportPath(id) + '/guards' + query({ page, snapshot: true }), { signal }),
  multiRoomShares: (id: string, filters: OperationsAnalyticsMultiRoomSharesQuery, signal?: AbortSignal) =>
    request<OperationsAnalyticsMultiRoomShares>(reportPath(id) + '/multi-room-shares' + query({ snapshot: true }), {
      method: 'POST', body: JSON.stringify(filters), signal,
    }),
  lookup: (id: string, uid: string, signal?: AbortSignal) =>
    request<OperationsAnalyticsUserDetail | null | undefined>(reportPath(id) + '/users/lookup' + query({ snapshot: true }), {
      method: 'POST', body: JSON.stringify({ uid }), signal,
    }),
  rankings: (id: string, filters: OperationsAnalyticsRankingQuery, signal?: AbortSignal) =>
    request<OperationsAnalyticsRankingPage>(reportPath(id) + '/users' + query({ ...filters, snapshot: true }), { signal }),
}
