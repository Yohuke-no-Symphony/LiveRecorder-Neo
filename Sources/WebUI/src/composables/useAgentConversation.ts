import { computed, onScopeDispose, ref, shallowRef, watch, type Ref } from 'vue'
import { AgentAPI } from '@/apis/AgentAPI'
import { ApiError } from '@/apis/APIBase'
import { agentTurnActive, type AgentArtifact, type AgentConversation, type AgentConversationSnapshot, type AgentTurn } from '@/models/agentChat'

function byDate<T extends {id: string; updatedAtUtc: string}>(previous: T[], changes: T[]): T[]
{
  const byId = new Map(previous.map(item => [item.id, item]))
  for (const item of changes)
  {
    const saved = byId.get(item.id)
    if (!saved || saved.updatedAtUtc <= item.updatedAtUtc) { byId.set(item.id, item) }
  }
  return [...byId.values()]
}

export function useAgentConversation(owner: Ref<string | undefined>, id: Ref<string | undefined>, deletingId: Ref<string | undefined>)
{
  const conversations = shallowRef<AgentConversation[]>([])
  const nextHistory = ref<string | null>()
  const historyBusy = ref(false)
  const historyError = ref('')
  const conversation = shallowRef<AgentConversation>()
  const turns = shallowRef<AgentTurn[]>([])
  const artifacts = shallowRef<AgentArtifact[]>([])
  const nextBefore = ref<string | null>()
  const loading = ref(false)
  const loadingOlder = ref(false)
  const error = ref('')
  const reconnecting = ref(false)
  const active = computed(() => turns.value.find(turn => agentTurnActive(turn.state)))
  const deletedDuringHistoryLoad = new Set<string>()
  let historyReader: AbortController | undefined
  let reader: AbortController | undefined
  let stream: AbortController | undefined
  let retry: ReturnType<typeof setTimeout> | undefined
  let paged = false
  let created: {account: string; chat: AgentConversation} | undefined

  async function openCreated(chat: AgentConversation, navigate: () => Promise<unknown>): Promise<void>
  {
    if (!owner.value) { return }
    const handoff = {account: owner.value, chat}
    created = handoff
    remember(chat)
    try { await navigate() }
    finally { if (created === handoff) { created = undefined } }
  }

  function acceptTurn(key: string, turn: AgentTurn): void
  {
    if (!conversation.value || conversation.value.id !== key) { return }
    apply({conversation: conversation.value, turns: [turn], artifacts: [], nextBefore: nextBefore.value})
    if (!stream || stream.signal.aborted) { follow(key) }
  }

  function remember(item: AgentConversation): void
  {
    conversations.value = byDate(conversations.value, [item]).sort((a, b) => b.updatedAtUtc.localeCompare(a.updatedAtUtc) || b.id.localeCompare(a.id))
  }

  function forget(key: string): void
  {
    conversations.value = conversations.value.filter(item => item.id !== key)
    if (historyBusy.value) { deletedDuringHistoryLoad.add(key) }
  }

  async function loadHistory(older = false): Promise<void>
  {
    if (!owner.value || (older && (!nextHistory.value || historyBusy.value))) { return }
    historyReader?.abort()
    historyReader = new AbortController()
    const {signal} = historyReader
    const knownIds = new Set(conversations.value.map(item => item.id))
    deletedDuringHistoryLoad.clear()
    historyBusy.value = true
    historyError.value = ''
    try
    {
      const page = await AgentAPI.list(older ? nextHistory.value! : undefined, signal)
      if (signal.aborted) { return }
      const retained = older ? conversations.value : conversations.value.filter(item => !knownIds.has(item.id))
      const items = page.items.filter(item => !deletedDuringHistoryLoad.has(item.id))
      conversations.value = byDate(retained, items).sort((a, b) => b.updatedAtUtc.localeCompare(a.updatedAtUtc) || b.id.localeCompare(a.id))
      nextHistory.value = page.nextBefore
    }
    catch (reason) { if (!signal.aborted) { historyError.value = String(reason instanceof Error ? reason.message : reason) } }
    finally { if (!signal.aborted) { historyBusy.value = false } }
  }

  function apply(snapshot: AgentConversationSnapshot, page = false): void
  {
    if (snapshot.conversation.id !== id.value) { return }
    if (!conversation.value || conversation.value.updatedAtUtc <= snapshot.conversation.updatedAtUtc)
    {
      conversation.value = snapshot.conversation
      remember(snapshot.conversation)
    }
    turns.value = byDate(turns.value, snapshot.turns).sort((a, b) => a.createdAtUtc.localeCompare(b.createdAtUtc) || a.id.localeCompare(b.id))
    const files = new Map(artifacts.value.map(file => [file.id, file]))
    for (const file of snapshot.artifacts) { files.set(file.id, file) }
    artifacts.value = [...files.values()]
    if (page || !paged) { nextBefore.value = snapshot.nextBefore }
    if (page) { paged = true }
  }

  function stop(): void
  {
    reader?.abort()
    stream?.abort()
    clearTimeout(retry)
  }

  function closeIfUnavailable(reason: unknown): boolean
  {
    if (!(reason instanceof ApiError) || ![401, 403, 404].includes(reason.status)) { return false }
    stop()
    conversation.value = undefined
    turns.value = []
    artifacts.value = []
    nextBefore.value = undefined
    paged = false
    loading.value = loadingOlder.value = reconnecting.value = false
    error.value = reason.message
    return true
  }

  function follow(key: string): void
  {
    if (key !== id.value || key === deletingId.value || !owner.value) { return }
    stream?.abort()
    clearTimeout(retry)
    stream = new AbortController()
    const {signal} = stream
    async function connect(delay: number): Promise<void>
    {
      let failure: unknown
      try
      {
        const current = active.value
        const watchTurnId = current?.activities.some(activity => activity.userInput) ? current.id : undefined
        await AgentAPI.watch(key, signal, snapshot =>
        {
          if (!signal.aborted) { reconnecting.value = false; apply(snapshot) }
        }, watchTurnId)
      }
      catch (reason) { failure = reason }
      if (signal.aborted) { return }
      if (failure instanceof ApiError && failure.status === 404)
      {
        try
        {
          const snapshot = await AgentAPI.read(key, undefined, signal)
          if (signal.aborted) { return }
          apply(snapshot)
          failure = undefined
        }
        catch (reason) { failure = reason }
      }
      if (signal.aborted || closeIfUnavailable(failure)) { return }
      reconnecting.value = true
      retry = setTimeout(() => { void connect(Math.min(delay * 2, 8000)) }, delay)
    }
    void connect(600)
  }

  async function load(older = false): Promise<void>
  {
    const key = id.value
    if (!key || key === deletingId.value || !owner.value || (older && (!nextBefore.value || loadingOlder.value || loading.value))) { return }
    reader?.abort()
    reader = new AbortController()
    const {signal} = reader
    loading.value = !older && !conversation.value
    loadingOlder.value = older
    error.value = ''
    try
    {
      const snapshot = await AgentAPI.read(key, older ? nextBefore.value! : undefined, signal)
      if (signal.aborted) { return }
      apply(snapshot, older)
      if (!older) { follow(key) }
    }
    catch (reason)
    {
      if (!signal.aborted && !closeIfUnavailable(reason))
      {
        error.value = reason instanceof Error ? reason.message : String(reason)
      }
    }
    finally { if (!signal.aborted) { loading.value = loadingOlder.value = false } }
  }

  watch(deletingId, (key, previous) =>
  {
    if (key && key === id.value)
    {
      stop()
      reconnecting.value = false
    }
    else if (previous && previous === id.value) { void load() }
  }, {flush: 'sync'})

  watch(owner, () =>
  {
    historyReader?.abort()
    conversations.value = []
    nextHistory.value = undefined
    historyBusy.value = false
    historyError.value = ''
    if (owner.value) { void loadHistory() }
  }, {immediate: true, flush: 'sync'})

  watch([owner, id], () =>
  {
    stop()
    conversation.value = undefined
    turns.value = []
    artifacts.value = []
    paged = false
    nextBefore.value = undefined
    error.value = ''
    reconnecting.value = loading.value = loadingOlder.value = false
    const handoff = created
    created = undefined
    if (handoff && handoff.account === owner.value && handoff.chat.id === id.value)
    {
      conversation.value = handoff.chat
    }
    else if (owner.value && id.value) { void load() }
  }, {immediate: true, flush: 'sync'})
  onScopeDispose(() => { historyReader?.abort(); stop() })
  return { conversations, nextHistory, historyBusy, historyError, conversation, turns, artifacts, nextBefore, loading, loadingOlder,
    error, reconnecting, active, load, loadHistory, remember, forget, openCreated, acceptTurn }
}
