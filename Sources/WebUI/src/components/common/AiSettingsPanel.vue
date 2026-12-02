<template>
  <div class="settings-grid">
    <ContentCard :title="t('aiSettings.service')">
      <div class="form-stack">
        <v-switch v-model="settings.enabled" :label="t(agent ? 'agentChat.enabled' : 'aiSettings.enabled')" :disabled="disabled"/>
        <v-text-field v-model.number="settings.maxConcurrentJobs" :label="t('providers.concurrency')" :disabled="disabled" type="number" min="1" max="64" step="1"/>
        <v-select v-if="(preset ?? settings.provider) === 'DeepSeek'" v-model="settings.thinkingMode" :label="t('aiSettings.thinkingMode')"
                  :items="thinkingOptions" :disabled="disabled || (effort ?? settings.reasoningEffort) !== 'Default'"/>
        <v-text-field v-model.number="settings.requestTimeoutSeconds" :label="t('aiSettings.requestTimeoutSeconds')"
                      :error-messages="requestTimeoutValid ? '' : t('aiSettings.invalidRequestLimit')"
                      :disabled="disabled" type="number" min="0" step="1"/>
        <v-text-field v-model.number="settings.maxRequestRetries" :label="t('aiSettings.maxRequestRetries')"
                      :error-messages="requestRetriesValid ? '' : t('aiSettings.invalidRequestLimit')"
                      :disabled="disabled" type="number" min="0" step="1"/>
        <v-btn variant="tonal" prepend-icon="mdi-connection" :loading="testing"
               :disabled="disabled || !(model ?? settings.model).trim() || !requestSettingsValid" @click="testConnection">{{
          t('aiSettings.test') }}
        </v-btn>
        <p class="text-body-2 muted">{{ t('aiSettings.testHint') }}</p>
        <v-alert v-if="error" type="error" density="compact">{{ error }}</v-alert>
        <v-alert v-if="testResult" type="success" density="compact">{{ t('aiSettings.tested') }}<br/>{{ usageText }}
        </v-alert>
      </div>
    </ContentCard>
    <ContentCard :title="t('aiSettings.tokenBudget')">
      <div class="form-stack">
        <v-text-field v-if="!agent" v-model.number="settings.tokensPerHour" :label="t('aiSettings.perHour')" :disabled="disabled"
                      type="number" min="1" step="1"/>
        <v-text-field v-if="!agent" v-model.number="settings.minimumTokens" :label="t('aiSettings.minimum')" :disabled="disabled"
                      type="number" min="1" step="1"/>
        <v-text-field v-if="!agent" v-model.number="settings.maximumTokens" :label="t('aiSettings.maximum')" :disabled="disabled"
                      type="number" :min="settings.minimumTokens" step="1"/>
        <v-text-field v-model.number="settings.maxOutputTokens" :label="t('aiSettings.maxOutputTokens')"
                      :disabled="disabled" type="number" min="1" step="1"/>
        <v-text-field v-model.number="settings.contextWindowTokens" :label="t('aiSettings.contextWindowTokens')"
                      :error-messages="contextWindowValid ? '' : t('aiSettings.invalidContextWindow')"
                      :disabled="disabled" type="number" min="0" step="1"/>
        <v-text-field v-model.number="settings.maxModelRequests" :label="t(agent ? 'agentChat.requests' : 'aiSettings.maxModelRequests')"
                      :disabled="disabled" type="number" min="0" step="1"/>
        <v-text-field v-model.number="settings.maxToolCalls" :label="t(agent ? 'agentChat.toolLimit' : 'aiSettings.maxToolCalls')" :disabled="disabled"
                      type="number" min="0" step="1"/>
      </div>
    </ContentCard>
  </div>
</template>

<script setup lang="ts">
import {computed, ref, watch} from 'vue'
import {useI18n} from 'vue-i18n'
import ContentCard from './ContentCard.vue'
import {AiSettingsAPI} from '@/apis/AiSettingsAPI'
import {useAction} from '@/composables/useAction'
import {isValidAiContextWindow, isValidAiRequestLimit, type AiSettings} from '@/models/settings'

const props = defineProps<{ disabled?: boolean; agent?: boolean; model?: string; preset?: string; effort?: string; catalogSignature?: string; testDraft?: () => Promise<{promptTokens: number | null; completionTokens: number | null}> }>()
const settings = defineModel<AiSettings>({required: true})
const {t} = useI18n()
const thinkingOptions = computed(() => [
  {value:'Default',title:t('aiSettings.followModel')}, {value:'Enabled',title:t('aiSettings.thinkingEnabled')},
  {value:'Disabled',title:t('aiSettings.thinkingDisabled')},
])
const contextWindowValid = computed(() => isValidAiContextWindow(settings.value))
const requestTimeoutValid = computed(() => isValidAiRequestLimit(settings.value.requestTimeoutSeconds))
const requestRetriesValid = computed(() => isValidAiRequestLimit(settings.value.maxRequestRetries))
const requestSettingsValid = computed(() => contextWindowValid.value && requestTimeoutValid.value && requestRetriesValid.value)
const {busy: testing, error, run} = useAction()
const testResult = ref<{ promptTokens: number | null; completionTokens: number | null }>()
const configurationSignature = computed(() => JSON.stringify([settings.value, props.catalogSignature]))
let configurationRevision = 0
watch(configurationSignature, () => {
  configurationRevision++
  testResult.value = undefined
  error.value = ''
}, {flush: 'sync'})
const usageText = computed(() => testResult.value?.promptTokens != null && testResult.value?.completionTokens != null
  ? t('aiSettings.used', {
    input: testResult.value.promptTokens,
    output: testResult.value.completionTokens
  }) : t('aiSettings.unavailable'))

function testConnection(): void {
  if (testing.value || !requestSettingsValid.value) {
    return
  }
  testResult.value = undefined
  const revision = configurationRevision
  const signature = configurationSignature.value
  const snapshot = JSON.parse(signature)[0] as AiSettings
  void run(async () => {
    try {
      const result = await (props.testDraft ? props.testDraft() : props.agent ? AiSettingsAPI.testAgent(snapshot) : AiSettingsAPI.test(snapshot))
      if (revision === configurationRevision && signature === configurationSignature.value) {
        testResult.value = result
      }
    } catch (failure) {
      if (revision === configurationRevision && signature === configurationSignature.value) {
        throw failure
      }
    }
  })
}
</script>
