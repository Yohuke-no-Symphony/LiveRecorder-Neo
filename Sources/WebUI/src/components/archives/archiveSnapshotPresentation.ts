import { i18n } from '@/plugins/i18n'
import { formatNumber } from '@/utilities/format'

export function archiveMetricLabel(key: string): string
{
  const level = /^level(\d+)$/.exec(key)
  if (level) { return i18n.global.t('archiveData.metricLevel', { level: level[1] }) }
  const path = 'archiveData.metrics.' + key
  return i18n.global.te(path) ? i18n.global.t(path) : key
}

export function archiveStatusLabel(status: string): string
{
  const path = 'archiveData.states.' + status
  return i18n.global.te(path) ? i18n.global.t(path) : i18n.global.t('archiveData.states.Unknown')
}

export function archiveMetricValue(value?: number | null): string
{
  return value == null ? '—' : formatNumber(value, { maximumFractionDigits: 2 })
}
