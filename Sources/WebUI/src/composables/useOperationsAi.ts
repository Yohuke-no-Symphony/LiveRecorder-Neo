import { computed, onScopeDispose, ref, shallowRef, watch, type Ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { ApiError } from '@/apis/APIBase'
import { OperationsAiAPI } from '@/apis/OperationsAiAPI'
import type { OperationsAiStatus } from '@/models/operationsAi'
import { useAuthStore } from '@/stores/auth'

const POLL_INTERVAL = 1800
const STALE_CODES = new Set(['OPERATIONS_ANALYTICS_REPORT_STALE', 'OPERATIONS_ANALYTICS_REPORT_UNAVAILABLE'])

export function useOperationsAi(reportId: Ref<string>, subject: Ref<string | null | undefined>, requestedJob: Ref<string | undefined>,
  onStale: () => void, readOnlySnapshot?: Ref<boolean>)
{
  const { t } = useI18n()
  const auth = useAuthStore()
  const status = shallowRef<OperationsAiStatus>()
  const error = ref('')
  const loading = ref(false)
  const action = ref<'generate' | 'cancel'>()
  let current: AbortController | undefined
  let timer: ReturnType<typeof setTimeout> | undefined
  const job = computed(() => status.value?.job ?? undefined)
  const running = computed(() => job.value?.state === 'Queued' || job.value?.state === 'Running')
  const hasTarget = computed(() => subject.value !== null || Boolean(requestedJob.value))
  const canGenerate = computed(() => hasTarget.value && !requestedJob.value && !readOnlySnapshot?.value && auth.canGenerateOperationsAnalytics && status.value?.enabled === true
    && status.value.workerAvailable && !running.value && !loading.value && !action.value)
  const canCancel = computed(() => auth.canGenerateOperationsAnalytics && running.value && !job.value?.cancelRequested)

  function stop(): void
  {
    current?.abort()
    clearTimeout(timer)
  }

  function apply(value: OperationsAiStatus, key: string, signal: AbortSignal): void
  {
    if (signal.aborted)
    {
      return
    }
    status.value = value
    const active = value.job
    if (active && (active.state === 'Queued' || active.state === 'Running'))
    {
      timer = setTimeout(() => void poll(key, active.id, signal), POLL_INTERVAL)
    }
  }

  function reportError(value: unknown, signal: AbortSignal): void
  {
    if (!signal.aborted)
    {
      error.value = value instanceof Error ? value.message : t('replay.aiLoadFailed')
      if (value instanceof ApiError && value.code && STALE_CODES.has(value.code))
      {
        onStale()
      }
    }
  }

  async function poll(key: string, jobId: string, signal: AbortSignal): Promise<void>
  {
    try
    {
      apply(await OperationsAiAPI.job(key, jobId, signal), key, signal)
    }
    catch (value)
    {
      reportError(value, signal)
    }
  }

  async function run(
    mode: 'status' | 'generate' | 'cancel', load: (key: string, uid: string | undefined, signal: AbortSignal) => Promise<OperationsAiStatus>,
  ): Promise<void>
  {
    stop()
    current = new AbortController()
    const { signal } = current
    const key = reportId.value
    const uid = subject.value ?? undefined
    error.value = ''
    loading.value = mode === 'status'
    action.value = mode === 'status' ? undefined : mode
    try
    {
      apply(await load(key, uid, signal), key, signal)
    }
    catch (value)
    {
      reportError(value, signal)
      const active = job.value
      if (mode === 'cancel' && running.value && active && !signal.aborted)
      {
        timer = setTimeout(() => void poll(key, active.id, signal), POLL_INTERVAL)
      }
    }
    finally
    {
      if (!signal.aborted)
      {
        action.value = undefined
        loading.value = false
      }
    }
  }

  function refresh(): Promise<void>
  {
    if (!hasTarget.value)
    {
      stop()
      error.value = ''
      loading.value = false
      action.value = undefined
      return Promise.resolve()
    }
    const specific = requestedJob.value
    return run('status', specific ? (key, _uid, signal) => OperationsAiAPI.job(key, specific, signal) : OperationsAiAPI.status)
  }

  function generate(): Promise<void>
  {
    const force = Boolean(status.value?.result || job.value)
    return canGenerate.value ? run('generate', (key, uid, signal) => OperationsAiAPI.generate(key, uid, force, signal)) : Promise.resolve()
  }

  function cancel(): Promise<void>
  {
    const id = job.value?.id
    return id && canCancel.value && !action.value
      ? run('cancel', async (key, _uid, signal) => await OperationsAiAPI.cancel(key, id, signal) ?? OperationsAiAPI.job(key, id, signal))
      : Promise.resolve()
  }

  watch([reportId, subject, requestedJob], () =>
  {
    status.value = undefined
    void refresh()
  }, { immediate: true, flush: 'sync' })
  onScopeDispose(stop)
  return { status, job, running, loading, action, error, hasTarget, canGenerate, canCancel, refresh, generate, cancel }
}
