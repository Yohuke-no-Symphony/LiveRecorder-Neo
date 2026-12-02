<template>
  <article :id="'turn-' + turn.id" :data-turn-id="turn.id" tabindex="-1" class="agent-turn" :class="{'agent-failed':turn.state === 'Failed'}">
    <AgentLegacyTurn v-if="legacy && !turn.resumeCount" :turn="legacy" :state="turn.state"/>
    <template v-else>
      <details v-if="legacy" class="agent-tool">
        <summary>{{ t('agentChat.legacyOriginal') }}</summary>
        <AgentLegacyTurn :turn="legacy"/>
      </details>
      <div class="agent-question"><AgentMentionText :text="turn.question" :mentions="turn.mentions"/></div>
      <template v-for="item in timeline" :key="item.key">
        <AgentMarkdown v-if="item.kind === 'text'" :text="item.text" :files="files" @file="emit('file', $event)"/>
        <p v-else-if="item.kind === 'guidance'" class="agent-question"><span class="d-sr-only">{{ t('agentChat.guidance') }}</span><AgentMentionText :text="item.text" :mentions="item.mentions"/></p>
        <AgentToolCall v-else :activity="item.activity" :active="active" :busy="busy"
                       @approve="allowed => emit('approve', item.activity.id, allowed)"/>
      </template>
      <p v-if="turn.compactionCount" class="agent-event"><v-icon size="17" icon="mdi-text-box-check-outline"/>{{ t('agentChat.compacted') }}</p>
      <div v-if="files.length" class="agent-attachments">
        <button v-for="file in files" :key="file.id" type="button" class="agent-attachment" @click="emit('file', file)">
          <img v-if="file.contentType === 'image/png'" :src="AgentAPI.artifactUrl(conversationId, file.id)" :alt="file.name" loading="lazy"/>
          <span><v-icon size="16" icon="mdi-paperclip"/> {{ file.name }}</span>
        </button>
      </div>
      <p v-if="turn.state !== 'Completed' && turn.state !== 'AwaitingApproval'" role="status" class="agent-event" :class="{'text-error': turn.state === 'Failed'}">
        <v-icon v-if="active" size="17" icon="mdi-dots-horizontal-circle-outline"/>
        <span :class="{'agent-shimmer': active}">{{ status(turn.state) }}<template v-if="turn.error"> · {{ errorLabel }}</template></span>
      </p>
      <p v-else-if="turn.error" class="agent-event text-error">{{ errorLabel }}</p>
    </template>
    <div v-if="!active || turn.model" class="agent-turn-actions">
      <template v-if="!active">
        <v-btn v-for="item in branches" :key="item.mode" type="button" :icon="item.icon" size="x-small" variant="text"
               :aria-label="t('agentChat.' + item.mode)" :title="t('agentChat.' + item.mode)" :disabled="busy" @click="emit('branch', item.mode)"/>
        <v-btn v-if="canContinue" size="small" variant="tonal" :disabled="busy" prepend-icon="mdi-play" @click="emit('resume')">{{ t('agentChat.resume') }}</v-btn>
      </template>
      <span v-if="turn.model" class="agent-turn-model">{{ turn.model }}</span>
    </div>
  </article>
</template>

<script setup lang="ts">
import AgentMentionText from './AgentMentionText.vue'
import {computed} from 'vue'
import {useI18n} from 'vue-i18n'
import {AgentAPI} from '@/apis/AgentAPI'
import type {AgentArtifact, AgentBranchMode, AgentTurn} from '@/models/agentChat'
import type {OperationsAiTurn} from '@/models/operationsAi'
import AgentMarkdown from './AgentMarkdown.vue'
import AgentToolCall from './AgentToolCall.vue'
import AgentLegacyTurn from './AgentLegacyTurn.vue'
import {agentTimeline} from './agentTimeline'
const props = defineProps<{conversationId: string; turn: AgentTurn; files: AgentArtifact[]; active: boolean; busy: boolean; canContinue: boolean}>()
const emit = defineEmits<{branch: [mode: AgentBranchMode]; approve: [id: string, approved: boolean]; resume: []; file: [file: AgentArtifact]}>()
const {t, te} = useI18n()
const errorLabel = computed(() => {
  const code = props.turn.error
  if (!code) { return '' }
  return te('operationsChat.errors.' + code) ? t('operationsChat.errors.' + code) : code
})
const branches = [{mode:'edit', icon:'mdi-pencil-outline'}, {mode:'redo', icon:'mdi-refresh'}, {mode:'fork', icon:'mdi-source-fork'}] as const
const legacy = computed(() =>
{
  if (!props.turn.legacyJson) { return }
  try
  {
    const item = JSON.parse(props.turn.legacyJson) as OperationsAiTurn
    if (Array.isArray(item.activities) && Array.isArray(item.replies) && Array.isArray(item.evidence)) { return item }
  }
  catch { /* Retain the saved question and answer when the legacy payload is unavailable. */ }
})
const status = (value: string) => te('agentChat.states.' + value) ? t('agentChat.states.' + value) : value
const timeline = computed(() => agentTimeline(props.turn))
</script>

<style scoped>
.agent-turn { display: grid; gap: 10px; min-width: 0; }
.agent-turn.agent-failed { row-gap: 4px; }
.agent-question { justify-self: end; max-width: 82%; padding: 9px 15px; border-radius: 18px; background: var(--agent-question-bg); color: var(--agent-question-fg); margin: 0; white-space: pre-wrap; overflow-wrap: anywhere; }
.agent-event { margin:0; display:flex; gap:8px; align-items:center; font-size:.85rem; color:rgba(var(--v-theme-on-surface), .67); }

.agent-turn-model { font-size:.74rem; color:rgba(var(--v-theme-on-surface), .64); }
.agent-tool { min-width: 0; font-size: .86rem; padding: 6px 12px; border-inline-start: 2px solid rgba(var(--v-theme-on-surface), .23); }
.agent-tool summary { cursor: pointer; }
.agent-tool h4 { margin: .65rem 0 .25rem; }
.agent-tool pre { overflow: auto; max-height: 18rem; white-space: pre-wrap; overflow-wrap: anywhere; }
.agent-confirm,.agent-turn-actions,.agent-attachments { display: flex; align-items: center; flex-wrap: wrap; gap: 6px; }
.agent-turn-actions { gap: 3px; color:rgba(var(--v-theme-on-surface),.65); }
.agent-attachment { appearance:none; cursor:pointer; color:inherit; background:transparent; max-width: min(100%, 34rem); padding: 6px 10px; border: 1px solid rgba(var(--v-theme-on-surface), .16); border-radius: 10px; text-align: start; overflow-wrap: anywhere; }
.agent-attachment img { display: block; margin: 4px 0; max-width: 100%; max-height: 18rem; object-fit: contain; }
.agent-shimmer { width: fit-content; }
@media (prefers-reduced-motion: no-preference) and (forced-colors: none) {
  @supports (background-clip: text) {
    .agent-shimmer { color: transparent; background: linear-gradient(105deg, rgba(var(--v-theme-on-surface), .66) 35%, rgb(var(--v-theme-on-surface)) 50%, rgba(var(--v-theme-on-surface), .66) 65%) 100% 0 / 250% 100%; background-clip: text; animation: agent-shimmer 2s linear infinite; }
  }
}
@keyframes agent-shimmer { to { background-position: 0 0; } }
</style>
