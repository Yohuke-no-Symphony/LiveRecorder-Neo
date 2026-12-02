<template>
  <div class="agent-mention-menu">
    <div v-if="category" class="agent-mention-heading">
      <button type="button" class="agent-mention-back" :aria-label="t('agentChat.mentionBack')" :title="t('agentChat.mentionBack')"
              @mousedown.prevent @click="emit('back')"><v-icon icon="mdi-arrow-left" size="18"/></button>
      <span>{{ t(labels[category]) }}</span>
    </div>
    <ul :id="listId" role="listbox" :aria-label="t(category ? labels[category] : 'agentChat.mentionCandidates')" :aria-busy="loading">
      <li v-for="(option, index) in options" :key="typeof option === 'string' ? option : option.kind + ':' + option.id"
          :id="listId + '-' + index" role="option" :aria-selected="index === selected" @mousedown.prevent @click="emit('choose', option)">
        <v-icon :icon="mentionIcons[typeof option === 'string' ? option : option.kind]" size="18" aria-hidden="true"/>
        <template v-if="typeof option === 'string'">
          <span class="agent-mention-label">{{ t(labels[option]) }}</span>
          <v-icon icon="mdi-chevron-right" size="16" aria-hidden="true"/>
        </template>
        <template v-else>
          <AgentMentionAvatar v-if="option.kind === 'room' || option.kind === 'user'" :kind="option.kind" :id="option.id" :name="option.name"/>
          <div class="agent-mention-label">
            <span class="agent-mention-name" :title="option.name">{{ option.name }}</span>
            <span class="agent-mention-identity">
              <template v-if="option.kind === 'session'">{{ option.streamerName }}<span v-if="option.streamerName"> · </span>{{ formatDate(option.startedAtUtc) }}</template>
              <template v-else-if="option.kind === 'report'">{{ formatDate(option.createdAtUtc) }}</template>
              <template v-else>{{ option.kind === 'user' ? 'UID' : t('views.targets.roomId') }} {{ option.id }}</template>
            </span>
          </div>
        </template>
      </li>
    </ul>
    <p v-if="!options.length" role="status">{{ error || t(loading ? 'agentChat.mentionLoading' : 'agentChat.mentionNoMatch') }}</p>
  </div>
</template>

<script setup lang="ts">
import {useI18n} from 'vue-i18n'
import type {AgentMentionCandidate, AgentMentionKind} from '@/models/agentChat'
import {formatDate} from '@/utilities/format'
import AgentMentionAvatar from './AgentMentionAvatar.vue'
import {mentionIcons} from './agentMentionPresentation'

defineProps<{listId: string; category?: AgentMentionKind; options: readonly (AgentMentionKind | AgentMentionCandidate)[];
  selected: number; loading: boolean; error: string}>()
const emit = defineEmits<{choose: [option: AgentMentionKind | AgentMentionCandidate]; back: []}>()
const {t} = useI18n()
const labels = {session:'agentChat.mentionSession', user:'agentChat.mentionUser', room:'agentChat.mentionRoom', report:'agentChat.mentionReport'} as const
</script>

<style scoped>
.agent-mention-menu {
  position: absolute; z-index: 1; inset-inline: 0; inset-block-end: calc(100% + 6px);
  max-block-size: min(16rem, 30dvh); overflow-y: auto; overscroll-behavior: contain;
  background: rgb(var(--v-theme-surface)); color: rgb(var(--v-theme-on-surface));
  border: 1px solid rgba(var(--v-theme-on-surface), .18); border-radius: var(--v-border-radius-md, 8px);
  box-shadow: 0 4px 14px rgba(0, 0, 0, .16);
}
.agent-mention-heading {
  position: sticky; top: 0; z-index: 1; display: flex; align-items: center; gap: 4px; padding: 2px 4px;
  background: rgb(var(--v-theme-surface)); border-bottom: 1px solid rgba(var(--v-theme-on-surface), .12); font-weight: 600;
}
.agent-mention-back {
  appearance: none; -webkit-appearance: none; display: inline-flex; align-items: center; justify-content: center;
  flex: 0 0 36px; height: 36px; padding: 0; border: 0; border-radius: 6px; box-shadow: none;
  background: transparent; color: inherit; outline: none; line-height: 1; cursor: pointer; -webkit-tap-highlight-color: transparent;
}
.agent-mention-back:focus-visible { outline: 2px solid rgb(var(--v-theme-primary)); outline-offset: -2px; }
@media (hover: hover) {
  .agent-mention-back:hover { background: rgba(var(--v-theme-on-surface), .06); }
}
.agent-mention-menu ul { margin: 0; padding: 0; list-style: none; }
.agent-mention-menu li, .agent-mention-menu p { margin: 0; padding: 8px 12px; }
.agent-mention-menu li { display: flex; align-items: center; gap: 8px; cursor: pointer; }
.agent-mention-menu li[aria-selected="true"], .agent-mention-menu li:hover { background: rgba(var(--v-theme-primary), .12); }
.agent-mention-label { flex: 1; min-width: 0; overflow-wrap: anywhere; }
.agent-mention-name { display: -webkit-box; -webkit-box-orient: vertical; -webkit-line-clamp: 2; overflow: hidden; }
.agent-mention-identity { display: block; }
.agent-mention-identity, .agent-mention-menu p { font-size: .8125rem; color: rgba(var(--v-theme-on-surface), .76); }
</style>
