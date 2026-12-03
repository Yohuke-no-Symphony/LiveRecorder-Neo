<template>
  <form ref="form" class="agent-composer" :data-focus-input="focusInput" @pointerdown.capture="focusInput = 'pointer'" @submit.prevent="emit('submit')"
        @focusout="onFocusOut">
    <AgentMessageEditor ref="editor" :text="input" :mentions="mentions" :editable="canCompose && !action"
      :label="label" :placeholder="t(canCancel ? 'agentChat.steer' : 'agentChat.prompt')"
      :list-id="menuOpen ? listId : undefined" :active-option="menuOpen && options.length ? optionId(selected) : undefined"
      :handle-key="onKeydown" @change="updateInput" @query="detect" @composing="composing = $event"/>
    <div class="agent-input-actions">
      <button type="button" class="agent-mention-trigger" :title="t('agentChat.mentionCandidates')" :aria-label="t('agentChat.mentionCandidates')"
              :disabled="!canCompose || !categories.length || !!action" @mousedown.prevent @click="editor?.insertMention()"><v-icon icon="mdi-at" size="19"/></button>
      <slot name="preset"/>
      <span class="agent-input-space"/>
      <AgentModelPicker v-model:model="model" v-model:provider-id="providerId" v-model:reasoning-effort="reasoningEffort"
        :models="models" :default-model="defaultModel" :providers="providers" :default-provider-id="defaultProviderId"
        :default-reasoning-effort="defaultReasoningEffort" :disabled="!!action || !canCompose" :running="canCancel"/>
      <button v-if="canCancel" type="button" class="agent-round" :aria-label="t('agentChat.stop')" :title="t('agentChat.stop')"
              :disabled="!!action" @click="emit('cancel')"><v-icon icon="mdi-stop" size="18"/></button>
      <button v-if="!canCancel || input.trim()" type="submit" class="agent-round" :aria-label="sendLabel" :title="sendLabel"
              :disabled="!canCompose || !input.trim() || !!action" @mousedown.prevent><v-icon icon="mdi-arrow-up" size="21"/></button>
    </div>
    <AgentMentionMenu v-if="menuOpen" :list-id="listId" :category="category" :options="options" :selected="selected"
                      :loading="loading" :error="error" @choose="choose" @back="backToCategories"/>
  </form>
</template>

<script setup lang="ts">
import {computed, onMounted, onScopeDispose, ref, shallowRef, useId, watch} from 'vue'
import {useI18n} from 'vue-i18n'
import {AgentAPI} from '@/apis/AgentAPI'
import type {AgentMention, AgentMentionCandidate, AgentMentionKind, AgentModelProvider} from '@/models/agentChat'
import type {MentionQuery} from './agentMentions'
import AgentMessageEditor from './AgentMessageEditor.vue'
import AgentMentionMenu from './AgentMentionMenu.vue'
import AgentModelPicker from './AgentModelPicker.vue'

const props = withDefaults(defineProps<{label: string; sendLabel: string; models?: string[]; defaultModel?: string; providers?: AgentModelProvider[]
  defaultProviderId?: string; defaultReasoningEffort?: string; mentionScope?: string; canCompose: boolean; canCancel: boolean;
  canMentionRecordings?: boolean; canMentionOperations?: boolean; canMentionUsers?: boolean; action?: 'send' | 'cancel'}>(), {canMentionRecordings:true, canMentionOperations:true, canMentionUsers:undefined})
const emit = defineEmits<{submit: []; cancel: []}>()
const input = defineModel<string>({required:true})
const mentions = defineModel<AgentMention[]>('mentions', {required:true})
const model = defineModel<string>('model')
const providerId = defineModel<string>('providerId')
const reasoningEffort = defineModel<string>('reasoningEffort')
const {t} = useI18n()
const form = ref<HTMLFormElement>()
const editor = ref<InstanceType<typeof AgentMessageEditor>>()
const focusInput = ref<'pointer' | 'keyboard'>()
const listId = useId()
const optionId = (index: number) => listId + '-' + index
const activeQuery = shallowRef<MentionQuery>()
const items = shallowRef<AgentMentionCandidate[]>([])
const category = ref<AgentMentionKind>()
const composing = ref(false)
const menuOpen = computed(() => !!activeQuery.value && !composing.value)
const categories = computed<AgentMentionKind[]>(() => {
  const kinds: AgentMentionKind[] = []
  if (props.canMentionRecordings) { kinds.push('session') }
  if (props.canMentionUsers ?? (props.canMentionRecordings && props.canMentionOperations)) { kinds.push('user') }
  if (props.canMentionRecordings) { kinds.push('room') }
  if (props.canMentionOperations && props.canMentionRecordings) { kinds.push('report') }
  return kinds
})
const showCategories = computed(() => !category.value && activeQuery.value?.query === '')
const options = computed(() => showCategories.value ? categories.value : items.value)
const selected = ref(0)
const loading = ref(false)
const error = ref('')
const cache = new Map<string, {items: AgentMentionCandidate[]; expires: number}>()

function trackTab(event: KeyboardEvent): void
{
  if (event.key === 'Tab') { focusInput.value = 'keyboard' }
}
onMounted(() => document.addEventListener('keydown', trackTab, true))
onScopeDispose(() => document.removeEventListener('keydown', trackTab, true))

function updateInput(message: {text: string; mentions: AgentMention[]}): void
{
  input.value = message.text
  mentions.value = message.mentions
}

function detect(query?: MentionQuery): void
{
  if (!categories.value.length) { query = undefined }
  const old = activeQuery.value
  if (!query || query.from !== old?.from) { category.value = undefined }
  if (query?.from !== old?.from || query?.to !== old?.to || query?.query !== old?.query) { activeQuery.value = query }
}

function resetSearch(): void
{
  cache.clear()
  detect()
}
function onFocusOut(event: FocusEvent): void
{
  if (!(event.relatedTarget instanceof Node) || !form.value?.contains(event.relatedTarget)) { resetSearch() }
}
watch(() => [props.mentionScope, props.canCompose, props.action, props.canMentionRecordings, props.canMentionOperations, props.canMentionUsers], resetSearch)
watch([() => activeQuery.value?.query, category, composing], ([query, kind, isComposing], _, onCleanup) => {
  selected.value = 0
  error.value = ''
  items.value = []
  loading.value = false
  if (query === undefined || isComposing || (!kind && !query)) { return }
  const searchTerm = query
  const key = JSON.stringify([kind, searchTerm])
  const exact = cache.get(key)
  if (exact && exact.expires > Date.now()) { items.value = exact.items; return }
  loading.value = true
  const controller = new AbortController()
  async function search(): Promise<void>
  {
    try
    {
      const page = await AgentAPI.mentions(searchTerm, controller.signal, kind)
      if (controller.signal.aborted) { return }
      items.value = page.items
      if (cache.size >= 12) { cache.delete(cache.keys().next().value!) }
      cache.set(key, {items:page.items, expires:Date.now() + 15000})
    }
    catch (reason)
    {
      if (!controller.signal.aborted)
      {
        items.value = []
        cache.clear()
        error.value = reason instanceof Error ? reason.message : t('agentChat.mentionFailed')
      }
    }
    finally { if (!controller.signal.aborted) { loading.value = false } }
  }
  const timer = query ? setTimeout(search, 80) : undefined
  if (!query) { void search() }
  onCleanup(() => { clearTimeout(timer); controller.abort() })
})

function choose(option: AgentMentionKind | AgentMentionCandidate): void
{
  if (!activeQuery.value || composing.value) { return }
  if (typeof option === 'string') { category.value = option; return }
  editor.value?.choose(option, activeQuery.value)
}

function backToCategories(): void
{
  const query = activeQuery.value
  if (!query || composing.value) { return }
  if (query.query) { editor.value?.clearMentionQuery(query) }
  category.value = undefined
}

function onKeydown(event: KeyboardEvent): boolean
{
  if (event.shiftKey || event.ctrlKey || event.altKey || event.metaKey) { return false }
  if (menuOpen.value)
  {
    if (event.key === 'ArrowLeft' && category.value && !activeQuery.value?.query)
    {
      backToCategories()
      return true
    }
    if (event.key === 'Escape') { event.stopPropagation(); detect(); return true }
    if (options.value.length && (event.key === 'ArrowDown' || event.key === 'ArrowUp'))
    {
      const count = options.value.length
      selected.value = (selected.value + (event.key === 'ArrowDown' ? 1 : -1) + count) % count
      document.getElementById(optionId(selected.value))?.scrollIntoView?.({block:'nearest'})
      return true
    }
    if (event.key === 'Enter')
    {
      const item = options.value[selected.value]
      if (item) { choose(item) }
      return true
    }
  }
  if (event.key !== 'Enter') { return false }
  if (props.canCompose && !props.action && input.value.trim()) { form.value?.requestSubmit() }
  return true
}
</script>

<style scoped>
.agent-composer {
  position: relative; display: grid; gap: 5px; padding: 10px; border: var(--agent-border); border-radius: 18px;
  background: rgb(var(--v-theme-surface)); color: rgb(var(--v-theme-on-surface));
}
.agent-input-actions { display: flex; align-items: center; gap: 8px; }
.agent-input-space { flex: 1; }
.agent-mention-trigger,.agent-round {
  appearance: none; -webkit-appearance: none; display: inline-flex; align-items: center; justify-content: center;
  flex: 0 0 36px; width: 36px; height: 36px; margin: 0; padding: 0; border: 0; border-radius: 50%;
  outline: none; box-shadow: none; line-height: 1; cursor: pointer; -webkit-tap-highlight-color: transparent;
}
.agent-mention-trigger { background: transparent; color: rgba(var(--v-theme-on-surface), .74); }
.agent-mention-trigger:hover { background: rgba(var(--v-theme-on-surface), .06); }
.agent-round { background: rgb(var(--v-theme-primary)); color: rgb(var(--v-theme-surface)); }
.agent-round:disabled { opacity: .5; cursor: default; }
.agent-input-actions :deep(.v-icon), .agent-input-actions :deep(.v-icon::before) { line-height: 1; }
.agent-composer:not([data-focus-input="pointer"]) :deep(.agent-input:focus-visible),
.agent-composer:not([data-focus-input="pointer"]) :is(.agent-mention-trigger,.agent-round):focus-visible,
.agent-composer[data-focus-input="keyboard"] :deep(.agent-input:focus),
.agent-composer[data-focus-input="keyboard"] :is(.agent-mention-trigger,.agent-round):focus {
  outline: 2px solid rgb(var(--v-theme-primary)); outline-offset: 1px;
}
</style>
