<template>
  <div ref="root" class="model-picker" @focusout="leave" @keydown.esc.stop.prevent="escape">
    <button ref="trigger" type="button" class="picker-trigger" :disabled="disabled || running || !hasModels"
            :title="modelTitle" :aria-label="t('agentChat.model') + ' · ' + modelTitle"
            aria-haspopup="dialog" :aria-expanded="open" :aria-controls="open ? panelId : undefined" @click="toggle">
      <span>{{ modelName || t('agentChat.defaultModel') }}</span>
      <span v-if="efforts.length > 1" class="trigger-effort">{{ effortLabel(effort) }}</span>
      <v-icon v-if="hasModels && !running" icon="mdi-chevron-down" size="15"/>
    </button>
    <div v-if="open" :id="panelId" class="picker-panel" role="dialog" :aria-label="t('agentChat.model')">
      <div v-if="efforts.length > 1" class="effort-head">
        <v-icon icon="mdi-lightning-bolt-outline" size="17" aria-hidden="true"/>
        <strong>{{ effortLabel(effort) }}</strong>
        <button type="button" class="effort-reset" :aria-label="t('agentChat.resetEffort')" :title="t('agentChat.resetEffort')"
                :disabled="effort === fallbackEffort" @click="reasoningEffort = fallbackEffort">
          <v-icon icon="mdi-restore" size="17"/>
        </button>
      </div>
      <button ref="modelButton" type="button" class="model-toggle" :aria-expanded="expanded" aria-haspopup="listbox"
              :aria-controls="expanded ? optionsId : undefined" @click="toggleModels" @keydown.down.prevent="openModels">
        <span>{{ modelName || t('agentChat.defaultModel') }}</span><v-icon :icon="expanded ? 'mdi-chevron-down' : 'mdi-chevron-right'" size="16"/>
      </button>
      <div v-if="expanded" :id="optionsId" role="listbox" class="model-options" :aria-label="t('agentChat.model')" @keydown="navigateOptions">
        <div v-for="group in groups" :key="group.id" role="group" :aria-label="group.name">
          <div v-if="group.name" class="provider-name">{{ group.name }}</div>
          <button v-for="item in group.models" :key="item.id" type="button" role="option" tabindex="-1"
                  :aria-selected="current(group.id, item.id)" @click="select(group.id, item)">
            <span>{{ item.id }}</span><v-icon v-if="current(group.id, item.id)" icon="mdi-check" size="16"/>
          </button>
        </div>
      </div>
      <div v-if="efforts.length > 1" class="effort-track" :style="{'--level-center':thumbCenter}">
        <span class="effort-fill"/><span class="effort-dots"><i v-for="level in efforts" :key="level"/></span><span class="effort-thumb"/>
        <input type="range" :min="0" :max="efforts.length - 1" step="1" :value="efforts.indexOf(effort)"
               :aria-label="t('aiSettings.reasoningEffort')" :aria-valuetext="effortLabel(effort)"
               @input="reasoningEffort = efforts[Number(($event.target as HTMLInputElement).value)]"/>
      </div>
    </div>
  </div>
</template>

<script setup lang="ts">
import {computed, nextTick, onMounted, onScopeDispose, ref, useId, watch} from 'vue'
import {useI18n} from 'vue-i18n'
import type {AgentModelProvider} from '@/models/agentChat'

const props = defineProps<{models?: string[]; defaultModel?: string; providers?: AgentModelProvider[]; defaultProviderId?: string
  defaultReasoningEffort?: string; disabled: boolean; running: boolean}>()
const model = defineModel<string>('model')
const providerId = defineModel<string>('providerId')
const reasoningEffort = defineModel<string>('reasoningEffort')
const {t} = useI18n()
const root = ref<HTMLElement>()
const trigger = ref<HTMLButtonElement>()
const modelButton = ref<HTMLButtonElement>()
const open = ref(false)
const expanded = ref(false)
const panelId = useId(), optionsId = useId()
const groups = computed(() => props.providers?.length ? props.providers.filter(p => p.models.length) : [{
  id:'',name:'',defaultModel:props.defaultModel || '',models:(props.models || []).map(id => ({id,reasoningEfforts:[] as string[]})),
}])
const hasModels = computed(() => groups.value.some(group => group.models.length))
const provider = computed(() => {
  const chosen = (props.running ? props.defaultProviderId : providerId.value || props.defaultProviderId) ?? ''
  return groups.value.find(item => item.id === chosen)
})
const modelName = computed(() => {
  const configured = (provider.value?.id || undefined) === props.defaultProviderId ? props.defaultModel : provider.value?.defaultModel
  return (!props.running && model.value) || configured || props.defaultModel || ''
})
const modelTitle = computed(() => [provider.value?.name, modelName.value].filter(Boolean).join(' · ') || t('agentChat.defaultModel'))
const efforts = computed(() => provider.value?.models.find(item => item.id === modelName.value)?.reasoningEfforts ?? [])
const fallbackEffort = computed(() => {
  const configured = provider.value?.id === props.defaultProviderId && modelName.value === props.defaultModel ? props.defaultReasoningEffort : undefined
  const preferred = configured || 'Default'
  return efforts.value.includes(preferred) ? preferred : efforts.value[0] || 'Default'
})
const effort = computed(() => !props.running && reasoningEffort.value && efforts.value.includes(reasoningEffort.value) ? reasoningEffort.value : fallbackEffort.value)
const thumbCenter = computed(() => {
  const fraction = efforts.value.indexOf(effort.value) / (efforts.value.length - 1)
  return 'calc(' + fraction * 100 + '% + ' + (0.5 - fraction) * 28 + 'px)'
})
const effortLabel = (level: string) => t('providers.effortLevels.' + level)
const current = (id: string, name: string) => provider.value?.id === id && modelName.value === name

function close(restore = false): void
{
  if (!open.value) { return }
  open.value = expanded.value = false
  if (restore) { trigger.value?.focus() }
}
function toggle(): void
{
  if (open.value) { close(); return }
  open.value = true
  void nextTick(() => modelButton.value?.focus())
}
function openModels(): void
{
  expanded.value = true
  void nextTick(() => {
    const scope = root.value
    const option = scope?.querySelector<HTMLButtonElement>('[role=option][aria-selected=true]') || scope?.querySelector<HTMLButtonElement>('[role=option]')
    option?.focus()
  })
}
function toggleModels(): void
{
  if (expanded.value) { expanded.value = false }
  else { openModels() }
}
function escape(): void
{
  if (!expanded.value) { close(true); return }
  expanded.value = false
  modelButton.value?.focus()
}
function navigateOptions(event: KeyboardEvent): void
{
  if (!['ArrowUp','ArrowDown','Home','End'].includes(event.key)) { return }
  const rows = Array.from(root.value!.querySelectorAll<HTMLButtonElement>('[role=option]'))
  const at = rows.indexOf(document.activeElement as HTMLButtonElement)
  const next = event.key === 'Home' ? 0 : event.key === 'End' ? rows.length - 1 : (at + (event.key === 'ArrowDown' ? 1 : -1) + rows.length) % rows.length
  event.preventDefault()
  rows[next]?.focus()
}
function select(id: string, item: AgentModelProvider['models'][number]): void
{
  providerId.value = id || undefined
  model.value = item.id
  if (reasoningEffort.value && !item.reasoningEfforts.includes(reasoningEffort.value))
  {
    reasoningEffort.value = item.reasoningEfforts.includes('Default') ? 'Default' : item.reasoningEfforts[0]
  }
  expanded.value = false
  modelButton.value?.focus()
}
function outside(event: Event): void
{
  if (event.target instanceof Node && !root.value?.contains(event.target)) { close() }
}
function leave(event: FocusEvent): void
{
  if (event.relatedTarget instanceof Node && !root.value?.contains(event.relatedTarget)) { close() }
}
watch(() => [props.disabled, props.running, hasModels.value], () => { if (props.disabled || props.running || !hasModels.value) { close() } })
onMounted(() => document.addEventListener('pointerdown', outside, true))
onScopeDispose(() => document.removeEventListener('pointerdown', outside, true))
</script>

<style scoped>
.model-picker { min-width:0; max-width:65%; }
.model-picker button { appearance:none; -webkit-appearance:none; color:inherit; background:transparent; border:0; box-shadow:none; font:inherit; cursor:pointer; }
.model-picker button:disabled { cursor:default; }
.picker-trigger { display:flex; align-items:center; gap:4px; max-width:100%; min-height:36px; padding:0 4px; border-radius:6px; font-size:.82rem !important; }
.picker-trigger span,.model-toggle span,.model-options button span { overflow:hidden; white-space:nowrap; text-overflow:ellipsis; }
.trigger-effort { color:rgba(var(--v-theme-on-surface),.65); }
.picker-panel {
  position:absolute; inset-inline-end:8px; bottom:calc(100% + 6px); z-index:3; width:min(270px,calc(100% - 16px));
  max-height:min(440px,60dvh); overflow:auto; overscroll-behavior:contain; color:rgb(var(--v-theme-on-surface));
  border:1px solid rgba(var(--v-theme-on-surface),.14); border-radius:17px; padding:9px 12px 12px;
  background:rgb(var(--v-theme-surface)); box-shadow:0 6px 26px rgba(0,0,0,.18);
}
.effort-head { display:grid; grid-template-columns:30px 1fr 30px; align-items:center; color:rgba(var(--v-theme-on-surface),.62); }
.effort-head > .v-icon { justify-self:center; }
.effort-head strong { justify-self:center; color:var(--agent-emphasis); font-size:1rem; font-weight:650; }
.effort-reset { display:grid; place-items:center; width:30px; height:30px; padding:0; border-radius:50%; }
.effort-reset:disabled { opacity:.5; }
.model-toggle { display:flex; align-items:center; justify-content:center; gap:3px; width:100%; min-height:27px; padding:2px 6px; border-radius:6px; font-size:.88rem !important; }
.picker-trigger:hover:not(:disabled),.model-toggle:hover,.effort-reset:hover:not(:disabled) { background:rgba(var(--v-theme-on-surface),.065); }
.model-options { max-height: min(220px,26dvh); margin:5px 0; overflow:auto; overscroll-behavior:contain; }
.provider-name { padding:7px 8px 2px; font-size:.75rem; color:rgba(var(--v-theme-on-surface),.62); }
.model-options button { width:100%; padding:6px 8px; display:flex; align-items:center; justify-content:space-between; gap:6px; border-radius:6px; text-align:start; font-size:.85rem; }
.model-options button:hover,.model-options button:focus-visible { background:rgba(var(--v-theme-on-surface),.065); }
.model-options button[aria-selected=true] { font-weight:600; color:var(--agent-emphasis); }
.effort-track { position:relative; height:26px; margin:10px 0 1px; border-radius:20px; background:rgba(var(--v-theme-on-surface),.16); }
.effort-fill { position:absolute; inset:0 auto 0 0; width:var(--level-center); border-radius:20px 0 0 20px; background:rgb(var(--v-theme-primary)); }
.effort-dots { pointer-events:none; position:absolute; display:flex; align-items:center; justify-content:space-between; inset:0 12px; }
.effort-dots i { width:4px; height:4px; background:rgba(var(--v-theme-on-surface),.4); border-radius:50%; }
.effort-thumb { position:absolute; top:50%; left:var(--level-center); width:28px; height:28px; border:2px solid rgb(var(--v-theme-primary)); border-radius:50%; transform:translate(-50%,-50%); background:rgb(var(--v-theme-surface)); box-shadow:0 1px 4px rgba(0,0,0,.19); }
.effort-track input { appearance:none; -webkit-appearance:none; position:absolute; inset:0; width:100%; height:100%; margin:0; opacity:0; cursor:pointer; }
.effort-track input::-webkit-slider-thumb { appearance:none; -webkit-appearance:none; width:28px; height:28px; }
.effort-track input::-moz-range-thumb { width:28px; height:28px; border:0; }
.model-picker button:focus-visible,.effort-track:has(input:focus-visible) { outline:2px solid rgb(var(--v-theme-primary)); outline-offset:1px; }
</style>
