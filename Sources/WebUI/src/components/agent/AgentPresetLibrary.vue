<template>
  <div class="preset-library">
    <p v-if="!catalog.items.length" class="text-body-2 muted">{{ t('agentPrompts.noPresets') }}</p>
    <div v-for="item in catalog.items" :key="item.id" class="preset-row">
      <span>{{ item.name }}</span>
      <v-btn icon="mdi-pencil-outline" size="small" variant="text" :disabled="locked" :aria-label="t('agentPrompts.edit') + ' · ' + item.name" @click="edit(item)"/>
      <v-btn icon="mdi-delete-outline" size="small" variant="text" :disabled="locked" :aria-label="t('agentPrompts.remove') + ' · ' + item.name" @click="askDelete(item)"/>
    </div>
  </div>
  <v-dialog v-model="editorOpen" :persistent="busy" scrollable max-width="720" :aria-labelledby="titleId">
    <ContentCard :title-id="titleId" :title="t(editingId ? 'agentPrompts.edit' : 'agentPrompts.newPreset')">
      <form :id="formId" class="form-stack" @submit.prevent="save">
        <v-text-field v-model="name" autofocus :label="t('agentPrompts.name')" :maxlength="PRESET_NAME_LIMIT" :disabled="busy"/>
        <MarkdownSourceEditor v-if="editorOpen" :model-value="text" @update:model-value="changeText" :label="t('agentPrompts.source')" :limit="AGENT_PROMPT_LIMIT" :disabled="busy"/>
        <ContentLoadError v-if="templateError" :message="templateError" @retry="readTemplate"/>
        <v-alert v-if="error" type="error">{{ error }}</v-alert>
      </form>
      <template #actions>
        <v-btn variant="text" :disabled="busy" @click="editorOpen = false">{{ t('components.common.cancel') }}</v-btn>
        <v-btn type="submit" :form="formId" color="primary" :loading="busy" :disabled="busy || !valid">{{ t('agentPrompts.save') }}</v-btn>
      </template>
    </ContentCard>
  </v-dialog>
  <ConfirmDialog v-model="deleteOpen" :title="t('agentPrompts.remove')" :message="t('agentPrompts.deleteMessage',{name:deleting?.name})"
                 :action-label="t('agentPrompts.remove')" :busy="busy" :error="error" danger @confirm="remove"/>
</template>
<script setup lang="ts">
import {computed, defineAsyncComponent, onScopeDispose, ref, useId, watch} from 'vue'
import {useI18n} from 'vue-i18n'
import {AgentPromptAPI} from '@/apis/AgentPromptAPI'
import {AGENT_PROMPT_LIMIT, PRESET_NAME_LIMIT, type AgentPresetCatalog, type AgentPromptPreset} from '@/models/agentPrompts'
import {useAction} from '@/composables/useAction'
import ContentLoadError from '@/components/common/ContentLoadError.vue'
import ContentCard from '@/components/common/ContentCard.vue'
import ConfirmDialog from '@/components/common/ConfirmDialog.vue'
const MarkdownSourceEditor = defineAsyncComponent(() => import('@/components/common/MarkdownSourceEditor.vue'))
const props = defineProps<{catalog:AgentPresetCatalog; disabled?:boolean}>()
const emit = defineEmits<{updated:[catalog:AgentPresetCatalog]; busy:[value:boolean]}>()
const {t} = useI18n()
const {busy,error,run} = useAction()
watch(busy, v => emit('busy',v), {flush:'sync'})
const titleId = useId(), formId = useId(), editorOpen = ref(false)
const editingId = ref(''), name = ref(''), text = ref(''), deleting = ref<AgentPromptPreset>()
const templateError = ref('')
let templateRequest: AbortController | undefined
function cancelTemplate(): void {
  templateRequest?.abort()
  templateRequest = undefined
  templateError.value = ''
}
watch(editorOpen, open => { if (!open) cancelTemplate() }, {flush:'sync'})
onScopeDispose(cancelTemplate)
function changeText(value:string): void {
  if (value !== text.value) { cancelTemplate(); text.value = value }
}
async function readTemplate(): Promise<void> {
  cancelTemplate()
  if (editingId.value || !editorOpen.value) return
  const request = new AbortController()
  templateRequest = request
  try {
    const template = await AgentPromptAPI.template(request.signal)
    if (!request.signal.aborted) text.value = template.text
  } catch (e) {
    if (!request.signal.aborted) templateError.value = e instanceof Error ? e.message : t('components.common.operationFailed')
  } finally {
    if (templateRequest === request) templateRequest = undefined
  }
}
const locked = computed(() => props.disabled || busy.value)
const valid = computed(() => !!name.value.trim() && name.value.length <= PRESET_NAME_LIMIT && !!text.value.trim() && text.value.length <= AGENT_PROMPT_LIMIT)
const deleteOpen = computed({get:() => !!deleting.value,set:v => { if (!v) deleting.value = undefined }})
function edit(item?: AgentPromptPreset): void {
  error.value = ''
  cancelTemplate()
  editingId.value = item?.id ?? ''
  name.value = item?.name ?? ''
  text.value = item?.text ?? ''
  editorOpen.value = true
  if (!item) void readTemplate()
}
defineExpose({newPreset:() => edit()})
function askDelete(item:AgentPromptPreset): void { error.value = ''; deleting.value = item }
async function save(): Promise<void> {
  if (!valid.value || locked.value) return
  await run(async () => {
    const catalog = editingId.value ? await AgentPromptAPI.update(editingId.value,name.value.trim(),text.value) : await AgentPromptAPI.create(name.value.trim(),text.value)
    emit('updated',catalog)
    editorOpen.value = false
  })
}
async function remove(): Promise<void> {
  if (locked.value || !deleting.value) return
  const id = deleting.value.id
  await run(async () => { emit('updated',await AgentPromptAPI.delete(id)); deleting.value = undefined })
}
</script>
<style scoped>
.preset-library { display:grid; gap:8px; }
.preset-row { display:flex; align-items:center; gap:4px; min-width:0; }
.preset-row span { flex:1; min-width:0; overflow-wrap:anywhere; }
</style>
