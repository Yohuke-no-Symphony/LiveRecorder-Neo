import { onScopeDispose, ref, shallowRef, watch } from 'vue'
import { MediaAPI } from '@/apis/MediaAPI'
import type { BroadcastSession } from '@/models/media'
import { i18n } from '@/plugins/i18n'
import { usePolling } from './usePolling'

const PAGE_SIZE = 50

export function useSessionPages(parameters: () => { streamerId?: string; search?: string })
{
  return usePagedSessions(parameters, MediaAPI.sessions)
}

export function usePagedSessions<T extends { id: string }>(parameters: () => { streamerId?: string; search?: string },
  fetchSessions: (streamerId?: string, search?: string, before?: string, take?: number) => Promise<T[]>)
{
  const sessions = shallowRef<T[]>([])
  const ready = ref(false)
  const loading = ref(false)
  const loadingMore = ref(false)
  const hasMore = ref(false)
  const error = ref('')
  const removedIds = new Set<string>()
  let cursor: string | undefined
  let generation = 0
  let retentionRevision = 0
  let refreshingGeneration: number | undefined
  let retryRequest = reload

  function merge(first: T[], second: T[]): T[]
  {
    const ids = new Set<string>()
    return [...first, ...second].filter(session =>
    {
      if (ids.has(session.id) || removedIds.has(session.id)) { return false }
      ids.add(session.id)
      return true
    })
  }

  async function fetchPage(before?: string): Promise<T[]>
  {
    const { streamerId, search } = parameters()
    return await fetchSessions(streamerId, search || undefined, before, PAGE_SIZE)
  }

  async function reload(): Promise<void>
  {
    const operation = ++generation
    removedIds.clear()
    sessions.value = []
    ready.value = false
    cursor = undefined
    hasMore.value = false
    loadingMore.value = false
    loading.value = true
    error.value = ''
    try
    {
      const page = await fetchPage()
      if (operation !== generation) { return }
      sessions.value = merge(page, [])
      ready.value = true
      cursor = page.at(-1)?.id
      hasMore.value = page.length === PAGE_SIZE
    }
    catch (value)
    {
      if (operation === generation)
      {
        retryRequest = reload
        error.value = value instanceof Error ? value.message : i18n.global.t('components.library.loadFailed')
      }
    }
    finally
    {
      if (operation === generation) { loading.value = false }
    }
  }

  async function loadMore(): Promise<void>
  {
    if (!hasMore.value || loading.value || loadingMore.value || refreshingGeneration === generation) { return }
    const operation = generation
    loadingMore.value = true
    error.value = ''
    try
    {
      const page = await fetchPage(cursor)
      if (operation !== generation) { return }
      sessions.value = merge(sessions.value, page)
      cursor = page.at(-1)?.id ?? cursor
      hasMore.value = page.length === PAGE_SIZE
    }
    catch (value)
    {
      if (operation === generation)
      {
        retryRequest = loadMore
        error.value = value instanceof Error ? value.message : i18n.global.t('components.library.loadFailed')
      }
    }
    finally
    {
      if (operation === generation) { loadingMore.value = false }
    }
  }

  async function refresh(): Promise<void>
  {
    if (loading.value || loadingMore.value || refreshingGeneration === generation) { return }
    if (!ready.value) { await reload(); return }
    const operation = generation
    const retentionAtStart = retentionRevision
    const existingIds = new Set(sessions.value.map(session => session.id))
    const collected: T[] = []
    let before: string | undefined
    refreshingGeneration = operation
    try
    {
      while (true)
      {
        const page = await fetchPage(before)
        if (operation !== generation || retentionAtStart !== retentionRevision) { return }
        collected.push(...page)
        if (page.length < PAGE_SIZE || !existingIds.size)
        {
          sessions.value = merge(collected, [])
          cursor = page.at(-1)?.id ?? collected.at(-1)?.id
          hasMore.value = page.length === PAGE_SIZE
          break
        }
        if (page.some(session => existingIds.has(session.id)))
        {
          sessions.value = merge(collected, sessions.value)
          break
        }
        const next = page.at(-1)?.id
        if (!next || next === before) { throw new Error(i18n.global.t('components.library.invalidPage')) }
        before = next
      }
      error.value = ''
    }
    catch (value)
    {
      if (operation === generation && retentionAtStart === retentionRevision)
      {
        retryRequest = refresh
        error.value = value instanceof Error ? value.message : i18n.global.t('components.library.refreshFailed')
      }
    }
    finally
    {
      if (refreshingGeneration === operation) { refreshingGeneration = undefined }
    }
  }

  function updateSessionRetention(updated: BroadcastSession): void
  {
    retentionRevision++
    sessions.value = sessions.value.map(session => session.id === updated.id
      ? { ...session, isPermanent: updated.isPermanent, retentionStartedAtUtc: updated.retentionStartedAtUtc, expiresAtUtc: updated.expiresAtUtc }
      : session)
  }

  function removeSessions(ids: readonly string[]): void
  {
    ids.forEach(id => removedIds.add(id))
    sessions.value = sessions.value.filter(session => !removedIds.has(session.id))
  }

  watch(() => [parameters().streamerId, parameters().search], () => { void reload() }, { immediate: true })
  usePolling(refresh, 15000, false)
  onScopeDispose(() => { generation++ })
  return { sessions, ready, loading, loadingMore, hasMore, error, reload, retry: () => retryRequest(), loadMore, refresh, removeSessions, updateSessionRetention }
}
