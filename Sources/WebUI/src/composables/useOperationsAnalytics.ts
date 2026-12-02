import { computed, onScopeDispose, ref, shallowRef } from 'vue'
import { useI18n } from 'vue-i18n'
import { ApiError } from '@/apis/APIBase'
import { OperationsAnalyticsAPI } from '@/apis/OperationsAnalyticsAPI'
import type {
  OperationsAnalyticsQuery, OperationsAnalyticsReportState, OperationsAnalyticsReportStatus,
} from '@/models/operationsAnalytics'

const POLL_INTERVAL = 1800
const runningStates = new Set<OperationsAnalyticsReportState>(['WaitingForIndex', 'WaitingForWorker', 'Queued', 'Running'])

export function useOperationsAnalytics(preview = false)
{
  const { t } = useI18n()
  const status = shallowRef<OperationsAnalyticsReportStatus>()
  const id = ref('')
  const loading = ref(false)
  const error = ref('')
  const createError = ref('')
  const pending = computed(() => status.value !== undefined && runningStates.has(status.value.status))
  const report = computed(() => status.value?.report ?? undefined)
  let controller: AbortController | undefined
  let timer: ReturnType<typeof setTimeout> | undefined

  function stop(): void
  {
    controller?.abort()
    clearTimeout(timer)
  }

  function accept(next: OperationsAnalyticsReportStatus, signal: AbortSignal): void
  {
    if (signal.aborted)
    {
      return
    }
    id.value = next.id
    status.value = next
    if (runningStates.has(next.status))
    {
      timer = setTimeout(() => void poll(next.id, signal), POLL_INTERVAL)
    }
  }

  async function poll(reportId: string, signal: AbortSignal): Promise<void>
  {
    try
    {
      accept(await OperationsAnalyticsAPI.get(reportId, signal), signal)
    }
    catch (value)
    {
      if (!signal.aborted)
      {
        if (value instanceof ApiError && [401, 403, 404].includes(value.status))
        {
          status.value = undefined
        }
        if (preview && value instanceof ApiError && [401, 403, 404].includes(value.status))
        {
          error.value = t(value.status === 404 ? 'agentChat.operationsUnavailable' : 'agentChat.operationsDenied')
        }
        else { error.value = value instanceof Error ? value.message : t('operationsAnalytics.loadFailed') }
      }
    }
  }

  async function begin(reportId: string, scope?: OperationsAnalyticsQuery): Promise<boolean>
  {
    stop()
    controller = new AbortController()
    const { signal } = controller
    const sameReport = reportId && reportId === id.value
    if (!scope)
    {
      id.value = reportId
      if (!sameReport) { status.value = undefined }
    }
    createError.value = ''
    error.value = ''
    loading.value = true
    try
    {
      if (scope)
      {
        accept(await OperationsAnalyticsAPI.create(scope, signal), signal)
      }
      else
      {
        await poll(reportId, signal)
      }
      return !signal.aborted
    }
    catch (value)
    {
      if (!signal.aborted)
      {
        const message = value instanceof Error ? value.message : t('operationsAnalytics.loadFailed')
        if (scope) { createError.value = message }
        else { error.value = message }
        if (scope && status.value && runningStates.has(status.value.status))
        {
          const previousId = status.value.id
          timer = setTimeout(() => void poll(previousId, signal), POLL_INTERVAL)
        }
      }
      return false
    }
    finally
    {
      if (!signal.aborted)
      {
        loading.value = false
      }
    }
  }

  function clear(): void
  {
    stop()
    id.value = ''
    status.value = undefined
    error.value = ''
    createError.value = ''
    loading.value = false
  }

  onScopeDispose(stop)
  return {
    id, status, loading, error, createError, pending, report, clear,
    create: (scope: OperationsAnalyticsQuery) => begin('', scope),
    open: (reportId: string) => begin(reportId),
    refresh: () => id.value ? begin(id.value) : Promise.resolve(),
  }
}
