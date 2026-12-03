<template>
  <v-app>
    <div v-if="startupError" class="auth-page">
      <v-card class="auth-card">
        <h1 class="auth-title">{{ t('core.errors.startup') }}</h1>
        <v-alert type="error" class="mb-6">{{ startupError }}</v-alert>
        <v-btn block color="primary" @click="reload">{{ t('core.errors.retry') }}</v-btn>
      </v-card>
    </div>
    <AppShell v-else-if="showShell" :key="auth.user?.id">
      <router-view v-if="canAccessRoute(route.meta, auth)" :key="pageKey"/>
      <ContentLoading v-else/>
    </AppShell>
    <router-view v-else-if="auth.ready && route.meta.public" :key="route.path"/>
    <div v-else class="auth-page">
      <ContentLoading/>
    </div>
    <div v-if="!showShell" class="public-language-menu">
      <AppLanguageMenu/>
    </div>
  </v-app>
</template>

<script setup lang="ts">
import {computed, onScopeDispose, ref, watchEffect} from 'vue'
import {useI18n} from 'vue-i18n'
import {useRoute, useRouter} from 'vue-router'
import {canAccessRoute} from '@/router/access'
import {useAuthStore} from '@/stores/auth'
import ContentLoading from '@/components/common/ContentLoading.vue'
import AppShell from '@/components/layout/AppShell.vue'
import AppLanguageMenu from '@/components/layout/AppLanguageMenu.vue'

const auth = useAuthStore()
const route = useRoute()
const router = useRouter()
const {t, locale} = useI18n()
const startupError = ref('')
const pageKey = computed(() => {
  if (route.matched[0]?.name === 'archive-streamer') {
    return `archive-streamer:${route.params.streamerId}`
  }
  return route.name === 'agent-chat' ? 'agent-chat' : route.path
})
const showShell = computed(() => !startupError.value && auth.ready && route.matched.length > 0 && auth.hasAccess && !route.meta.public)
watchEffect(() => {
  document.documentElement.lang = locale.value
  document.title = t('core.brand.name')
})
onScopeDispose(router.onError(error => {
  startupError.value = error instanceof Error ? error.message : t('core.errors.connection')
}))

function reload(): void {
  window.location.reload()
}
</script>

<style scoped>
.public-language-menu {
  position: fixed;
  inset-block-start: 12px;
  inset-inline-end: 16px;
  z-index: 900;
}
</style>
