import { computed, onScopeDispose, ref, shallowRef } from 'vue'
import { useI18n } from 'vue-i18n'
import { ApiError } from '@/apis/APIBase'
import { OperationsAnalyticsAPI } from '@/apis/OperationsAnalyticsAPI'
import type {
  OperationsAnalyticsQuery, OperationsAnalyticsReportState, OperationsAnalyticsReportStatus,
} from '@/models/operationsAnalytics'

const POLL_INTERVAL = 1800
const runningStates = new Set<OperationsAnalyticsReportState>(['WaitingForIndex', 'WaitingForWorker', 'Queued', 'Running'])

export function useOperationsAnalytics()
{
  const { t } = useI18n()
  const status = shallowRef<OperationsAnalyticsReportStatus>()
  const id = ref('')
  const loading = ref(false)
  const error = ref('')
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
        error.value = value instanceof Error ? value.message : t('operationsAnalytics.loadFailed')
      }
    }
  }

  async function begin(reportId: string, scope?: OperationsAnalyticsQuery): Promise<void>
  {
    stop()
    controller = new AbortController()
    const { signal } = controller
    const sameReport = reportId && reportId === id.value
    id.value = reportId
    if (!sameReport)
    {
      status.value = undefined
    }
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
    }
    catch (value)
    {
      if (!signal.aborted)
      {
        error.value = value instanceof Error ? value.message : t('operationsAnalytics.loadFailed')
      }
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
    loading.value = false
  }

  onScopeDispose(stop)
  return {
    id, status, loading, error, pending, report, clear,
    create: (scope: OperationsAnalyticsQuery) => begin('', scope),
    open: (reportId: string) => begin(reportId),
    refresh: () => id.value ? begin(id.value) : Promise.resolve(),
  }
}
