<template>
  <span class="agent-mention-badge" :data-kind="kind" :title="id">
    <span v-if="kind === 'session' || kind === 'report'" :class="['mention-symbol', 'mdi', mentionIcons[kind]]" aria-hidden="true"/>
    <AgentMentionAvatar v-else class="mention-symbol" :kind="kind" :id="id" :name="name"/>
    <span>@{{ name }}</span>
  </span>
</template>

<script setup lang="ts">
import type {AgentMentionCandidate} from '@/models/agentChat'
import AgentMentionAvatar from './AgentMentionAvatar.vue'
import {mentionIcons} from './agentMentionPresentation'

defineProps<Pick<AgentMentionCandidate, 'kind' | 'id' | 'name'>>()
</script>

<style scoped>
.agent-mention-badge {
  display: inline-flex;
  align-items: center;
  gap: .2em;
  max-width: 100%;
  vertical-align: middle;
  padding: .08em .35em;
  border-radius: .4em;
  background: rgba(var(--v-theme-primary), .18);
  font-weight: 550;
  overflow-wrap: anywhere;
}
.mention-symbol {
  --event-avatar-size: 1.1em;
  display: inline-flex;
  align-items: center;
  justify-content: center;
  flex: none;
  line-height: 1;
  user-select: none;
  pointer-events: none;
}
.mention-symbol :deep(.avatar-initial) { font-size: .7em; }
</style>
