import type { AiAnalysisJob } from './aiAnalysis'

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
}
