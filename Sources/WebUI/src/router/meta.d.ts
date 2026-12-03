import 'vue-router'
import type { RouteBreadcrumb } from './RouteBreadcrumb'

declare module 'vue-router'
{
  interface RouteMeta
  {
    admin?: boolean
    public?: boolean
    titleKey?: string
    fillViewport?: boolean
    permissions?: readonly string[]
    anyPermissionGroup?: readonly (readonly string[])[]
    anyPermission?: readonly string[]
    breadcrumbs?: readonly RouteBreadcrumb[]
  }
}
