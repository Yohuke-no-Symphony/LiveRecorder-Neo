import type { shellZh } from '@/localization/messages/shell'
import type { archivesZh } from '@/localization/messages/archives'

export interface RouteBreadcrumb
{
  titleKey: `shell.nav.${keyof typeof shellZh.nav}` | `archives.${keyof typeof archivesZh}`
  to?: string
}
