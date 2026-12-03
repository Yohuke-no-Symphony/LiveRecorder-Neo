import { onScopeDispose, shallowRef, toValue, watch, type MaybeRefOrGetter } from 'vue'
import { MediaAPI } from '@/apis/MediaAPI'
import type { AnalyticsRange } from '@/models/analyticsRange'
import { playableSessionRanges } from '@/utilities/playableSessionRanges'

export function useSessionPlayableRanges(sessionId: MaybeRefOrGetter<string | undefined>, available: MaybeRefOrGetter<boolean>,
  revision: MaybeRefOrGetter<unknown>)
{
  const ranges = shallowRef<AnalyticsRange[]>([])
  let controller: AbortController | undefined

  async function load(): Promise<void>
  {
    controller?.abort()
    ranges.value = []
    const id = toValue(sessionId)
    if (!id || !toValue(available)) { return }
    controller = new AbortController()
    const { signal } = controller
    try
    {
      const detail = await MediaAPI.session(id, signal)
      if (!signal.aborted) { ranges.value = playableSessionRanges(detail.segments) }
    }
    catch
    {
      if (!signal.aborted) { ranges.value = [] }
    }
  }

  watch([() => toValue(sessionId), () => toValue(available), () => toValue(revision)], () => void load(), { immediate: true })
  onScopeDispose(() => controller?.abort())
  return ranges
}
