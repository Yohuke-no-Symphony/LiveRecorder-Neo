import type { AgentMention, AgentMentionCandidate, AgentBranchMode, AgentConversation, AgentConversationSnapshot, AgentModelCatalog, AgentModelSelection, AgentShareLink, AgentSharePage, AgentTurn, AgentUserInputSubmission } from '@/models/agentChat'
import { post, put, query, remove, request, requestResponse } from './APIBase'
import { getServerUrl } from './ServerURL'

const conversations = 'agent/conversations'
const conversation = (id: string) => conversations + '/' + encodeURIComponent(id)
const turn = (id: string, turnId: string) => conversation(id) + '/turns/' + encodeURIComponent(turnId)
const artifactPath = (id: string, fileId: string) => conversation(id) + '/artifacts/' + encodeURIComponent(fileId)

const managedShareLinks = (id: string) => conversation(id) + '/share-links'
const shareLink = (token: string) => 'agent/share-links/' + encodeURIComponent(token)
const sharedArtifactPath = (token: string, fileId: string) => shareLink(token) + '/artifacts/' + encodeURIComponent(fileId)

async function watchConversation(id: string, signal: AbortSignal, apply: (snapshot: AgentConversationSnapshot) => void, watchTurnId?: string): Promise<void>
{
  const response = await requestResponse(conversation(id) + '/events' + query({watchTurnId}), { signal }, 'text/event-stream')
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
  create: (title?: string, clientId?: string, presetId?: string | null) => post<AgentConversation>(conversations, {title, clientId, presetId}),
  read: (id: string, before?: string, signal?: AbortSignal) =>
    request<AgentConversationSnapshot>(conversation(id) + query({before}), {signal}),
  delete: (id: string) => remove(conversation(id)),
  mentions: (q: string, signal: AbortSignal, kind?: AgentMentionCandidate['kind']) =>
    request<{items: AgentMentionCandidate[]}>('agent/mentions' + query({q, kind}), {signal}),
  send: (id: string, clientId: string, question: string, mentions: AgentMention[], model?: string, selection?: AgentModelSelection) =>
    post<AgentTurn>(conversation(id) + '/turns', {clientId, question, mentions, model, ...selection}),
  control: (id: string, turnId: string, action: 'stop' | 'continue' | 'steer', text?: string, mentions?: AgentMention[]) =>
    post(turn(id, turnId) + '/' + action, action === 'steer' ? {text, mentions} : {}),
  branch: (id: string, turnId: string, mode: AgentBranchMode, clientId: string, question?: string, mentions?: AgentMention[], model?: string, selection?: AgentModelSelection) =>
    post<AgentConversation>(conversation(id) + '/fork', {turnId, mode, clientId, question, mentions, model, ...selection}),
  approve: (id: string, turnId: string, activityId: string, approved: boolean) =>
    post(turn(id, turnId) + '/approvals/' + encodeURIComponent(activityId), {approved}),
  answerUserInput: (id: string, turnId: string, activityId: string, answer: AgentUserInputSubmission) =>
    post<AgentTurn>(turn(id, turnId) + '/user-input/' + encodeURIComponent(activityId), answer),
  legacy: (id: string, signal?: AbortSignal) => request<{conversationId: string; turnId: string}>('agent/legacy/' + encodeURIComponent(id), {signal}),
  artifactUrl: (id: string, fileId: string) => getServerUrl('/api/' + artifactPath(id, fileId)),
  artifact: (id: string, fileId: string, signal?: AbortSignal) => requestResponse(artifactPath(id, fileId), {signal}, '*/*'),
  rename: (id: string, title: string) => put<AgentConversation>(conversation(id) + '/title', {title}),
  managedShares: (id: string, signal?: AbortSignal) => request<AgentShareLink[]>(managedShareLinks(id), {signal}),
  publishShare: (id: string, throughTurnId: string, allowUnprivilegedView: boolean, clientId: string) =>
    post<AgentShareLink>(managedShareLinks(id), {throughTurnId, allowUnprivilegedView, clientId}),
  revokeShare: (id: string, shareId: string) => remove(managedShareLinks(id) + '/' + encodeURIComponent(shareId)),
  sharedPage: (token: string, before?: string, signal?: AbortSignal) =>
    request<AgentSharePage>(shareLink(token) + query({before}), {signal}),
  sharedFile: (token: string, fileId: string) => getServerUrl('/api/' + sharedArtifactPath(token, fileId)),
  sharedArtifact: (token: string, fileId: string, signal?: AbortSignal) => requestResponse(sharedArtifactPath(token, fileId), {signal}, '*/*'),
  joinShare: (token: string) => post<AgentConversation>(shareLink(token) + '/join'),
  watch: watchConversation,
}
