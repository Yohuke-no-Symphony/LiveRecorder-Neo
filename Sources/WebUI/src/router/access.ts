import type { RouteLocationNormalized, RouteLocationRaw, RouteMeta, Router } from 'vue-router'
import type { useAuthStore } from '@/stores/auth'

export function canAccessRoute(meta: RouteMeta, auth: ReturnType<typeof useAuthStore>): boolean
{
  return (!meta.admin || auth.isAdmin)
    && (!meta.permissions || meta.permissions.every(auth.hasPermission))
    && (!meta.anyPermissionGroup || meta.anyPermissionGroup.some(group => group.every(auth.hasPermission)))
    && (!meta.anyPermission || meta.anyPermission.some(auth.hasPermission))
}

export function sessionRedirect(route: RouteLocationNormalized, auth: ReturnType<typeof useAuthStore>): RouteLocationRaw | undefined
{
  if (!auth.installed && route.path !== '/setup') { return '/setup' }
  if (auth.installed && route.path === '/setup') { return auth.hasAccess ? auth.homePath : '/login' }
  if (!route.meta.public && !auth.user) { return { path: '/login', query: { returnTo: route.fullPath } } }
  if (!route.meta.public && !auth.hasAccess) { return '/access' }
  if (!canAccessRoute(route.meta, auth)) { return auth.homePath }
  if (route.path === '/login' && auth.user) { return auth.hasAccess ? auth.homePath : '/access' }
}

export async function refreshRouteSession(router: Router, auth: ReturnType<typeof useAuthStore>): Promise<void>
{
  const session = auth.sessionGeneration
  try
  {
    await auth.refresh()
  }
  catch
  {
    return
  }
  if (session !== auth.sessionGeneration) { return }
  const route = router.currentRoute.value
  if (route.meta.public) { return }
  const target = sessionRedirect(route, auth)
  if (target) { await router.replace(target) }
}
