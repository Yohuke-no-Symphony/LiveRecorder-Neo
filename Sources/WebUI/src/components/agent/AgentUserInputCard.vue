<template>
  <div v-if="collapsed" class="input-collapsed">
    <button ref="reopenButton" type="button" class="input-reopen" :aria-controls="panelId" aria-expanded="false"
            :disabled="busy" @click="toggle(false)">
      <v-icon icon="mdi-message-question-outline" size="18" aria-hidden="true"/>
      {{ t('agentChat.userInput.reopen') }}
    </button>
    <v-btn type="button" size="small" variant="text" prepend-icon="mdi-stop" :disabled="busy" @click="emit('stop')">{{ t('agentChat.stop') }}</v-btn>
  </div>
  <section :id="panelId" ref="panel" class="input-panel" :hidden="collapsed" :aria-labelledby="titleId" :aria-busy="busy">
    <ContentCard :title="input.question" :title-id="titleId" class="input-card">
      <template #header-actions>
        <v-btn type="button" size="x-small" variant="text" icon="mdi-stop" :title="t('agentChat.stop')" :aria-label="t('agentChat.stop')"
               :disabled="busy" @click="emit('stop')"/>
        <v-btn type="button" size="x-small" variant="text" icon="mdi-close" :title="t('agentChat.userInput.collapse')"
               :aria-label="t('agentChat.userInput.collapse')" :aria-controls="panelId" aria-expanded="true" :disabled="busy" @click="toggle(true)"/>
      </template>
      <div v-if="input.options?.length" class="input-options">
        <button v-for="(option, index) in input.options" :key="index" type="button" class="input-option"
                :class="{'is-recommended':option.recommended}" :disabled="busy"
                @click="emit('answer', activityId, {kind:'option', optionIndex:index})">
          <span class="option-number" aria-hidden="true">{{ index + 1 }}</span>
          <span class="option-copy">
            <span class="option-heading">
              <strong>{{ option.label }}</strong>
              <span v-if="option.recommended" class="option-recommended">{{ t('agentChat.userInput.recommended') }}</span>
            </span>
            <span v-if="option.description" class="option-description">{{ option.description }}</span>
          </span>
        </button>
      </div>
      <template #actions>
        <form class="input-footer" @submit.prevent="submitText">
          <textarea v-model="draft" rows="1" maxlength="12000" :disabled="busy" :aria-label="t('agentChat.userInput.write')"
                    :placeholder="t('agentChat.userInput.write')" @compositionstart="composing = true" @compositionend="endComposition"
                    @keydown.enter="onEnter"/>
          <button v-if="draft.trim()" type="submit" class="input-send" :aria-label="t('agentChat.userInput.submit')"
                  :title="t('agentChat.userInput.submit')" :disabled="busy">
            <v-icon icon="mdi-arrow-up" size="20" aria-hidden="true"/>
          </button>
          <v-btn type="button" size="small" variant="outlined" :disabled="busy" @click="emit('answer', activityId, {kind:'skip'})">{{ t('agentChat.userInput.skip') }}</v-btn>
        </form>
      </template>
    </ContentCard>
  </section>
</template>

<script setup lang="ts">
import {nextTick, ref, useId} from 'vue'
import {useI18n} from 'vue-i18n'
import type {AgentUserInput, AgentUserInputSubmission} from '@/models/agentChat'
import ContentCard from '@/components/common/ContentCard.vue'

const props = defineProps<{activityId: string; input: AgentUserInput; busy: boolean}>()
const emit = defineEmits<{answer: [activityId: string, answer: AgentUserInputSubmission]; stop: []}>()
const {t} = useI18n()
const panelId = useId()
const titleId = useId()
const panel = ref<HTMLElement>()
const reopenButton = ref<HTMLButtonElement>()
const collapsed = ref(false)
const draft = ref('')
let composing = false
let compositionEnd = -Infinity

async function toggle(close: boolean): Promise<void>
{
  collapsed.value = close
  await nextTick()
  if (close) { reopenButton.value?.focus() }
  else { panel.value?.querySelector<HTMLElement>('.input-option, textarea')?.focus() }
}

function endComposition(event: CompositionEvent): void
{
  composing = false
  compositionEnd = event.timeStamp
}

function onEnter(event: KeyboardEvent): void
{
  if (composing || event.isComposing || event.keyCode === 229) { return }
  if (Math.abs(event.timeStamp - compositionEnd) < 50)
  {
    event.preventDefault()
    compositionEnd = -Infinity
    return
  }
  if (!event.shiftKey)
  {
    event.preventDefault()
    submitText()
  }
}

function submitText(): void
{
  const text = draft.value.trim()
  if (text && !composing && !props.busy) { emit('answer', props.activityId, {kind:'text', text}) }
}
</script>

<style scoped>
.input-panel,.input-card { min-inline-size: 0; }
.input-card { max-block-size: 55dvh; display: flex; flex-direction: column; border-radius: 18px; }
.input-card :deep(.card-header) { flex-wrap: nowrap; align-items: flex-start; }
.input-card :deep(.card-header h2) { white-space: pre-wrap; overflow-wrap: anywhere; }
.input-card :deep(.content-card-header) { max-block-size: 17dvh; overflow-y: auto; }
.input-card :deep(.content-card-body) { overscroll-behavior: contain; }
.input-card :deep(.content-card-body:empty) { display: none; }
.input-options { display: grid; gap: 2px; }
.input-option,.input-send,.input-reopen { appearance: none; border: 0; font: inherit; cursor: pointer; }
.input-option,.input-reopen { background: transparent; color: inherit; }
.input-option { display: flex; gap: 10px; padding: 8px; text-align: start; align-items: flex-start; border-radius: 9px; }
.input-option.is-recommended { background: rgba(var(--v-theme-on-surface), .045); }
.input-option:not(:disabled):is(:hover,:focus-visible) { background: rgba(var(--v-theme-on-surface), .08); }
.option-number { display: grid; place-items: center; flex: none; min-inline-size: 1.55rem; block-size: 1.55rem; border: 1px solid rgba(var(--v-theme-on-surface), .3); border-radius: 5px; font-size: .8rem; }
.option-copy { display: grid; gap: 2px; min-inline-size: 0; overflow-wrap: anywhere; }
.option-heading { display: flex; align-items: baseline; flex-wrap: wrap; gap: 2px 8px; }
.option-heading strong { font-weight: 600; }
.option-description { color: rgba(var(--v-theme-on-surface), .72); white-space: pre-wrap; }
.option-recommended { padding-inline: 6px; border-radius: 5px; background: rgba(var(--v-theme-primary), .13); color: var(--agent-emphasis); font-size: .77rem; }
.input-footer,.input-collapsed,.input-reopen { display: flex; gap: 8px; align-items: center; }
.input-footer { inline-size: 100%; flex-wrap: wrap; }
.input-footer textarea { flex: 1 1 8rem; min-inline-size: 0; max-inline-size: 100%; field-sizing: content; max-block-size: 6rem; padding: 6px 8px; resize: none; appearance: none; background: transparent; border: 0; border-radius: 6px; color: inherit; font: inherit; line-height: 1.45; }
.input-footer textarea::placeholder { color: rgba(var(--v-theme-on-surface), .63); opacity: 1; }
.input-send { flex: none; display: grid; place-items: center; inline-size: 2rem; block-size: 2rem; border-radius: 50%; background: rgb(var(--v-theme-primary)); color: rgb(var(--v-theme-on-primary)); }
.input-collapsed { justify-content: space-between; padding: 6px 10px; border: var(--agent-border); border-radius: 12px; background: rgb(var(--v-theme-surface)); }
.input-reopen { padding: 6px; border-radius: 6px; }
.input-option:focus-visible,.input-footer textarea:focus-visible,.input-send:focus-visible,.input-reopen:focus-visible { outline: 2px solid rgb(var(--v-theme-primary)); outline-offset: -2px; }
.input-option:disabled,.input-footer textarea:disabled,.input-send:disabled,.input-reopen:disabled { opacity: .55; }
</style>
