<template>
  <li class="operations-chat-turn" :data-turn-id="turn.id" tabindex="-1">
    <p class="operations-chat-bubble operations-chat-user text-body-2">
      <span class="d-sr-only">{{ t('operationsChat.question') }} </span>{{ turn.question }}
    </p>
    <details v-for="activity in turn.activities" :key="activity.id" class="operations-chat-reading"
             :class="{ 'operations-chat-working': activity.state === 'Running' }" @toggle="toggleActivity(activity.id, $event)">
      <summary class="text-caption">
        <span>{{ toolLabel(activity.tool) }}</span>
        <span class="text-medium-emphasis"> · {{ t('operationsChat.activityStates.' + activity.state) }}</span>
      </summary>
      <template v-if="openActivities.has(activity.id)">
        <template v-if="activity.inputJson">
          <div class="text-caption text-medium-emphasis mt-2">{{ t('operationsChat.input') }}</div>
          <pre class="operations-chat-activity-data">{{ operationsAiJsonText(activity.inputJson, formatText) }}</pre>
        </template>
        <template v-if="activity.outputJson">
          <div class="text-caption text-medium-emphasis mt-2">{{ t('operationsChat.output') }}</div>
          <pre class="operations-chat-activity-data" tabindex="0"
               :aria-label="t('operationsChat.output')">{{ operationsAiJsonText(activity.outputJson, formatText) }}</pre>
        </template>
        <p v-if="activity.error" class="operations-chat-error text-caption">{{ formatText(activity.error) }}</p>
      </template>
    </details>
    <template v-for="reply in turn.replies" :key="reply.clientReplyId">
      <p class="operations-chat-bubble operations-chat-assistant text-body-2">{{ formatText(reply.question) }}</p>
      <p class="operations-chat-bubble operations-chat-user text-body-2">{{ reply.reply }}</p>
    </template>
    <div v-if="turn.clarification" class="operations-chat-bubble operations-chat-assistant text-body-2">
      <p>{{ formatText(turn.clarification.question) }}</p>
      <div v-if="turn.clarification.options.length && canReply" class="operations-chat-options mt-2">
        <v-btn v-for="(option, index) in turn.clarification.options" :key="index" type="button" variant="tonal" size="small"
               :disabled="busy" @click="emit('reply', formatText(option))">{{ formatText(option) }}</v-btn>
      </div>
    </div>
    <div v-if="answerText || answerEvidence.length" class="operations-chat-bubble operations-chat-assistant text-body-2"
         :class="{ 'operations-chat-working': running }">
      <span class="d-sr-only">{{ t('operationsChat.answer') }} </span>{{ answerText }}
      <OperationsAiEvidenceList :evidence="answerEvidence" :format-text="formatText"/>
    </div>
    <p v-if="turn.state !== 'Completed'" class="operations-chat-state text-caption text-medium-emphasis"
       :class="{ 'operations-chat-working': running && !answerText }">
      {{ turn.cancelRequested && running ? t('taskHistory.cancelling') : t('operationsChat.states.' + turn.state) }}
      <template v-if="errorLabel"> · {{ errorLabel }}</template>
    </p>
  </li>
</template>

<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import type { OperationsAiEvidence, OperationsAiTurn } from '@/models/operationsAi'
import OperationsAiEvidenceList from './OperationsAiEvidenceList.vue'
import { operationsAiJsonText, operationsRoomText } from './operationsRoomText'

const props = defineProps<{
  turn: OperationsAiTurn
  roomIds: string[]
  roomName: (id: string) => string
  canReply: boolean
  busy: boolean
}>()
const emit = defineEmits<{ reply: [option: string] }>()
const { t, te } = useI18n()
const openActivities = ref(new Set<string>())
const running = computed(() => props.turn.state === 'Queued' || props.turn.state === 'Running')
const formatText = computed(() => operationsRoomText(props.turn.roomAliases?.map(item => item.roomId) ?? props.roomIds, props.roomName))
const answerText = computed(() => formatText.value(props.turn.answer?.text ??
  (props.turn.state === 'AwaitingReply' ? '' : props.turn.draft), running.value))
const answerEvidence = computed(() =>
{
  const sources = new Map(props.turn.evidence.map(item => [item.id, item]))
  return (props.turn.answer?.evidenceIds ?? []).map(id => sources.get(id)).filter((item): item is OperationsAiEvidence => !!item)
})
const errorLabel = computed(() =>
{
  const key = 'operationsChat.errors.' + props.turn.errorCode
  return props.turn.errorCode && te(key) ? t(key) : ''
})

function toggleActivity(id: string, event: Event): void
{
  if ((event.currentTarget as HTMLDetailsElement).open) { openActivities.value.add(id) }
  else { openActivities.value.delete(id) }
}

function toolLabel(tool: string): string
{
  const key = 'operationsChat.tools.' + tool
  return t(te(key) ? key : 'operationsChat.activity')
}
</script>

<style scoped>
.operations-chat-turn {
  display: flex;
  flex-direction: column;
  gap: 8px;
  min-inline-size: 0;
}

.operations-chat-turn:focus-visible {
  border-radius: 8px;
  outline: 2px solid rgb(var(--v-theme-primary));
}

.operations-chat-bubble, .operations-chat-activity-data {
  margin: 0;
  min-inline-size: 0;
  overflow-wrap: anywhere;
  white-space: pre-wrap;
}

.operations-chat-bubble {
  max-inline-size: 95%;
  border-radius: 12px;
  padding: 8px 12px;
}

.operations-chat-user {
  align-self: flex-end;
  background: rgba(var(--v-theme-primary), .14);
}

.operations-chat-assistant {
  align-self: flex-start;
  background: rgb(var(--v-theme-surface-variant));
}

.operations-chat-reading {
  align-self: flex-start;
  max-inline-size: 100%;
  border: 1px solid rgba(var(--v-theme-on-surface), .14);
  border-radius: 8px;
  padding: 4px 8px;
}

.operations-chat-reading > summary {
  cursor: pointer;
}

.operations-chat-activity-data {
  max-block-size: 14rem;
  overflow-y: auto;
  padding-block: 4px;
  font-size: .75rem;
}

.operations-chat-error {
  overflow-wrap: anywhere;
  color: rgb(var(--v-theme-error));
}

.operations-chat-options {
  display: flex;
  flex-wrap: wrap;
  gap: 6px;
  white-space: normal;
}

.operations-chat-options > .v-btn {
  height: auto;
  min-height: 28px;
  max-inline-size: 100%;
  padding-block: 4px;
  white-space: normal;
  text-align: start;
}

.operations-chat-options :deep(.v-btn__content) {
  min-inline-size: 0;
  overflow-wrap: anywhere;
  white-space: normal;
}

.operations-chat-state {
  align-self: flex-start;
}

.operations-chat-working {
  position: relative;
  overflow: hidden;
}

.operations-chat-working::after {
  position: absolute;
  inset: auto 0 0;
  block-size: 2px;
  background: linear-gradient(90deg, transparent, rgb(var(--v-theme-primary)), transparent);
  content: '';
  pointer-events: none;
  animation: operations-chat-progress 2s ease-in-out infinite;
}

@keyframes operations-chat-progress {
  from { transform: translateX(-100%); }
  to { transform: translateX(100%); }
}

@media (prefers-reduced-motion: reduce) {
  .operations-chat-working::after { animation: none; }
}
</style>
