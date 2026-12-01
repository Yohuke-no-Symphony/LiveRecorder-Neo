<template>
  <div v-if="auth.canViewOperationsAnalytics" class="operations-chat">
    <v-btn v-show="!opened" ref="launcher" type="button" color="primary" size="large" elevation="4" icon="mdi-chat-outline"
           :aria-label="t('operationsChat.open')" :title="t('operationsChat.open')" aria-haspopup="dialog"
           :aria-controls="opened ? panelId : undefined" :aria-expanded="opened" @click="opened = true"/>
    <section v-if="opened" :id="panelId" ref="panel" role="dialog" aria-modal="false" :aria-labelledby="titleId"
             tabindex="-1" class="operations-chat-panel" @keydown.esc.stop.prevent="opened = false">
      <ContentCard :title="t('operationsChat.title')" :title-id="titleId" class="operations-chat-card">
        <template #header-actions>
          <v-btn type="button" icon="mdi-refresh" size="small" variant="text" :aria-label="t('taskHistory.refresh')"
                 :loading="loading" :disabled="Boolean(action)" @click="load()"/>
          <v-btn type="button" icon="mdi-close" size="small" variant="text" :aria-label="t('views.common.close')"
                 @click="opened = false"/>
        </template>
        <div ref="log" class="operations-chat-history" role="region" tabindex="0" :aria-label="t('operationsChat.history')">
          <v-btn v-if="nextBefore" type="button" variant="text" size="small" prepend-icon="mdi-history"
                 :disabled="loading" :loading="loadingOlder" @click="loadOlder">{{ t('operationsChat.older') }}</v-btn>
          <v-progress-linear v-if="loading" color="primary" indeterminate :aria-label="t('operationsChat.loading')"/>
          <p v-if="!turns.length && !loading && !error && canCompose" class="text-body-2 text-medium-emphasis">
            {{ t('operationsChat.empty') }}
          </p>
          <ol v-if="turns.length" class="operations-chat-messages">
            <OperationsChatTurn v-for="turn in turns" :key="turn.id" :turn="turn" :room-ids="report.query.roomIds"
                                :room-name="roomName" :can-reply="turn.id === active?.id && canCompose"
                                :busy="Boolean(action)" @reply="send"/>
          </ol>
        </div>
        <div class="operations-chat-feedback">
          <p v-if="readOnlySnapshot" class="text-caption text-medium-emphasis">{{ t('operationsChat.readOnly') }}</p>
          <p v-else-if="!auth.canGenerateOperationsAnalytics" class="text-caption text-medium-emphasis">{{ t('operationsChat.permission') }}</p>
          <p v-else-if="history && !history.enabled" class="text-caption text-medium-emphasis">{{ t('replay.aiDisabled') }}</p>
          <p v-else-if="history && !history.workerAvailable" class="text-caption text-warning">
            {{ t('operationsChat.workerUnavailable') }}
          </p>
          <div v-if="connection === 'reconnecting'" class="operations-chat-reconnect text-caption text-medium-emphasis">
            <span role="status">{{ t('operationsChat.reconnecting') }}</span>
            <v-btn type="button" variant="text" size="small" @click="reconnect">{{ t('operationsChat.reconnect') }}</v-btn>
          </div>
          <div v-if="error" class="operations-chat-reconnect operations-chat-error text-caption">
            <p role="alert">{{ error }}</p>
            <v-btn type="button" variant="text" size="small" :disabled="loading || Boolean(action)"
                   @click="load()">{{ t('core.errors.retry') }}</v-btn>
          </div>
          <p v-if="latest" role="status" class="d-sr-only">
            {{ active?.cancelRequested ? t('taskHistory.cancelling') : t('operationsChat.states.' + latest.state) }}
          </p>
        </div>
        <template v-if="auth.canGenerateOperationsAnalytics && !readOnlySnapshot" #actions>
          <form class="operations-chat-form" @submit.prevent="send()">
            <v-textarea v-model="input" :label="t(clarification ? 'operationsChat.followup' : 'operationsChat.question')"
                        :readonly="Boolean(action)" :disabled="!canCompose && action !== 'send'" :maxlength="OPERATIONS_QUESTION_MAX_LENGTH"
                        density="compact" rows="2" max-rows="4" auto-grow hide-details no-resize @keydown.enter.exact="submitOnEnter"/>
            <v-btn v-if="canCancel" type="button" icon="mdi-stop" variant="text" color="error" size="small"
                   :aria-label="t('operationsChat.stop')" :title="t('operationsChat.stop')" :disabled="Boolean(action)"
                   @click="cancel"/>
            <v-btn type="submit" icon="mdi-send" variant="tonal" color="primary" size="small" :loading="action === 'send'"
                   :aria-label="t('operationsChat.send')" :title="t('operationsChat.send')" :disabled="!canCompose || !input.trim() || !!action"/>
          </form>
        </template>
      </ContentCard>
    </section>
  </div>
</template>

<script setup lang="ts">
import { computed, nextTick, ref, useId, watch, type ComponentPublicInstance } from 'vue'
import { useI18n } from 'vue-i18n'
import { OPERATIONS_QUESTION_MAX_LENGTH, useOperationsAiChat } from '@/composables/useOperationsAiChat'
import type { OperationsAnalyticsReport } from '@/models/operationsAnalytics'
import { useAuthStore } from '@/stores/auth'
import ContentCard from '@/components/common/ContentCard.vue'
import OperationsChatTurn from './OperationsChatTurn.vue'
import type { OperationsRoomIdentity } from './reportDisplay'

const props = defineProps<{
  report: OperationsAnalyticsReport
  roomIdentity: (id: string) => OperationsRoomIdentity
  selectedTurnId?: string
  readOnlySnapshot?: boolean
}>()
const emit = defineEmits<{ stale: [] }>()
const { t } = useI18n()
const auth = useAuthStore()
const panelId = useId()
const titleId = useId()
const opened = ref(false)
const launcher = ref<ComponentPublicInstance>()
const panel = ref<HTMLElement>()
const log = ref<HTMLElement>()
const reportId = computed(() => props.report.reportId)
const selectedTurnId = computed(() => props.selectedTurnId)
const readOnlySnapshot = computed(() => Boolean(props.readOnlySnapshot))
const { history, turns, nextBefore, loading, loadingOlder, action, connection, error, input, active, clarification,
  canCompose, canCancel, load, send, cancel, reconnect } =
  useOperationsAiChat(reportId, opened, selectedTurnId, readOnlySnapshot, () => emit('stale'))
const selectedVisible = computed(() => turns.value.some(turn => turn.id === selectedTurnId.value))
const latest = computed(() => active.value ?? turns.value.at(-1))

watch(selectedTurnId, id => { if (id) { opened.value = true } }, { immediate: true })
watch(() => auth.user?.id, () => { opened.value = false })
watch(opened, async (visible, wasOpen) =>
{
  if (!visible && !wasOpen) { return }
  await nextTick()
  if (visible !== opened.value) { return }
  if (visible)
  {
    panel.value?.focus({ preventScroll: true })
    scrollToEnd()
  }
  else
  {
    launcher.value?.$el?.focus({ preventScroll: true })
  }
}, { immediate: true })

watch(turns, async () =>
{
  const list = log.value
  if (!list || list.scrollHeight - list.scrollTop - list.clientHeight > 48) { return }
  await nextTick()
  if (opened.value) { scrollToEnd() }
})

watch([opened, selectedTurnId, selectedVisible], async ([visible, id, exists]) =>
{
  if (!visible || !id || !exists) { return }
  await nextTick()
  const target = Array.from(log.value?.querySelectorAll<HTMLElement>('[data-turn-id]') ?? [])
    .find(item => item.dataset.turnId === id)
  target?.scrollIntoView?.({ block: 'nearest' })
  target?.focus({ preventScroll: true })
})

function roomName(id: string): string
{
  return props.roomIdentity(id).name
}

function submitOnEnter(event: KeyboardEvent): void
{
  if (event.isComposing || event.keyCode === 229) { return }
  event.preventDefault()
  const composer = event.target instanceof HTMLTextAreaElement ? event.target.form : undefined
  composer?.requestSubmit()
}

function scrollToEnd(): void
{
  if (log.value) { log.value.scrollTop = log.value.scrollHeight }
}

async function loadOlder(): Promise<void>
{
  const list = log.value
  if (!list || !nextBefore.value) { return }
  const height = list.scrollHeight
  const top = list.scrollTop
  await load(nextBefore.value)
  await nextTick()
  if (list.isConnected) { list.scrollTop = top + list.scrollHeight - height }
}
</script>

<style scoped>
.operations-chat {
  --chat-end: calc(var(--v-layout-bottom, 0px) + max(12px, env(safe-area-inset-bottom)) + 4px);
  position: fixed;
  z-index: 12;
  inset-inline-end: max(16px, env(safe-area-inset-right));
  inset-block-end: var(--chat-end);
  max-inline-size: calc(100% - 32px);
}

.operations-chat-panel {
  inline-size: min(28rem, calc(100vw - 32px));
}

.operations-chat-panel:focus {
  outline: none;
}

.operations-chat-card {
  display: flex;
  flex-direction: column;
  max-block-size: min(36rem, calc(100dvh - var(--chat-end) - var(--v-layout-top, 0px) - 12px));
  border: 1px solid rgba(var(--v-theme-on-surface), .16);
  box-shadow: 0 8px 32px rgba(0, 0, 0, .23);
}

.operations-chat-card :deep(.content-card-body) {
  display: flex;
  flex-direction: column;
  overflow: hidden;
  padding-block-end: var(--ui-card-header-padding);
}

.operations-chat-history {
  min-block-size: 0;
  overflow-y: auto;
  overscroll-behavior-y: contain;
  padding: 2px 4px;
}

.operations-chat-messages {
  display: grid;
  gap: 16px;
  list-style: none;
  padding: 0;
}

.operations-chat-feedback:not(:empty) {
  padding-block-start: 6px;
}

.operations-chat-reconnect {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 4px;
}

.operations-chat-error {
  color: rgb(var(--v-theme-error));
  overflow-wrap: anywhere;
}

.operations-chat-card :deep(.card-actions) {
  flex: 0 0 auto;
}

.operations-chat-form {
  display: flex;
  align-items: flex-end;
  gap: 6px;
  inline-size: 100%;
}

.operations-chat-form > .v-input {
  flex: 1;
  min-inline-size: 0;
}
</style>
