import { onScopeDispose, ref } from 'vue'
import { i18n } from '@/plugins/i18n'

export function useContentResource<T, A extends unknown[]>(read: (...args: A) => Promise<T>)
{
  const data = ref<T>()
  const loading = ref(false)
  const error = ref('')
  let pending: Promise<void> | undefined
  let disposed = false

  async function readData(args: A): Promise<void>
  {
    const previous = data.value
    loading.value = true
    error.value = ''
    try
    {
      const result = await read(...args)
      if (!disposed && data.value === previous) { data.value = result }
    }
    catch (cause)
    {
      if (!disposed && data.value === previous) { error.value = cause instanceof Error ? cause.message : i18n.global.t('components.common.operationFailed') }
    }
    finally
    {
      loading.value = false
    }
  }

  function load(...args: A): Promise<void>
  {
    if (disposed) { return Promise.resolve() }
    pending ??= readData(args).finally(() => { pending = undefined })
    return pending
  }

  onScopeDispose(() => { disposed = true })
  return { data, loading, error, load }
}
