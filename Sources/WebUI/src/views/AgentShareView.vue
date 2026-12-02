<template>
  <PageHeader :title="t('shell.nav.sharedAgent')"/>
  <AgentSharedView :key="readerKey" :token="token" @joined="openConversation" @unauthorized="login"/>
</template>

<script setup lang="ts">
import {computed} from 'vue'
import {useI18n} from 'vue-i18n'
import {useRoute, useRouter} from 'vue-router'
import AgentSharedView from '@/components/agent/AgentSharedView.vue'
import PageHeader from '@/components/common/PageHeader.vue'
import type {AgentConversation} from '@/models/agentChat'
import {useAuthStore} from '@/stores/auth'

const {t} = useI18n()
const auth = useAuthStore()
const route = useRoute()
const router = useRouter()
const token = computed(() => String(route.params.token))
const readerKey = computed(() => JSON.stringify([token.value, auth.user?.id, auth.user?.role, auth.user?.permissions]))
const session = auth.sessionGeneration
const returnTo = route.fullPath

function openConversation(item: AgentConversation): void {
  void router.push({name: 'agent-chat', params: {conversationId: item.id}})
}

function login(): void {
  if (session !== auth.sessionGeneration || route.fullPath !== returnTo) { return }
  if (auth.user) { auth.expireSession() }
  void router.replace({path: '/login', query: {returnTo}})
}
</script>
