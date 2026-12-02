<template>
  <div class="operations-chat-turn">
    <p class="operations-chat-bubble operations-chat-user text-body-2">
      <span class="d-sr-only">{{ t('operationsChat.question') }} </span>{{ formatText(turn.question) }}
    </p>
    <details v-for="activity in turn.activities" :key="activity.id" class="operations-chat-reading"
             @toggle="toggleActivity(activity.id, $event)">
      <summary class="text-caption">
        <span>{{ toolLabel(activity.tool) }}</span>
        <span class="text-medium-emphasis"> · <span>
          {{ t('operationsChat.activityStates.' + activity.state) }}
        </span></span>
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
      <ul v-if="turn.clarification.options?.length" class="ps-4">
        <li v-for="(option, index) in turn.clarification.options" :key="index">{{ formatText(option) }}</li>
      </ul>
    </div>
    <div v-if="answerText || answerEvidence.length" class="operations-chat-bubble operations-chat-assistant text-body-2">
      <span class="d-sr-only">{{ t('operationsChat.answer') }} </span>{{ answerText }}
      <OperationsAiEvidenceList :evidence="answerEvidence" :format-text="formatText"/>
    </div>
    <p v-if="(state ?? turn.state) !== 'Completed'" class="operations-chat-state text-caption text-medium-emphasis">
      <span>{{ state ? t('agentChat.states.' + state) : t('operationsChat.states.' + turn.state) }}</span>
      <template v-if="errorLabel"> · {{ errorLabel }}</template>
    </p>
  </div>
</template>

<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import type { OperationsAiEvidence, OperationsAiTurn } from '@/models/operationsAi'
import OperationsAiEvidenceList from '@/components/operationsAnalytics/OperationsAiEvidenceList.vue'
import { operationsAiJsonText, operationsRoomText } from '@/components/operationsAnalytics/operationsRoomText'

const props = defineProps<{
  turn: OperationsAiTurn
  state?: string
}>()
const { t, te } = useI18n()
const openActivities = ref(new Set<string>())
const formatText = computed(() =>
{
  const aliases = props.turn.roomAliases ?? []
  const names = new Map(aliases.map(item => [item.roomId, props.turn.displayNames?.[item.alias] ?? item.roomId]))
  return operationsRoomText(aliases.map(item => item.roomId), id => names.get(id) ?? id, props.turn.userAliases)
})
const answerText = computed(() => formatText.value(props.turn.answer?.text ??
  (props.turn.state === 'AwaitingReply' ? '' : props.turn.draft)))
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

.operations-chat-bubble, .operations-chat-activity-data {
  margin: 0;
  min-inline-size: 0;
  overflow-wrap: anywhere;
  white-space: pre-wrap;
}

.operations-chat-bubble {
  max-inline-size: 100%;
}

.operations-chat-user {
  align-self: flex-end;
  border-radius: 18px;
  padding: 9px 15px;
  max-inline-size: 82%;
  background: var(--agent-question-bg);
  color: var(--agent-question-fg);
}

.operations-chat-assistant {
  align-self: flex-start;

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

.operations-chat-state {
  align-self: flex-start;
  margin: 0;
}

</style>
