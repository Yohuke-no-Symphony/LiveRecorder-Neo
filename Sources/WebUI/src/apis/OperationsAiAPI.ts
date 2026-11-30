import { request } from './APIBase'
import type { OperationsAiStatus } from '@/models/operationsAi'

const path = (reportId: string) => 'operations-analytics/reports/' + encodeURIComponent(reportId) + '/ai'
const execute = <Result>(url: string, method: 'GET' | 'POST', signal: AbortSignal, body?: object) =>
  request<Result>(url, { method, signal, body: body && JSON.stringify(body) })

export const OperationsAiAPI = {
  status: (reportId: string, uid: string | undefined, signal: AbortSignal) =>
    execute<OperationsAiStatus>(path(reportId) + '/status?snapshot=true', 'POST', signal, { uid }),
  generate: (reportId: string, uid: string | undefined, force: boolean, signal: AbortSignal) =>
    execute<OperationsAiStatus>(path(reportId), 'POST', signal, { uid, force }),
  job: (reportId: string, jobId: string, signal: AbortSignal) =>
    execute<OperationsAiStatus>(path(reportId) + '/' + encodeURIComponent(jobId) + '?snapshot=true', 'GET', signal),
  cancel: (reportId: string, jobId: string, signal: AbortSignal) =>
    execute<OperationsAiStatus | undefined>(path(reportId) + '/' + encodeURIComponent(jobId) + '/cancel', 'POST', signal),
}
