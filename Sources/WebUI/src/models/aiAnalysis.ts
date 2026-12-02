import type { TaskStage } from './taskHistory'

export type AiJobState = 'Queued' | 'Running' | 'Completed' | 'Partial' | 'Cancelled' | 'Interrupted' | 'Failed'
export interface AiAnalysisJob
{
  id: string
  sessionId: string
  title: string
  cancelRequested: boolean
  purpose?: 'LiveMarkers'
  liveMarkerFileId?: string | null
  state: AiJobState
  progress: number
  phase?: 'Preparing' | 'Analyzing' | 'Summarizing' | 'Publishing' | 'Completed'
  totalSegments?: number
  completedSegments?: number
  currentSegment?: number | null
  currentSegmentStartMs?: number | null
  currentSegmentEndMs?: number | null
  contextCompactions?: number
  progressRecoveries?: number
  requestRetries?: number
  workerId?: string | null
  attempt?: number
  stages?: TaskStage[]
  promptTokens: number
  completionTokens: number
  estimatedTokens: number
  tokenBudget: number
  modelRequests: number
  toolCalls: number
  errorCode: string | null
  error?: string | null
  createdAtUtc: string
  finishedAtUtc: string | null
}

export interface AiAnalysisStatus
{
  enabled: boolean
  canGenerate: boolean
  currentJob: AiAnalysisJob | null
  latestCompleted: {jobId:string} | null
  latestPartial: {jobId:string} | null
  stale: boolean
  latestCompletedStale?: boolean
  latestPartialStale?: boolean
}
