<template>
  <div class="tool-call">
    <details :open="activity.state === 'AwaitingApproval' || undefined">
      <summary>
        <v-icon :icon="icon" size="17"/>
        <span :class="{'agent-working-text':active && activity.state === 'Running'}">{{ label }}</span>
        <span v-if="path" class="tool-filename">{{ path }}</span>
        <span v-if="activity.state !== 'Completed'">{{ t('agentChat.states.' + activity.state) }}</span>
        <v-icon class="tool-chevron" icon="mdi-chevron-right" size="15"/>
      </summary>
      <div class="tool-detail">
        <code>{{ activity.name }}</code>
        <template v-if="activity.arguments"><h4>{{ t('agentChat.arguments') }}</h4><pre tabindex="0">{{ formatted(activity.arguments) }}</pre></template>
        <template v-if="activity.output"><h4>{{ t('agentChat.output') }}</h4><pre tabindex="0">{{ formatted(activity.output) }}</pre></template>
      </div>
    </details>
    <div v-if="activity.state === 'AwaitingApproval' && active" class="tool-confirm">
      <span class="d-sr-only">{{ t('agentChat.approval') }}</span>
      <v-btn size="small" variant="tonal" color="primary" :disabled="busy" @click="emit('approve',true)">{{ t('agentChat.approve') }}</v-btn>
      <v-btn size="small" variant="text" :disabled="busy" @click="emit('approve',false)">{{ t('agentChat.decline') }}</v-btn>
    </div>
  </div>
</template>

<script setup lang="ts">
import {computed} from 'vue'
import {useI18n} from 'vue-i18n'
import type {AgentActivity} from '@/models/agentChat'
const props = defineProps<{activity:AgentActivity; active:boolean; busy:boolean}>()
const emit = defineEmits<{approve:[allowed:boolean]}>()
const {t,te} = useI18n()
const label = computed(() => {
  const key = 'agentChat.tools.' + props.activity.name
  return te(key) ? t(key) : props.activity.name.replaceAll('_',' ')
})
const icon = computed(() => {
  if (props.activity.name === 'run_python') { return 'mdi-console' }
  if (props.activity.name === 'write_file' || props.activity.name.startsWith('create_')) { return 'mdi-pencil-outline' }
  if (props.activity.name === 'publish_file') { return 'mdi-file-export-outline' }
  if (props.activity.name === 'search_audience') { return 'mdi-account-search-outline' }
  return props.activity.name.startsWith('list_') ? 'mdi-folder-outline' : 'mdi-book-open-page-variant-outline'
})
const path = computed(() => {
  try { const value = JSON.parse(props.activity.arguments ?? '{}').path; return typeof value === 'string' ? value : '' }
  catch { return '' }
})
function formatted(text:string):string
{
  try { return JSON.stringify(JSON.parse(text),null,2) } catch { return text }
}
</script>

<style scoped>
.tool-call { min-width:0; color:rgba(var(--v-theme-on-surface),.67); font-size:.85rem; }
.tool-call summary { display:flex; gap:7px; align-items:center; flex-wrap:wrap; cursor:pointer; list-style:none; width:fit-content; max-width:100%; }
.tool-call summary::-webkit-details-marker { display:none; }
.tool-filename { color:rgba(var(--v-theme-on-surface),.58); overflow-wrap:anywhere; }
.tool-chevron { opacity:0; }
summary:is(:hover,:focus-visible) .tool-chevron, details[open] .tool-chevron { opacity:.8; }
details[open] .tool-chevron { transform:rotate(90deg); }
.tool-detail { margin:7px 0 4px 7px; padding:4px 12px; border-left:1px solid rgba(var(--v-theme-on-surface),.18); }
.tool-detail h4 { margin-top:6px; font-size:.77rem; }
.tool-detail pre { overflow:auto; max-height:18rem; white-space:pre-wrap; overflow-wrap:anywhere; color:rgb(var(--v-theme-on-surface)); }
.tool-confirm { display:flex; gap:6px; margin:6px 0 0 23px; }
@media (prefers-reduced-motion:no-preference) and (forced-colors:none) {
  .agent-working-text { color:transparent; background:linear-gradient(105deg,rgba(var(--v-theme-on-surface),.65) 35%, rgb(var(--v-theme-on-surface)) 50%, rgba(var(--v-theme-on-surface),.65) 65%) 100% 0 / 250% 100%; background-clip:text; animation:tool-shimmer 2s linear infinite; }
}
@keyframes tool-shimmer { to { background-position:0 0; } }
</style>
