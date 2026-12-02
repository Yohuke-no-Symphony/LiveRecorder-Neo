import type { AgentMention, AgentMentionCandidate, AgentBranchMode, AgentConversation, AgentConversationSnapshot, AgentModelCatalog, AgentModelSelection, AgentSharePage, AgentShareItem, AgentTurn } from '@/models/agentChat'
import { post, put, query, remove, request, requestResponse } from './APIBase'
import { getServerUrl } from './ServerURL'

const conversations = 'agent/conversations'
const conversation = (id: string) => conversations + '/' + encodeURIComponent(id)
const turn = (id: string, turnId: string) => conversation(id) + '/turns/' + encodeURIComponent(turnId)
const artifactPath = (id: string, fileId: string) => conversation(id) + '/artifacts/' + encodeURIComponent(fileId)

const sharedArtifactPath = (id: string, fileId: string) => 'agent/shares/' + encodeURIComponent(id) + '/artifacts/' + encodeURIComponent(fileId)

async function watchConversation(id: string, signal: AbortSignal, apply: (snapshot: AgentConversationSnapshot) => void): Promise<void>
{
  const response = await requestResponse(conversation(id) + '/events', { signal }, 'text/event-stream')
  if (!response.body) { return }
  const reader = response.body.getReader()
  const decoder = new TextDecoder()
  let buffer = ''
  try
  {
    while (!signal.aborted)
    {
      const {done, value} = await reader.read()
      buffer += decoder.decode(value, {stream: !done})
      const frames = buffer.split(/\r?\n\r?\n/u)
      buffer = frames.pop() ?? ''
      for (const frame of frames)
      {
        const lines = frame.split(/\r?\n/u)
        if (signal.aborted) { return }
        if (lines.some(line => /^event:\s*snapshot\s*$/u.test(line)))
        {
          const data = lines.filter(line => line.startsWith('data:')).map(line => line.slice(5).trimStart()).join('\n')
          if (data) { apply(JSON.parse(data) as AgentConversationSnapshot) }
        }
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

export const AgentAPI = {
  models: (signal?: AbortSignal) => request<AgentModelCatalog>('agent/models', {signal}),
  list: (before?: string, signal?: AbortSignal) =>
    request<{items: AgentConversation[]; nextBefore?: string | null}>(conversations + query({before}), {signal}),
  create: (title?: string, clientId?: string) => post<AgentConversation>(conversations, {title, clientId}),
  read: (id: string, before?: string, signal?: AbortSignal) =>
    request<AgentConversationSnapshot>(conversation(id) + query({before}), {signal}),
  delete: (id: string) => remove(conversation(id)),
  mentions: (q: string, signal: AbortSignal) =>
    request<{items: AgentMentionCandidate[]}>('agent/mentions' + query({q}), {signal}),
  send: (id: string, clientId: string, question: string, mentions: AgentMention[], model?: string, selection?: AgentModelSelection) =>
    post<AgentTurn>(conversation(id) + '/turns', {clientId, question, mentions, model, ...selection}),
  control: (id: string, turnId: string, action: 'stop' | 'continue' | 'steer', text?: string, mentions?: AgentMention[]) =>
    post(turn(id, turnId) + '/' + action, action === 'steer' ? {text, mentions} : {}),
  branch: (id: string, turnId: string, mode: AgentBranchMode, clientId: string, question?: string, mentions?: AgentMention[], model?: string, selection?: AgentModelSelection) =>
    post<AgentConversation>(conversation(id) + '/fork', {turnId, mode, clientId, question, mentions, model, ...selection}),
  approve: (id: string, turnId: string, activityId: string, approved: boolean) =>
    post(turn(id, turnId) + '/approvals/' + encodeURIComponent(activityId), {approved}),
  legacy: (id: string, signal?: AbortSignal) => request<{conversationId: string; turnId: string}>('agent/legacy/' + encodeURIComponent(id), {signal}),
  artifactUrl: (id: string, fileId: string) => getServerUrl('/api/' + artifactPath(id, fileId)),
  artifact: (id: string, fileId: string, signal?: AbortSignal) => requestResponse(artifactPath(id, fileId), {signal}, '*/*'),
  rename: (id: string, title: string) => put<AgentConversation>(conversation(id) + '/title', {title}),
  recipients: (q: string, signal: AbortSignal) => request<{id: string; displayName: string}[]>('agent/recipients' + query({q}), {signal}),
  managedShares: (id: string) => request<{recipientId: string; displayName: string; publishedAtUtc: string}[]>(conversation(id) + '/shares'),
  publishShare: (id: string, recipient: string, throughTurnId: string) =>
    put(conversation(id) + '/shares/' + encodeURIComponent(recipient), {throughTurnId}),
  revokeShare: (id: string, recipient: string) => remove(conversation(id) + '/shares/' + encodeURIComponent(recipient)),
  received: (before?: string, signal?: AbortSignal) => request<{items: AgentShareItem[]; nextBefore?: string | null}>('agent/shares' + query({before}), {signal}),
  sharedPage: (id: string, before?: string, signal?: AbortSignal) =>
    request<AgentSharePage>('agent/shares/' + encodeURIComponent(id) + query({before}), {signal}),
  sharedFile: (id: string, file: string) => getServerUrl('/api/' + sharedArtifactPath(id, file)),
  sharedArtifact: (id: string, fileId: string, signal?: AbortSignal) => requestResponse(sharedArtifactPath(id, fileId), {signal}, '*/*'),
  forkShared: (id: string, revision: string, clientId: string) =>
    post<AgentConversation>('agent/shares/' + encodeURIComponent(id) + '/fork', {revision,clientId}),
  watch: watchConversation,
}
