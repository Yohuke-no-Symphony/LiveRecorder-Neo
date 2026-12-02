<template>
  <div class="received-list">
    <ContentLoadError v-if="error" :message="error" @retry="load(false)"/>
    <router-link v-for="share in items" :key="share.id" :to="{name:'agent-chat', query:{share:share.id}}" :title="share.title"
      :class="{'is-current':selected === share.id}" @click="emit('select')">{{ share.title }}</router-link>
    <ContentLoading v-if="loading"/>
    <p v-else-if="!items.length && !error">{{ t('agentChat.noShares') }}</p>
    <v-btn v-if="before" size="small" variant="text" :disabled="loading" @click="load(true)">{{ t('agentChat.more') }}</v-btn>
  </div>
</template>
<script setup lang="ts">
import {onMounted, onScopeDispose, ref} from 'vue'
import {useI18n} from 'vue-i18n'
import {AgentAPI} from '@/apis/AgentAPI'
import type {AgentShareItem} from '@/models/agentChat'
import ContentLoadError from '@/components/common/ContentLoadError.vue'
import ContentLoading from '@/components/common/ContentLoading.vue'
defineProps<{selected?: string}>()
const emit = defineEmits<{select: []}>()
const {t} = useI18n()
const items = ref<AgentShareItem[]>([]), before = ref<string | null>()
const loading = ref(false), error = ref('')
const controller = new AbortController()
async function load(older: boolean) {
  if (loading.value) { return }
  loading.value = true
  error.value = ''
  try {
    const page = await AgentAPI.received(older ? before.value ?? undefined : undefined, controller.signal)
    items.value = older ? [...items.value,...page.items] : page.items
    before.value = page.nextBefore
  } catch (e) { if (!controller.signal.aborted) { error.value = (e as Error).message } }
  finally { loading.value = false }
}
onMounted(() => load(false))
onScopeDispose(() => controller.abort())
</script>
<style scoped>
.received-list { overflow-y:auto; display:grid; align-content:start; }
.received-list a,.received-list p { padding:9px 10px; color:inherit; font-size:.86rem; }
.received-list a { text-decoration:none; white-space:nowrap; overflow:hidden; text-overflow:ellipsis; border-radius:9px; }
.received-list a:hover { background:rgba(var(--v-theme-on-surface),.08); }
.received-list a.is-current { background:rgba(var(--v-theme-primary),.12); }
</style>
