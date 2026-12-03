import { defineComponent, h, type Component } from 'vue'
import RoutePage from './RoutePage.vue'

export function routePage(loader: () => Promise<{ default: Component }>, loadingComponent?: Component): Component
{
  let page: Component | undefined
  let pending: Promise<Component> | undefined

  function loadPage(): Promise<Component>
  {
    pending ??= loader().then(module => page = module.default).finally(() => { pending = undefined })
    return pending
  }

  return defineComponent({
    name: 'RoutePageHost',
    inheritAttrs: false,
    setup(_, { attrs })
    {
      return () => h(RoutePage, { loadingComponent, ...attrs, loadPage, cachedPage: page })
    },
  })
}
