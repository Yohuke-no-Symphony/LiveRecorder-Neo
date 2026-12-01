import { query, request, requestResponse } from './APIBase'
import type { OperationsAiStatus, OperationsAiTurn, OperationsAiTurnEvent, OperationsAiTurnHistory } from '@/models/operationsAi'

const path = (reportId: string) => 'operations-analytics/reports/' + encodeURIComponent(reportId) + '/ai'
const turnsPath = (reportId: string) => path(reportId) + '/turns'
const turnPath = (reportId: string, turnId: string) => turnsPath(reportId) + '/' + encodeURIComponent(turnId)
const execute = <Result>(url: string, method: 'GET' | 'POST', signal: AbortSignal, body?: object) =>
  request<Result>(url, { method, signal, body: body && JSON.stringify(body) })

function turnEvent(frame: string): OperationsAiTurnEvent | undefined
{
  let kind: string | undefined
  let revision = Number.NaN
  const data: string[] = []
  for (const line of frame.split(/\r?\n/u))
  {
    if (line.startsWith('event:')) { kind = line.slice(6).trim() }
    if (line.startsWith('id:')) { revision = Number(line.slice(3).trim()) }
    if (line.startsWith('data:')) { data.push(line.slice(5).replace(/^ /u, '')) }
  }
  if (!data.length) { return }
  if (kind === 'turn') { return { kind, turn: JSON.parse(data.join('\n')) as OperationsAiTurn } }
  if (kind === 'draft')
  {
    const { draft } = JSON.parse(data.join('\n')) as { draft?: string }
    if (typeof draft === 'string' && Number.isSafeInteger(revision)) { return { kind, draft, revision } }
  }
}

async function watchTurn(reportId: string, turnId: string, signal: AbortSignal,
  apply: (event: OperationsAiTurnEvent) => void): Promise<void>
{
  const response = await requestResponse(turnPath(reportId, turnId) + '/events?snapshot=true', { signal }, 'text/event-stream')
  if (!response.body) { return }
  const reader = response.body.getReader()
  const decoder = new TextDecoder()
  let pending = ''
  try
  {
    while (!signal.aborted)
    {
      const { done, value } = await reader.read()
      pending += decoder.decode(value, { stream: !done })
      const frames = pending.split(/\r?\n\r?\n/u)
      pending = frames.pop() ?? ''
      for (const frame of frames)
      {
        if (signal.aborted) { return }
        const event = turnEvent(frame)
        if (event) { apply(event) }
      }
      if (done) { return }
    }
  }
  finally
  {
    await reader.cancel().catch(() => {})
    reader.releaseLock()
  }
}

export const OperationsAiAPI = {
  status: (reportId: string, uid: string | undefined, signal: AbortSignal) =>
    execute<OperationsAiStatus>(path(reportId) + '/status?snapshot=true', 'POST', signal, { uid }),
  generate: (reportId: string, uid: string | undefined, force: boolean, signal: AbortSignal) =>
    execute<OperationsAiStatus>(path(reportId), 'POST', signal, { uid, force }),
  job: (reportId: string, jobId: string, signal: AbortSignal) =>
    execute<OperationsAiStatus>(path(reportId) + '/' + encodeURIComponent(jobId) + '?snapshot=true', 'GET', signal),
  cancel: (reportId: string, jobId: string, signal: AbortSignal) =>
    execute<OperationsAiStatus | undefined>(path(reportId) + '/' + encodeURIComponent(jobId) + '/cancel', 'POST', signal),
  turns: (reportId: string, before: string | undefined, signal: AbortSignal) =>
    execute<OperationsAiTurnHistory>(turnsPath(reportId) + query({ before, snapshot: true }), 'GET', signal),
  turn: (reportId: string, turnId: string, signal: AbortSignal) =>
    execute<OperationsAiTurn>(turnPath(reportId, turnId) + '?snapshot=true', 'GET', signal),
  ask: (reportId: string, clientTurnId: string, question: string, signal: AbortSignal) =>
    execute<OperationsAiTurn>(turnsPath(reportId), 'POST', signal, { clientTurnId, question }),
  reply: (reportId: string, turnId: string, clientReplyId: string, clarificationId: string, reply: string, signal: AbortSignal) =>
    execute<OperationsAiTurn>(turnPath(reportId, turnId) + '/reply', 'POST', signal, { clientReplyId, clarificationId, reply }),
  cancelTurn: (reportId: string, turnId: string, signal?: AbortSignal) =>
    request<void>(turnPath(reportId, turnId) + '/cancel', { method: 'POST', signal }),
  watchTurn,
}
