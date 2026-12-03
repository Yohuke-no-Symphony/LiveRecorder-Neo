export interface PlaybackEventTarget {
  sequence: number
  revision: number
  offsetMs: number
}

function integer(value: unknown): number | undefined {
  if (typeof value !== 'string' || !/^\d+$/u.test(value)) return undefined
  const result = Number(value)
  return Number.isSafeInteger(result) ? result : undefined
}

export function playbackEventTarget(query: Record<string, unknown>): PlaybackEventTarget | undefined {
  const sequence = integer(query.event)
  const revision = integer(query.revision)
  const offsetMs = integer(query.at)
  if (sequence === undefined || revision === undefined || offsetMs === undefined) return undefined
  return {sequence, revision, offsetMs}
}

export function isPlaybackLink(value: unknown): boolean {
  if (typeof value !== 'string') return false
  const match = /^\/sessions\/((?:[\w.~-]|%[\da-fA-F]{2})+)\?at=(\d+)(?:&event=(\d+)&revision=(\d+))?$/u.exec(value)
  if (!match || match[0] !== value || integer(match[2]) === undefined) return false
  if (!isLinkId(match[1]!)) return false
  return match[3] === undefined || integer(match[3]) !== undefined && integer(match[4]) !== undefined
}

export function isArchiveEvidenceLink(value: unknown): boolean {
  if (typeof value !== 'string') return false
  const match = /^\/archives\/live\/((?:[\w.~-]|%[\da-fA-F]{2})+)\?at=(\d+)(?:&event=(\d+))?$/u.exec(value)
  return !!match && match[0] === value && isLinkId(match[1]!) && integer(match[2]) !== undefined &&
    (match[3] === undefined || integer(match[3]) !== undefined)
}

export function isPlatformArchiveLink(value: unknown): boolean {
  if (typeof value !== 'string') return false
  const match = /^\/archives\/streamers\/((?:[\w.~-]|%[\da-fA-F]{2}){1,384})\/(audience|guards|videos)$/u.exec(value)
  return !!match && match[0] === value && isLinkId(match[1]!)
}

function isLinkId(id: string): boolean {
  try {
    const decoded = decodeURIComponent(id)
    return !['.', '..'].includes(decoded) && !/[\/\\]/u.test(decoded)
  } catch {
    return false
  }
}
