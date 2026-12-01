import type { AiAnalysisJob } from './aiAnalysis'

export interface OperationsAiRoomAlias
{
  alias: string
  roomId: string
}

export interface OperationsAiEvidence
{
  id: string
  kind: 'Metrics' | 'Danmu' | 'LiveMarker' | 'Translation' | 'SuperChat'
  sourceId?: string
  offsetMs?: number
  amount?: number
  label: string
  text: string
}

export interface OperationsAiFinding
{
  category: 'Room' | 'Time' | 'Monetary' | 'Topic'
  summary: string
  evidenceIds: string[]
}

export interface OperationsAiResult
{
  overview: string
  limitations: string[]
  findings: OperationsAiFinding[]
}

export interface OperationsAiStatus
{
  enabled: boolean
  workerAvailable: boolean
  job?: AiAnalysisJob | null
  result?: OperationsAiResult | null
  evidence?: OperationsAiEvidence[] | null
  roomAliases?: OperationsAiRoomAlias[] | null
}

export type OperationsAiTurnState = 'Queued' | 'Running' | 'AwaitingReply' | 'Completed' | 'Failed' | 'Interrupted' | 'Cancelled'

export interface OperationsAiClarification
{
  id: string
  question: string
  options: string[]
}

export interface OperationsAiTurnReply
{
  clientReplyId: string
  clarificationId: string
  question: string
  reply: string
}

export interface OperationsAiActivity
{
  id: string
  tool: string
  state: 'Running' | 'Completed' | 'Failed'
  inputJson?: string | null
  outputJson?: string | null
  error?: string | null
}

export interface OperationsAiTurn
{
  id: string
  revision: number
  question: string
  replies: OperationsAiTurnReply[]
  state: OperationsAiTurnState
  draft: string
  answer?: { text: string; evidenceIds: string[] } | null
  clarification?: OperationsAiClarification | null
  evidence: OperationsAiEvidence[]
  activities: OperationsAiActivity[]
  roomAliases?: OperationsAiRoomAlias[] | null
  createdAtUtc: string
  finishedAtUtc?: string | null
  errorCode?: string | null
  cancelRequested: boolean
}

export interface OperationsAiTurnHistory
{
  enabled: boolean
  workerAvailable: boolean
  turns: OperationsAiTurn[]
  roomAliases: OperationsAiRoomAlias[]
  nextBefore?: string | null
}

export type OperationsAiTurnEvent =
  { kind: 'turn'; turn: OperationsAiTurn } | { kind: 'draft'; draft: string; revision: number }
