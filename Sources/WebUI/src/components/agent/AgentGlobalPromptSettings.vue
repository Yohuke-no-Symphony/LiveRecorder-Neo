<template>
  <v-card class="global-prompt-setting">
    <CardHeader :title="t('agentPrompts.global')">
      <template #actions><v-btn variant="tonal" prepend-icon="mdi-text-box-edit-outline" :disabled="disabled" @click="open">{{ t('agentPrompts.globalEdit') }}</v-btn></template>
    </CardHeader>
  </v-card>
  <v-dialog v-model="opened" max-width="780" scrollable :persistent="busy" :aria-labelledby="titleId">
    <ContentCard :title-id="titleId" :title="t('agentPrompts.globalEdit')">
      <ContentLoadError v-if="loadError" :message="loadError" @retry="read"/>
      <ContentLoading v-else-if="!saved"/>
      <form v-else :id="formId" @submit.prevent="save">
        <MarkdownSourceEditor v-model="draft" :label="t('agentPrompts.source')" :limit="AGENT_PROMPT_LIMIT" :disabled="busy"/>
      </form>
      <v-alert v-if="error" class="mt-2" type="error">{{ error }}</v-alert>
      <template #actions>
        <v-btn variant="text" prepend-icon="mdi-restore" :disabled="busy || !saved || saved.text === saved.defaultText && draft === saved.defaultText"
               @click="confirmReset = true">{{ t('agentPrompts.restore') }}</v-btn>
        <v-spacer/>
        <v-btn variant="text" :disabled="busy" @click="opened = false">{{ t('components.common.cancel') }}</v-btn>
        <v-btn :form="formId" type="submit" color="primary" :loading="busy && !confirmReset"
               :disabled="!canSave || busy">{{ t('agentPrompts.save') }}</v-btn>
      </template>
    </ContentCard>
  </v-dialog>
  <ConfirmDialog v-model="confirmReset" :title="t('agentPrompts.restore')" :message="t('agentPrompts.restoreMessage')"
                 :action-label="t('agentPrompts.restore')" :busy="busy" :error="error" @confirm="restore"/>
</template>
<script setup lang="ts">
import {computed, defineAsyncComponent, ref, useId} from 'vue'
import {useI18n} from 'vue-i18n'
import {AgentPromptAPI} from '@/apis/AgentPromptAPI'
import {AGENT_PROMPT_LIMIT, type AgentGlobalPrompt} from '@/models/agentPrompts'
import {useAction} from '@/composables/useAction'
import CardHeader from '@/components/common/CardHeader.vue'
import ContentCard from '@/components/common/ContentCard.vue'
import ContentLoading from '@/components/common/ContentLoading.vue'
import ContentLoadError from '@/components/common/ContentLoadError.vue'
import ConfirmDialog from '@/components/common/ConfirmDialog.vue'
const MarkdownSourceEditor = defineAsyncComponent(() => import('@/components/common/MarkdownSourceEditor.vue'))
defineProps<{disabled?:boolean}>()
const {t} = useI18n()
const titleId = useId(), formId = useId()
const opened = ref(false), confirmReset = ref(false), saved = ref<AgentGlobalPrompt>(), draft = ref('')
const {busy,error,run} = useAction()
const loadError = ref('')
const canSave = computed(() => saved.value && draft.value !== saved.value.text && draft.value.trim() && draft.value.length <= AGENT_PROMPT_LIMIT)
let revision = 0
function open(): void { opened.value = true; error.value = ''; void read() }
async function read(): Promise<void> {
  const ticket = ++revision
  saved.value = undefined
  loadError.value = ''
  try {
    const result = await AgentPromptAPI.global()
    if (ticket === revision) { saved.value = result; draft.value = result.text }
  } catch (e) {
    if (ticket === revision) { loadError.value = e instanceof Error ? e.message : t('components.common.operationFailed') }
  }
}
async function save(): Promise<void> {
  if (busy.value || !canSave.value) return
  await run(async () => { saved.value = await AgentPromptAPI.saveGlobal(draft.value); opened.value = false })
}
async function restore(): Promise<void> {
  if (busy.value) return
  await run(async () => {
    saved.value = await AgentPromptAPI.resetGlobal()
    draft.value = saved.value.text
    confirmReset.value = false
  })
}
</script>

<style scoped>
.global-prompt-setting :deep(.card-header) { flex-wrap:nowrap; }
</style>
