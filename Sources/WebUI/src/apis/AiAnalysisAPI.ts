import { post, request } from './APIBase'
import type { AiAnalysisJob, AiAnalysisStatus } from '@/models/aiAnalysis'

export const AiAnalysisAPI = {
  liveMarkerStatus: (sessionId: string, signal?: AbortSignal) => request<AiAnalysisStatus>(`sessions/${encodeURIComponent(sessionId)}/ai-live-markers`, { signal }),
  generateLiveMarkers: (sessionId: string, force = false) => post<AiAnalysisJob>(`sessions/${encodeURIComponent(sessionId)}/ai-live-markers`, { force }),
  cancel: (jobId: string) => post<void>(`ai/jobs/${encodeURIComponent(jobId)}/cancel`),
}
