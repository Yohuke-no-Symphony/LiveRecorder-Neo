<template>
  <template v-if="compact">
    <v-menu v-model="menu" location="top start">
      <template #activator="{props:menuProps}">
        <button type="button" v-bind="menuProps" class="preset-trigger" :disabled="disabled || busy"
                :aria-label="selectionLabel + ' · ' + selectedName" :title="selectionLabel + ' · ' + selectedName">
          <v-icon icon="mdi-text-box-outline" size="17" aria-hidden="true"/><span>{{ selectedName }}</span><v-icon icon="mdi-chevron-down" size="14" aria-hidden="true"/>
        </button>
      </template>
      <v-list density="compact" class="preset-menu" :aria-label="selectionLabel">
        <v-list-subheader>{{ selectionLabel }}</v-list-subheader>
        <ContentLoadError v-if="loadError" :message="loadError" @retry="load"/>
        <ContentLoading v-else-if="!catalog"/>
        <v-list-item v-for="item in (catalog ? choices : [])" :key="item.value" :title="item.title" :active="item.value === selected"
                     color="primary" :disabled="!catalog || blocked" @click="select(item.value)">
          <template v-if="item.value === selected" #append><v-icon size="16" icon="mdi-check"/></template>
        </v-list-item>
        <v-divider/>
        <v-list-item prepend-icon="mdi-tune" :title="t('agentPrompts.manager')" @click="manage = true"/>
      </v-list>
    </v-menu>
    <v-dialog v-model="manage" :persistent="busy || libraryBusy" scrollable max-width="660" :aria-label="t('agentPrompts.manager')">
      <ContentCard :title="t('agentPrompts.manager')">
        <template #header-actions>
          <v-btn prepend-icon="mdi-plus" variant="tonal" :disabled="!canCreate" @click="library?.newPreset()">{{ t('agentPrompts.newPreset') }}</v-btn>
        </template>
        <ContentLoadError v-if="loadError" :message="loadError" @retry="load"/>
        <ContentLoading v-else-if="!catalog"/>
        <AgentPresetLibrary v-else ref="library" :catalog="catalog" :disabled="disabled || busy" @updated="applyCatalog" @busy="libraryBusy = $event"/>
        <template #actions><v-btn variant="text" :disabled="busy || libraryBusy" @click="manage = false">{{ t('agentChat.close') }}</v-btn></template>
      </ContentCard>
    </v-dialog>
    <v-snackbar v-model="showError" color="error">{{ error }}</v-snackbar>
  </template>
  <ContentCard v-else :title="t('agentPrompts.personal')">
    <template #header-actions>
        <v-btn prepend-icon="mdi-plus" variant="tonal" :disabled="!canCreate" @click="library?.newPreset()">{{ t('agentPrompts.newPreset') }}</v-btn>
      </template>
    <ContentLoadError v-if="loadError" :message="loadError" @retry="load"/>
    <ContentLoading v-else-if="!catalog"/>
    <div v-else class="form-stack">
      <v-select :model-value="selected" :items="choices" :label="selectionLabel" :disabled="blocked" @update:model-value="select"/>
      <v-alert v-if="error" type="error">{{ error }}</v-alert>
      <AgentPresetLibrary ref="library" :catalog="catalog" :disabled="disabled || busy" @updated="applyCatalog" @busy="libraryBusy = $event"/>
    </div>
  </ContentCard>
</template>
<script setup lang="ts">
import {computed, onMounted, onScopeDispose, ref, watch} from 'vue'
import {useI18n} from 'vue-i18n'
import {PRESET_COUNT_LIMIT, type AgentPresetCatalog} from '@/models/agentPrompts'
import type {AgentConversation} from '@/models/agentChat'
import {AgentPromptAPI} from '@/apis/AgentPromptAPI'
import {useAction} from '@/composables/useAction'
import ContentCard from '@/components/common/ContentCard.vue'
import ContentLoadError from '@/components/common/ContentLoadError.vue'
import ContentLoading from '@/components/common/ContentLoading.vue'
import AgentPresetLibrary from './AgentPresetLibrary.vue'

const props = defineProps<{compact?:boolean; conversation?:AgentConversation; disabled?:boolean}>()
const emit = defineEmits<{account:[id:string|null]; conversation:[value:AgentConversation]; busy:[value:boolean]}>()
const {t} = useI18n()
const catalog = ref<AgentPresetCatalog>(), loadError = ref(''), manage = ref(false), menu = ref(false)
const {busy,error,run} = useAction()
const library = ref<InstanceType<typeof AgentPresetLibrary>>()
const libraryBusy = ref(false)
const blocked = computed(() => !!props.disabled || busy.value || libraryBusy.value)
const canCreate = computed(() => !blocked.value && !!catalog.value && catalog.value.items.length < PRESET_COUNT_LIMIT)
const showError = computed({get:() => !!error.value,set:v => { if (!v) error.value = '' }})
const selectionLabel = computed(() => t(props.conversation ? 'agentPrompts.conversation' : 'agentPrompts.account'))
const selected = computed(() => (props.conversation ? props.conversation.presetId : catalog.value?.lastPresetId) ?? '')
const choices = computed(() => [{value:'',title:t('agentPrompts.globalOnly')}, ...(catalog.value?.items ?? []).map(p => ({value:p.id,title:p.name}))])
const selectedName = computed(() => !catalog.value ? t('agentPrompts.picker') : choices.value.find(p => p.value === selected.value)?.title ?? t('agentPrompts.notFound'))
let disposed = false
watch([busy, libraryBusy], ([selecting,writing]) => emit('busy',selecting || writing), {flush:'sync'})
onScopeDispose(() => { disposed = true; emit('busy',false) })
onMounted(load)
async function load(): Promise<void> {
  loadError.value = ''
  try { applyCatalog(await AgentPromptAPI.presets()) }
  catch (e) { if (!disposed) loadError.value = e instanceof Error ? e.message : t('components.common.operationFailed') }
}
function applyCatalog(value:AgentPresetCatalog): void {
  if (disposed) return
  catalog.value = value
  emit('account',value.lastPresetId)
  const chat = props.conversation
  if (chat?.presetId && !value.items.some(item => item.id === chat.presetId)) {
    emit('conversation',{...chat,presetId:null})
  }
}
async function select(value:string): Promise<void> {
  if (!catalog.value || blocked.value || selected.value === value && (catalog.value.lastPresetId ?? '') === value) return
  const id = value || null, chatId = props.conversation?.id
  await run(async () => {
    if (!chatId) { applyCatalog(await AgentPromptAPI.selectAccount(id)); return }
    const chat = await AgentPromptAPI.selectConversation(chatId,id)
    if (disposed || props.conversation?.id !== chat.id) return
    emit('conversation',chat)
    catalog.value = {...catalog.value!,lastPresetId:id}
    emit('account',id)
  })
}
</script>
<style scoped>
.preset-trigger { display:inline-flex; align-items:center; gap:3px; min-width:0; max-width:min(30%,12rem); flex:0 1 auto; padding:4px; border:0; background:transparent; border-radius:6px; color:rgba(var(--v-theme-on-surface),.72); cursor:pointer; font:inherit; font-size:.8rem; }
.preset-trigger span { overflow:hidden; text-overflow:ellipsis; white-space:nowrap; }
.preset-trigger:focus-visible { outline:2px solid rgb(var(--v-theme-primary)); }
.preset-trigger:hover { background:rgba(var(--v-theme-on-surface),.06); }
.preset-menu { max-height:min(60dvh,26rem); max-width:min(26rem,90vw); overflow:auto; }
@media (max-width:600px) { .preset-trigger span { display:none; } }
</style>
