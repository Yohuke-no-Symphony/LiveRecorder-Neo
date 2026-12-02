<template>
  <form ref="form" class="agent-composer" :data-focus-input="focusInput" @pointerdown.capture="focusInput = 'pointer'" @submit.prevent="emit('submit')"
        @focusout="onFocusOut">
    <AgentMessageEditor ref="editor" :text="input" :mentions="mentions" :editable="canCompose && !action"
      :label="label" :placeholder="t(canCancel ? 'agentChat.steer' : 'agentChat.prompt')"
      :list-id="activeQuery ? listId : undefined" :active-option="activeQuery && items.length ? optionId(selected) : undefined"
      :handle-key="onKeydown" @change="updateInput" @query="detect"/>
    <div class="agent-input-actions">
      <button type="button" class="agent-mention-trigger" :title="t('agentChat.mentionCandidates')" :aria-label="t('agentChat.mentionCandidates')"
              :disabled="!canCompose || !!action" @mousedown.prevent @click="editor?.insertMention()"><v-icon icon="mdi-at" size="19"/></button>
      <span class="agent-input-space"/>
      <AgentModelPicker v-model:model="model" v-model:provider-id="providerId" v-model:reasoning-effort="reasoningEffort"
        :models="models" :default-model="defaultModel" :providers="providers" :default-provider-id="defaultProviderId"
        :default-reasoning-effort="defaultReasoningEffort" :disabled="!!action || !canCompose" :running="canCancel"/>
      <button v-if="canCancel" type="button" class="agent-round" :aria-label="t('agentChat.stop')" :title="t('agentChat.stop')"
              :disabled="!!action" @click="emit('cancel')"><v-icon icon="mdi-stop" size="18"/></button>
      <button v-if="!canCancel || input.trim()" type="submit" class="agent-round" :aria-label="sendLabel" :title="sendLabel"
              :disabled="!canCompose || !input.trim() || !!action" @mousedown.prevent><v-icon icon="mdi-arrow-up" size="21"/></button>
    </div>
    <div v-if="activeQuery" class="agent-mention-menu">
      <ul :id="listId" role="listbox" :aria-label="t('agentChat.mentionCandidates')" :aria-busy="loading">
        <li v-for="(item, index) in items" :id="optionId(index)" :key="item.kind + item.id"
            role="option" :aria-selected="index === selected" @mousedown.prevent @click="choose(item)">
          <span class="agent-mention-name">{{ item.name }}</span>
          <span class="agent-mention-identity">{{ t(item.kind === 'room' ? 'agentChat.mentionRoom' : 'agentChat.mentionUser') }} · {{ item.id }}</span>
        </li>
      </ul>
      <p v-if="!items.length" role="status">{{ error || t(loading ? 'agentChat.mentionLoading' : 'agentChat.mentionNoMatch') }}</p>
    </div>
  </form>
</template>

<script setup lang="ts">
import {onMounted, onScopeDispose, ref, shallowRef, useId, watch} from 'vue'
import {useI18n} from 'vue-i18n'
import {AgentAPI} from '@/apis/AgentAPI'
import type {AgentMention, AgentMentionCandidate, AgentModelProvider} from '@/models/agentChat'
import type {MentionQuery} from './agentMentions'
import AgentMessageEditor from './AgentMessageEditor.vue'
import AgentModelPicker from './AgentModelPicker.vue'

const props = defineProps<{label: string; sendLabel: string; models?: string[]; defaultModel?: string; providers?: AgentModelProvider[]
  defaultProviderId?: string; defaultReasoningEffort?: string; mentionScope?: string; canCompose: boolean; canCancel: boolean; action?: 'send' | 'cancel'}>()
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
  const old = activeQuery.value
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
watch(() => [props.mentionScope, props.canCompose, props.action], resetSearch)
watch(() => activeQuery.value?.query, (query, _, onCleanup) => {
  selected.value = 0
  error.value = ''
  if (query === undefined) { loading.value = false; items.value = []; return }
  const exact = cache.get(query)
  if (exact && exact.expires > Date.now()) { items.value = exact.items; loading.value = false; return }
  const searchTerm = query
  const term = searchTerm.toLocaleLowerCase()
  items.value = items.value.filter(candidate => candidate.name.toLocaleLowerCase().includes(term) || candidate.id.includes(term))
  loading.value = true
  const controller = new AbortController()
  async function search(): Promise<void>
  {
    try
    {
      const page = await AgentAPI.mentions(searchTerm, controller.signal)
      if (controller.signal.aborted) { return }
      items.value = page.items
      if (cache.size >= 12) { cache.delete(cache.keys().next().value!) }
      cache.set(searchTerm, {items:page.items, expires:Date.now() + 15000})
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
}, {flush:'sync'})

function choose(item: AgentMentionCandidate): void
{
  if (activeQuery.value) { editor.value?.choose(item, activeQuery.value) }
}

function onKeydown(event: KeyboardEvent): boolean
{
  if (event.shiftKey || event.ctrlKey || event.altKey || event.metaKey) { return false }
  if (activeQuery.value)
  {
    if (event.key === 'Escape') { event.stopPropagation(); detect(); return true }
    if (items.value.length && (event.key === 'ArrowDown' || event.key === 'ArrowUp'))
    {
      const count = items.value.length
      selected.value = (selected.value + (event.key === 'ArrowDown' ? 1 : -1) + count) % count
      document.getElementById(optionId(selected.value))?.scrollIntoView?.({block:'nearest'})
      return true
    }
    if (event.key === 'Enter')
    {
      const item = items.value[selected.value]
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
  position: relative; display: grid; gap: 5px; padding: 10px; border: 0; border-radius: 18px;
  background: var(--agent-input-surface, rgb(var(--v-theme-surface))); color: inherit;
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
.agent-mention-menu {
  position: absolute;
  z-index: 1;
  inset-inline: 0;
  inset-block-end: calc(100% + 6px);
  max-block-size: min(16rem, 30dvh);
  overflow-y: auto;
  overscroll-behavior: contain;
  background: rgb(var(--v-theme-surface));
  color: rgb(var(--v-theme-on-surface));
  border: 1px solid rgba(var(--v-theme-on-surface), .18);
  border-radius: var(--v-border-radius-md, 8px);
  box-shadow: 0 4px 14px rgba(0, 0, 0, .16);
}

.agent-mention-menu ul { padding: 0; list-style: none; }
.agent-mention-menu li, .agent-mention-menu p { padding: 8px 12px; }
.agent-mention-menu li {
  display: flex;
  align-items: baseline;
  flex-wrap: wrap;
  justify-content: space-between;
  gap: 0 8px;
  cursor: pointer;
}
.agent-mention-menu li[aria-selected="true"], .agent-mention-menu li:hover {
  background: rgba(var(--v-theme-primary), .12);
}
.agent-mention-name { overflow-wrap: anywhere; }
.agent-mention-identity, .agent-mention-menu p {
  font-size: .8125rem;
  color: rgba(var(--v-theme-on-surface), .76);
}
</style>
