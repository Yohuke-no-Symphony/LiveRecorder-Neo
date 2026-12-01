import { computed, onScopeDispose, ref, shallowRef, watch, type Ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { ApiError } from '@/apis/APIBase'
import { OperationsAiAPI } from '@/apis/OperationsAiAPI'
import type { OperationsAiTurn, OperationsAiTurnHistory } from '@/models/operationsAi'
import { useAuthStore } from '@/stores/auth'

export const OPERATIONS_QUESTION_MAX_LENGTH = 4000

type ChatConnection = 'connecting' | 'connected' | 'reconnecting'

interface Submission
{
  id: string
  text: string
  clarificationId?: string
}

export function useOperationsAiChat(reportId: Ref<string>, opened: Ref<boolean>, selectedTurnId: Ref<string | undefined>,
  readOnlySnapshot: Ref<boolean>, onStale: () => void)
{
  const { t } = useI18n()
  const auth = useAuthStore()
  const ownerId = computed(() => auth.canViewOperationsAnalytics ? auth.user?.id : undefined)
  const history = shallowRef<OperationsAiTurnHistory>()
  const turns = shallowRef<OperationsAiTurn[]>([])
  const nextBefore = ref<string>()
  const loading = ref(false)
  const loadingOlder = ref(false)
  const action = ref<'send' | 'cancel'>()
  const connection = ref<ChatConnection>()
  const error = ref('')
  const input = ref('')
  const active = computed(() => turns.value.find(turn =>
    turn.state === 'Queued' || turn.state === 'Running' || turn.state === 'AwaitingReply'))
  const runningId = computed(() => active.value?.state !== 'AwaitingReply' ? active.value?.id : undefined)
  const clarification = computed(() => active.value?.state === 'AwaitingReply' ? active.value.clarification ?? undefined : undefined)
  const available = computed(() => history.value?.enabled === true && history.value.workerAvailable)
  const mayWrite = computed(() => Boolean(ownerId.value) && !readOnlySnapshot.value && auth.canGenerateOperationsAnalytics)
  const canCompose = computed(() => mayWrite.value && available.value && !loading.value &&
    (!active.value || (!!clarification.value && !active.value.cancelRequested)))
  const canCancel = computed(() => mayWrite.value && !!active.value && !active.value.cancelRequested)
  let reader: AbortController | undefined
  let writer: AbortController | undefined
  let stream: AbortController | undefined
  let retryTimer: ReturnType<typeof setTimeout> | undefined
  let submission: Submission | undefined

  function stopStream(): void
  {
    stream?.abort()
    clearTimeout(retryTimer)
    connection.value = undefined
  }

  function reset(): void
  {
    reader?.abort()
    writer?.abort()
    stopStream()
    history.value = undefined
    turns.value = []
    nextBefore.value = undefined
    loading.value = false
    loadingOlder.value = false
    action.value = undefined
    error.value = ''
    input.value = ''
    submission = undefined
  }

  function reportError(value: unknown, fallback: string): void
  {
    if (value instanceof ApiError && [401, 403].includes(value.status)) { reset() }
    error.value = value instanceof Error ? value.message : t('operationsChat.' + fallback)
    if (value instanceof ApiError && value.code === 'OPERATIONS_ANALYTICS_REPORT_STALE') { onStale() }
  }

  function mergeTurns(old: OperationsAiTurn[], updates: OperationsAiTurn[]): OperationsAiTurn[]
  {
    const byId = new Map(old.map(turn => [turn.id, turn]))
    for (const turn of updates)
    {
      if ((byId.get(turn.id)?.revision ?? -1) <= turn.revision) { byId.set(turn.id, turn) }
    }
    return [...byId.values()].sort((left, right) => left.createdAtUtc.localeCompare(right.createdAtUtc) || left.id.localeCompare(right.id))
  }

  function update(turn: OperationsAiTurn): void
  {
    const index = turns.value.findIndex(item => item.id === turn.id)
    if (index === -1) { turns.value = mergeTurns(turns.value, [turn]) }
    else if (turns.value[index]!.revision <= turn.revision)
    {
      const updated = turns.value.slice()
      updated[index] = turn
      turns.value = updated
    }
  }

  async function load(before?: string): Promise<void>
  {
    if (!opened.value || !ownerId.value || (before && (loading.value || loadingOlder.value))) { return }
    reader?.abort()
    reader = new AbortController()
    const { signal } = reader
    const key = reportId.value
    const wanted = selectedTurnId.value
    const previous = turns.value
    loading.value = !before
    loadingOlder.value = Boolean(before)
    error.value = ''
    try
    {
      const data = await OperationsAiAPI.turns(key, before, signal)
      if (signal.aborted) { return }
      history.value = data
      nextBefore.value = data.nextBefore ?? undefined
      turns.value = mergeTurns(data.turns, before ? turns.value : turns.value.filter(turn => !previous.includes(turn)))
      if (!before && wanted && !turns.value.some(turn => turn.id === wanted))
      {
        const turn = await OperationsAiAPI.turn(key, wanted, signal)
        if (!signal.aborted) { update(turn) }
      }
    }
    catch (value)
    {
      if (!signal.aborted) { reportError(value, 'loadFailed') }
    }
    finally
    {
      if (!signal.aborted)
      {
        loading.value = false
        loadingOlder.value = false
      }
    }
  }

  function follow(): void
  {
    stopStream()
    const id = runningId.value
    const key = reportId.value
    if (!id || !opened.value || !ownerId.value || loading.value) { return }
    stream = new AbortController()
    const { signal } = stream
    connection.value = 'connecting'
    void connect(1000)

    async function connect(backoff: number): Promise<void>
    {
      let nextDelay = backoff
      try
      {
        await OperationsAiAPI.watchTurn(key, id!, signal, event =>
        {
          if (signal.aborted) { return }
          connection.value = 'connected'
          nextDelay = 1000
          if (event.kind === 'turn')
          {
            if (event.turn.id === id) { update(event.turn) }
          }
          else
          {
            const turn = active.value
            if (turn && turn.id === id && event.revision >= turn.revision)
            {
              update({ ...turn, draft: event.draft, revision: event.revision })
            }
          }
        })
      }
      catch (value)
      {
        if (signal.aborted) { return }
        if (value instanceof ApiError && [400, 401, 403, 404, 409].includes(value.status))
        {
          connection.value = undefined
          reportError(value, 'loadFailed')
          return
        }
      }
      if (!signal.aborted && runningId.value === id)
      {
        connection.value = 'reconnecting'
        retryTimer = setTimeout(() => void connect(Math.min(nextDelay * 2, 8000)), nextDelay)
      }
    }
  }

  async function send(value = input.value): Promise<void>
  {
    const text = value.trim()
    if (!canCompose.value || action.value || !text || text.length > OPERATIONS_QUESTION_MAX_LENGTH) { return }
    const question = clarification.value
    const turnId = active.value?.id
    if (submission?.text !== text || submission.clarificationId !== question?.id)
    {
      const id = Array.from(crypto.getRandomValues(new Uint8Array(16)), byte => byte.toString(16).padStart(2, '0')).join('')
      submission = { id, text, clarificationId: question?.id }
    }
    const { id } = submission
    writer = new AbortController()
    const { signal } = writer
    const key = reportId.value
    action.value = 'send'
    error.value = ''
    try
    {
      const saved = question && turnId
        ? await OperationsAiAPI.reply(key, turnId, id, question.id, text, signal)
        : await OperationsAiAPI.ask(key, id, text, signal)
      if (!signal.aborted)
      {
        update(saved)
        input.value = ''
        submission = undefined
      }
    }
    catch (value)
    {
      if (!signal.aborted) { reportError(value, 'sendFailed') }
    }
    finally
    {
      if (!signal.aborted) { action.value = undefined }
    }
  }

  async function cancel(): Promise<void>
  {
    const turn = active.value
    if (!turn || !canCancel.value || action.value) { return }
    writer = new AbortController()
    const { signal } = writer
    const key = reportId.value
    action.value = 'cancel'
    error.value = ''
    try
    {
      await OperationsAiAPI.cancelTurn(key, turn.id, signal)
      if (signal.aborted || active.value?.id !== turn.id) { return }
      if (turn.state === 'AwaitingReply')
      {
        const result = await OperationsAiAPI.turn(key, turn.id, signal)
        if (!signal.aborted) { update(result) }
      }
      else
      {
        update({ ...active.value, cancelRequested: true })
      }
    }
    catch (value)
    {
      if (!signal.aborted) { reportError(value, 'cancelFailed') }
    }
    finally
    {
      if (!signal.aborted) { action.value = undefined }
    }
  }

  watch([reportId, ownerId], reset, { flush: 'sync' })
  watch([opened, reportId, ownerId, selectedTurnId], ([visible]) =>
  {
    if (visible) { void load() }
    else
    {
      reader?.abort()
      loading.value = false
      loadingOlder.value = false
    }
  }, { immediate: true })
  watch([opened, runningId, loading], follow, { immediate: true })
  onScopeDispose(reset)

  return { history, turns, nextBefore, loading, loadingOlder, action, connection, error, input, active, clarification,
    canCompose, canCancel, load, send, cancel, reconnect: follow }
}
