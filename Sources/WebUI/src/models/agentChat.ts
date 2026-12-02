export interface AgentModelProvider
{
  id: string
  name: string
  defaultModel: string
  models: {id: string; reasoningEfforts: string[]}[]
}

export interface AgentModelCatalog
{
  providers?: AgentModelProvider[]
  defaultModel: string
  defaultProviderId?: string
  defaultReasoningEffort?: string
  models: string[]
}

export interface AgentModelSelection
{
  providerId?: string
  reasoningEffort?: string
}

export type AgentMentionKind = 'session' | 'user' | 'room' | 'report'

export interface AgentMentionCandidate
{
  kind: AgentMentionKind
  id: string
  name: string
  streamerName?: string
  startedAtUtc?: string
  createdAtUtc?: string
}

export interface AgentMention
{
  kind: AgentMentionCandidate['kind']
  id: string
  start: number
  length: number
}

export interface AgentConversation
{
  id: string
  title: string
  presetId?: string | null
  accessRestricted?: boolean
  workerId?: string | null
  parentId?: string | null
  baseTurnId?: string | null
  createdAtUtc: string
  updatedAtUtc: string
}

export type AgentUserInputSubmission =
  | {kind: 'option'; optionIndex: number}
  | {kind: 'text'; text: string}
  | {kind: 'skip'}

export interface AgentUserInputAnswer
{
  kind: AgentUserInputSubmission['kind'] | 'cancelled'
  text?: string | null
  optionIndex?: number | null
}

export interface AgentUserInput
{
  question: string
  options?: {label: string; description?: string | null; recommended?: boolean}[] | null
  answer?: AgentUserInputAnswer | null
}

export interface AgentActivity
{
  id: string
  name: string
  draftOffset?: number
  arguments?: string | null
  output?: string | null
  state: string
  userInput?: AgentUserInput | null
}

export interface AgentTurn extends AgentModelSelection
{
  id: string
  question: string
  draft: string
  state: string
  activities: AgentActivity[]
  error?: string | null
  guidanceActivityCounts?: number[]
  guidanceMentions?: AgentMention[][]
  guidance: string[]
  guidanceOffsets?: number[]
  mentions?: AgentMention[]
  model?: string | null
  compactionCount?: number
  sharedCopy?: boolean
  resumeCount?: number
  legacyJson?: string | null
  createdAtUtc: string
  updatedAtUtc: string
}

export interface AgentArtifact
{
  id: string
  name: string
  contentType: string
  size: number
  turnId: string
}

export interface AgentConversationSnapshot
{
  conversation: AgentConversation
  turns: AgentTurn[]
  artifacts: AgentArtifact[]
  nextBefore?: string | null
}

export type AgentBranchMode = 'fork' | 'edit' | 'redo'

export function agentTurnActive(state: string): boolean
{
  return state === 'Queued' || state === 'Running' || state === 'AwaitingApproval' || state === 'AwaitingUserInput'
}

export function createAgentRequestId(): string
{
  return Array.from(crypto.getRandomValues(new Uint8Array(16)), b => b.toString(16).padStart(2, '0')).join('')
}

export interface AgentSharedTurn
{
  id: string
  question: string
  draft: string
  model: string
  state: string
  createdAtUtc: string
  mentions: AgentMention[]
  guidanceActivityCounts?: number[]
  guidanceMentions?: AgentMention[][]
  guidance: string[]
  guidanceOffsets: number[]
  activities: {name: string; state: string; draftOffset: number; userInput?: {
    question: string; answer?: Omit<AgentUserInputAnswer, 'optionIndex'> | null
  } | null}[]
  artifactIds: string[]
}

export interface AgentShareLink
{
  id: string
  token: string
  throughTurnId: string
  throughQuestion: string
  publishedAtUtc: string
  allowUnprivilegedView: boolean
}

export interface AgentSharePage
{
  id: string
  title: string
  publishedAtUtc: string
  revision: string
  canJoin: boolean
  turns: AgentSharedTurn[]
  files: Omit<AgentArtifact, 'turnId'>[]
  nextBefore?: string | null
}
