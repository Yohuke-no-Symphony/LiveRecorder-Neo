export function liveMarkerLocation(sessionId: string, fileId?: string | null)
{
  return { path: `/sessions/${encodeURIComponent(sessionId)}`, query: { panel: 'markers', ...(fileId ? { liveMarkerFileId: fileId } : {}) } }
}
