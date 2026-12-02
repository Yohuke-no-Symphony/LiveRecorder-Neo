<template>
  <div class="agent-input-transcript">
    <p class="input-question">{{ input.question }}</p>
    <AgentQuestion v-if="answerText" :text="answerText" :label="t('agentChat.userInput.answer')"/>
    <p v-else class="input-status" role="status">{{ status }}</p>
  </div>
</template>

<script setup lang="ts">
import {computed} from 'vue'
import {useI18n} from 'vue-i18n'
import type {AgentUserInput} from '@/models/agentChat'
import AgentQuestion from './AgentQuestion.vue'

const props = defineProps<{input: AgentUserInput; state: string}>()
const {t} = useI18n()
const answerText = computed(() => {
  const answer = props.input.answer
  if (answer?.kind === 'option') { return answer.text || props.input.options?.[answer.optionIndex ?? -1]?.label }
  return answer?.kind === 'text' ? answer.text : undefined
})
const status = computed(() => props.input.answer?.kind === 'skip'
  ? t('agentChat.userInput.skipped') : t('agentChat.states.' + props.state))
</script>

<style scoped>
.agent-input-transcript { display: grid; gap: 6px; min-inline-size: 0; }
.input-question { margin: 0; white-space: pre-wrap; overflow-wrap: anywhere; }
.input-status { margin: 0; color: rgba(var(--v-theme-on-surface), .67); font-size: .85rem; }
</style>
