<template>
  <component :is="page" v-if="page" v-bind="$attrs"/>
  <div v-else :class="{ 'auth-page': route.meta.public }">
    <div :class="{ 'auth-card': route.meta.public }">
      <PageHeader v-if="showLoadingTitle && titleKey" :title="t(titleKey)"/>
      <ContentLoadError v-if="failed" :message="t('core.errors.pageLoad')" @retry="load"/>
      <component :is="loadingComponent" v-else-if="loadingComponent"/>
      <ContentLoading v-else/>
    </div>
  </div>
</template>

<script setup lang="ts">
import { computed, onScopeDispose, ref, shallowRef, type Component } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute } from 'vue-router'
import ContentLoading from '@/components/common/ContentLoading.vue'
import ContentLoadError from '@/components/common/ContentLoadError.vue'
import PageHeader from '@/components/common/PageHeader.vue'

defineOptions({ inheritAttrs: false })
const props = withDefaults(defineProps<{
  loadPage: () => Promise<Component>
  cachedPage?: Component
  loadingComponent?: Component
  showLoadingTitle?: boolean
}>(), {showLoadingTitle: true})
const { t } = useI18n()
const route = useRoute()
const titleKey = computed(() => route.meta.breadcrumbs?.at(-1)?.titleKey ?? route.meta.titleKey)
const page = shallowRef<Component | undefined>(props.cachedPage)
const failed = ref(false)
let active = true

onScopeDispose(() => { active = false })
if (!page.value) { void load() }

async function load(): Promise<void>
{
  failed.value = false
  try
  {
    const component = await props.loadPage()
    if (active) { page.value = component }
  }
  catch
  {
    if (active) { failed.value = true }
  }
}
</script>
