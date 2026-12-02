import { computed, onScopeDispose, ref, toValue, watch, type MaybeRefOrGetter } from 'vue'
import { useI18n } from 'vue-i18n'
import { AiAnalysisAPI } from '@/apis/AiAnalysisAPI'
import { ApiError } from '@/apis/APIBase'
import type { AiAnalysisStatus } from '@/models/aiAnalysis'
import {useAuthStore} from '@/stores/auth'

export function useAiLiveMarkers(sessionId: MaybeRefOrGetter<string>, ended: MaybeRefOrGetter<boolean>, active: MaybeRefOrGetter<boolean> = true)
{
  const { t } = useI18n()
  const auth = useAuthStore()
  const scope = computed(() => JSON.stringify([auth.user?.id, auth.user?.role, auth.user?.status, [...(auth.user?.permissions ?? [])].sort()]))
  const visible = computed(() => auth.canViewRecordings && toValue(active))
  const status = ref<AiAnalysisStatus>()
  const loading = ref(false)
  const busy = ref(false)
  const initiatedJobId = ref('')
  const loadError = ref('')
  const actionError = ref('')
  const error = computed(() => actionError.value || loadError.value)
  const job = computed(() => status.value?.currentJob)
  const running = computed(() => job.value?.state === 'Queued' || job.value?.state === 'Running')
  const hasResult = computed(() => Boolean(status.value?.latestCompleted || status.value?.latestPartial || job.value))
  const allowed = computed(() => auth.canGenerateLiveMarkers && visible.value)
  const canGenerate = computed(() => Boolean(status.value?.enabled && status.value.canGenerate) && allowed.value)
  const canStart = computed(() => canGenerate.value && toValue(ended) && !busy.value && !loading.value && !running.value)
  const canCancel = computed(() => Boolean(status.value?.canGenerate) && allowed.value && running.value && !busy.value && !job.value?.cancelRequested && job.value?.phase !== 'Publishing')
  let contextRevision = 0
  let requestRevision = 0
  let controller: AbortController | undefined
  let timer: ReturnType<typeof setTimeout> | undefined
  let disposed = false

  function stopReading(): void
  {
    requestRevision++
    clearTimeout(timer)
    controller?.abort()
    controller = undefined
  }

  function isCurrent(context: number): boolean
  {
    return !disposed && context === contextRevision
  }

  async function refresh(): Promise<void>
  {
    const id = toValue(sessionId)
    if (!id || disposed || busy.value || !visible.value)
    {
      return
    }
    stopReading()
    const context = contextRevision
    const request = requestRevision
    controller = new AbortController()
    loading.value = !status.value
    loadError.value = ''
    try
    {
      const value = await AiAnalysisAPI.liveMarkerStatus(id, controller.signal)
      if (isCurrent(context) && request === requestRevision)
      {
        status.value = value
      }
    }
    catch (value)
    {
      if (isCurrent(context) && request === requestRevision && !(value instanceof DOMException && value.name === 'AbortError'))
      {
        if (value instanceof ApiError && [401, 403, 404].includes(value.status))
        {
          status.value = undefined
        }
        loadError.value = value instanceof Error ? value.message : t('liveMarkers.loadFailed')
      }
    }
    finally
    {
      if (isCurrent(context) && request === requestRevision)
      {
        controller = undefined
        loading.value = false
        if (visible.value && running.value)
        {
          timer = setTimeout(() => void refresh(), 3000)
        }
      }
    }
  }

  async function generate(): Promise<void>
  {
    if (!canStart.value)
    {
      return
    }
    const id = toValue(sessionId)
    const context = contextRevision
    const force = hasResult.value
    stopReading()
    busy.value = true
    actionError.value = ''
    try
    {
      const value = await AiAnalysisAPI.generateLiveMarkers(id, force)
      if (isCurrent(context))
      {
        initiatedJobId.value = value.id
        if (status.value)
        {
          status.value.currentJob = value
        }
      }
    }
    catch (value)
    {
      if (isCurrent(context))
      {
        actionError.value = value instanceof Error ? value.message : t('liveMarkers.aiFailed')
      }
    }
    finally
    {
      if (isCurrent(context))
      {
        busy.value = false
        await refresh()
      }
    }
  }

  async function cancel(): Promise<void>
  {
    if (!canCancel.value || !job.value)
    {
      return
    }
    const jobId = job.value.id
    const context = contextRevision
    stopReading()
    busy.value = true
    actionError.value = ''
    try
    {
      await AiAnalysisAPI.cancel(jobId)
    }
    catch (value)
    {
      if (isCurrent(context))
      {
        actionError.value = value instanceof Error ? value.message : t('liveMarkers.aiFailed')
      }
    }
    finally
    {
      if (isCurrent(context))
      {
        busy.value = false
        await refresh()
      }
    }
  }

  async function retry(): Promise<void>
  {
    actionError.value = ''
    await refresh()
  }

  watch([() => toValue(sessionId), scope], () =>
  {
    contextRevision++
    stopReading()
    status.value = undefined
    loading.value = false
    busy.value = false
    initiatedJobId.value = ''
    loadError.value = ''
    actionError.value = ''
    void refresh()
  }, { immediate: true, flush: 'sync' })

  watch(visible, active =>
  {
    if (active === false)
    {
      clearTimeout(timer)
    }
    else if (!controller && (!status.value || running.value))
    {
      void refresh()
    }
  }, { flush: 'sync' })

  onScopeDispose(() =>
  {
    disposed = true
    contextRevision++
    stopReading()
  })

  return { status, loading, busy, error, initiatedJobId, job, canGenerate, canStart, canCancel, scope, refresh: retry, generate, cancel }
}
