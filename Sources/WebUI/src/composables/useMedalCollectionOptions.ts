import { computed, onScopeDispose } from 'vue'
import { useI18n } from 'vue-i18n'
import { CollectionManagementAPI } from '@/apis/CollectionManagementAPI'
import { useContentResource } from './useContentResource'

export function useMedalCollectionOptions()
{
  const { t } = useI18n()
  const controller = new AbortController()
  const { data: accounts, loading: accountsLoading, error: accountsError, load: loadAccounts } = useContentResource(() => CollectionManagementAPI.accounts(controller.signal))
  const { data: workers, error: workersError, load: loadWorkers } = useContentResource(() => CollectionManagementAPI.workers(controller.signal))
  const validAccounts = computed(() => (accounts.value ?? []).filter(account => account.status === 'Valid')
    .map(account => ({ title: account.userName || account.id, value: account.id })))
  const capableWorkers = computed(() => (workers.value ?? []).filter(worker => worker.capabilities.audienceMedalExecutionVersion >= 1))

  function accountName(id?: string | null): string
  {
    if (!id) { return t('audienceMedals.noAccount') }
    const account = accounts.value?.find(item => item.id === id)
    const name = account?.userName || id
    if (!accounts.value || account?.status === 'Valid') { return name }
    return name + ' · ' + t(account?.status === 'Expired' ? 'components.status.expired' : 'components.status.unavailable')
  }

  function workerName(id?: string | null): string
  {
    return workers.value?.find(worker => worker.id === id)?.name || id || ''
  }

  onScopeDispose(() => controller.abort())
  return { accounts, accountsLoading, accountsError, loadAccounts, validAccounts, accountName,
    workers, workersError, loadWorkers, capableWorkers, workerName }
}
