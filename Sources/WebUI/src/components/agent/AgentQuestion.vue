<template>
  <p class="agent-question"><span v-if="label" class="d-sr-only">{{ label }}</span><AgentMentionText :text="text" :mentions="mentions"/></p>
</template>

<script setup lang="ts">
import type {AgentMention} from '@/models/agentChat'
import AgentMentionText from './AgentMentionText.vue'
defineProps<{text: string; mentions?: AgentMention[]; label?: string}>()
</script>

<style scoped>
.agent-question { justify-self: end; max-width: 82%; padding: 9px 15px; border-radius: 18px; background: var(--agent-question-bg); color: var(--agent-question-fg); margin: 0; white-space: pre-wrap; overflow-wrap: anywhere; }
</style>
