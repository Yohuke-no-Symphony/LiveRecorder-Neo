import type { AnalyticsRange } from '@/models/analyticsRange'
import type { RecordingSegment } from '@/models/media'

export function playableSessionRanges(segments: readonly Pick<RecordingSegment, 'startOffsetMs' | 'durationMs' | 'committedBytes'>[]): AnalyticsRange[]
{
  return segments.filter(segment => Number.isFinite(segment.startOffsetMs) && segment.startOffsetMs >= 0
    && Number.isFinite(segment.durationMs) && segment.durationMs > 0 && segment.committedBytes > 0
    && Number.isFinite(segment.startOffsetMs + segment.durationMs))
    .map(segment => ({fromMs: segment.startOffsetMs, toMs: segment.startOffsetMs + segment.durationMs}))
}

export function isPlayableOffset(offsetMs: number, ranges: readonly AnalyticsRange[]): boolean
{
  return Number.isFinite(offsetMs) && ranges.some(range => offsetMs >= range.fromMs && offsetMs < range.toMs)
}
