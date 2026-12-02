<template>
  <PageHeader :title="t('shell.settings.title')">
    <v-btn color="primary" prepend-icon="mdi-check" :loading="saving" :disabled="tab === 'ai' ? !aiConfiguration : !settings" @click="save">{{
      t('shell.settings.save') }}
    </v-btn>
  </PageHeader>
  <ContentLoadError v-if="error" class="mb-6" :message="error" @retry="loadSettings"/>
  <v-alert v-if="saveError" type="error" class="mb-6">{{ saveError }}</v-alert>
  <v-tabs v-model="tab" color="primary" show-arrows class="mb-6">
      <v-tab value="general">{{ t('shell.settings.general') }}</v-tab>
      <v-tab value="recording">{{ t('shell.settings.recording') }}</v-tab>
      <v-tab value="media">{{ t('shell.settings.media') }}</v-tab>
      <v-tab value="transcoding">{{ t('transcoding.title') }}</v-tab>
      <v-tab value="bandwidth">{{ t('bandwidthSettings.title') }}</v-tab>
      <v-tab value="registration">{{ t('shell.settings.registration') }}</v-tab>
      <v-tab value="smtp">{{ t('shell.settings.mail') }}</v-tab>
      <v-tab value="oauth">{{ t('shell.settings.oauth') }}</v-tab>
      <v-tab value="ai">{{ t('providers.settings') }}</v-tab>
      <v-tab value="operations">{{ t('shell.nav.operationsAnalytics') }}</v-tab>
  </v-tabs>
  <div v-if="tab === 'general'" class="settings-grid">
      <ContentCard v-if="settings || !error" :title="t('shell.settings.interface')">
        <FormLoading v-if="!settings" :rows="['field', 'hinted-field']" :label="t('shell.settings.interface')"/>
        <div v-else class="form-stack">
          <LanguageSelect :model-value="settings.defaultLanguage" :disabled="saving"
                          @update:model-value="selectDefaultLanguage"/>
          <v-text-field v-model="settings.publicWebUrl" :label="t('passwordReset.publicWebUrl')"
                        :hint="t('passwordReset.publicWebUrlDescription')" persistent-hint type="url" :disabled="saving"
                        autocomplete="url"/>
        </div>
      </ContentCard>
      <ContentCard v-if="settings || !error" :title="t('shell.settings.playbackPreview')">
        <FormLoading v-if="!settings" :rows="['field']" :label="t('shell.settings.playbackPreview')"/>
        <div v-else class="form-stack">
          <v-text-field v-model="settings.translationDanmuPattern" :label="t('shell.settings.translationDanmuPattern')"
                        :disabled="saving" spellcheck="false" autocomplete="off"/>
        </div>
      </ContentCard>
      <ContentCard :title="t('components.dataDirectories.title')">
        <DataDirectorySettings v-if="paths" :paths="paths" @saved="paths = $event"/>
        <ContentLoadError v-else-if="pathsError" :message="pathsError" @retry="loadPaths"/>
        <FormLoading v-else :rows="['field', 'field', 'field', 'note']" :label="t('components.dataDirectories.title')"/>
      </ContentCard>
  </div>
  <template v-else-if="tab === 'ai'">
    <ContentLoadError v-if="aiError" :message="aiError" @retry="loadAi"/>
    <div v-else-if="aiConfiguration" class="form-stack">
      <AiProviderSettings id="providers" v-model="aiConfiguration.catalog" :disabled="saving"/>
      <section v-for="role in aiRoles" :key="role" :id="role" class="form-stack">
        <h2 class="text-h6">{{ t(role === 'agent' ? 'providers.agentRuntime' : 'providers.analyticsRuntime') }}</h2>
        <AiProviderAssignments v-model="aiConfiguration.catalog" :agent="role === 'agent'" :disabled="saving"/>
        <AiSettingsPanel v-model="aiConfiguration[role]" :agent="role === 'agent'" :disabled="saving"
                         :model="assignmentModel(role)" :preset="assignedProvider(role)?.preset"
                         :effort="role === 'agent' ? aiConfiguration.catalog.agentDefaultReasoningEffort : aiConfiguration.catalog.analyticsReasoningEffort" :catalog-signature="JSON.stringify(aiConfiguration.catalog)"
                         :test-draft="() => AiSettingsAPI.testConfiguration(role, aiConfiguration!)"/>
        <AgentGlobalPromptSettings v-if="role === 'agent'" :disabled="saving"/>
      </section>
    </div>
    <SettingsTabLoading v-else tab="ai"/>
  </template>
  <SettingsTabLoading v-else-if="!settings && !error" :tab="tab"/>
  <template v-else-if="settings">
    <div v-if="tab === 'recording'" class="settings-grid">
      <ContentCard :title="t('shell.settings.recordingSettings')">
        <div class="form-stack">
          <v-select v-model="settings.quality" :label="t('shell.settings.quality')" :items="qualityOptions"/>
          <v-switch v-model="settings.recordDanmu" :label="t('shell.settings.recordDanmu')"/>
          <v-text-field v-model.number="segmentGiB" :label="t('shell.settings.segmentSize')" type="number" min="0.1"
                        step="0.5"/>
          <v-text-field v-model.number="settings.monitorIntervalSeconds" :label="t('shell.settings.monitorInterval')"
                        type="number" min="5"/>
          <v-text-field v-model.number="settings.sessionGraceMinutes" :label="t('shell.settings.sessionGrace')"
                        type="number" min="1"/>
          <v-text-field v-model.number="settings.streamDisconnectTimeoutMinutes"
                        :label="t('shell.settings.streamDisconnectTimeout')"
                        :hint="t('shell.settings.streamDisconnectTimeoutDescription')" persistent-hint type="number"
                        min="1" max="1440" step="1"/>
        </div>
      </ContentCard>
      <ContentCard :title="t('shell.settings.filesAndTools')">
        <div class="form-stack">
          <v-text-field v-model="settings.timeZone" :label="t('shell.settings.timeZone')"/>
          <v-text-field v-model="settings.ffmpegPath" :label="t('shell.settings.ffmpeg')"/>
          <v-text-field v-model="settings.ffprobePath" :label="t('shell.settings.ffprobe')"/>
        </div>
      </ContentCard>
    </div>
    <div v-else-if="tab === 'media'" class="settings-grid">
      <ContentCard :title="t('shell.settings.retention')">
        <div class="form-stack">
          <v-text-field v-model.number="settings.recordingRetentionDays" :label="t('shell.settings.recordingRetention')"
                        :hint="t('shell.settings.recordingRetentionDescription')" persistent-hint type="number" min="0"
                        max="3650" step="1"/>
          <v-text-field v-model.number="settings.clipRetentionDays" :label="t('shell.settings.clipRetention')"
                        type="number" min="1"/>
          <v-text-field v-model.number="settings.trashRetentionDays" :label="t('shell.settings.trashRetention')"
                        :hint="t('shell.settings.trashRetentionDescription')" persistent-hint type="number" min="0"
                        max="3650" step="1"/>
          <v-text-field v-model.number="settings.taskLogRetentionDays" :label="t('shell.settings.taskLogRetention')"
                        :hint="t('shell.settings.taskLogRetentionDescription')" persistent-hint type="number" min="0"
                        max="3650" step="1" :disabled="saving"/>
          <v-text-field v-model.number="settings.cacheRetentionMinutes" :label="t('shell.settings.cacheRetention')"
                        type="number" min="1"/>
        </div>
      </ContentCard>
      <ContentCard :title="t('shell.settings.resourceLimits')">
        <div class="form-stack">
          <v-text-field v-model.number="cacheGiB" :label="t('shell.settings.cacheLimit')" type="number" min="1"/>
          <v-text-field v-model.number="minimumFreeGiB" :label="t('shell.settings.minimumFree')" type="number" min="1"/>
          <v-text-field v-model.number="settings.mediaConcurrency" :label="t('shell.settings.mediaConcurrency')"
                        type="number" min="1" max="32"/>
          <v-text-field v-model.number="settings.playbackConcurrency" :label="t('shell.settings.playbackConcurrency')"
                        type="number" min="1" max="32"/>
        </div>
      </ContentCard>
    </div>
    <TranscodingSettingsPanel v-else-if="tab === 'transcoding' && settings.transcoding" v-model="settings.transcoding"
                              :disabled="saving"/>
    <BandwidthSettingsPanel v-else-if="tab === 'bandwidth' && settings.bandwidth" v-model="settings.bandwidth"
                            :disabled="saving"/>
    <RegistrationSettings v-else-if="tab === 'registration'" v-model="settings" :disabled="saving"/>
    <div v-else-if="tab === 'operations'" class="form-stack">
      <OperationsDefaultsPanel v-if="settings.operationsAnalyticsDefaults" v-model="settings.operationsAnalyticsDefaults" :disabled="saving"/>
      <MedalCollectionSettings v-if="settings.audienceMedals" v-model="settings.audienceMedals" :disabled="saving"/>
    </div>
    <ContentCard v-else-if="tab === 'smtp'" style="max-width: 800px" :title="t('shell.settings.smtp')">
      <div class="form-stack">
        <div class="d-flex flex-wrap ga-4">
          <v-text-field v-model="settings.smtp.host" :label="t('shell.settings.host')"/>
          <v-text-field v-model.number="settings.smtp.port" :label="t('shell.settings.port')" type="number" min="1"
                        max="65535" style="max-width: 130px"/>
        </div>
        <v-switch v-model="settings.smtp.useSsl" :label="t('shell.settings.ssl')"/>
        <v-switch v-model="settings.smtp.checkCertificateRevocation"
                  :label="t('shell.settings.checkCertificateRevocation')"
                  :hint="t('shell.settings.certificateRevocationDescription')" persistent-hint/>
        <v-text-field v-model="settings.smtp.userName" :label="t('shell.settings.userName')" autocomplete="off"/>
        <v-text-field v-model="settings.smtp.password" :label="t('shell.settings.password')" type="password"
                      autocomplete="new-password"/>
        <v-text-field v-model="settings.smtp.fromAddress" :label="t('shell.settings.fromAddress')" type="email"/>
        <v-text-field v-model="settings.smtp.fromName" :label="t('shell.settings.fromName')"/>
      </div>
    </ContentCard>
    <template v-else-if="tab === 'oauth'">
      <div class="d-flex justify-end mb-5">
        <v-btn variant="tonal" prepend-icon="mdi-plus" @click="addProvider">{{ t('shell.settings.addProvider') }}
        </v-btn>
      </div>
      <div class="form-stack">
        <ContentCard v-for="(provider, index) in settings.oauthProviders" :key="index"
                     :title="provider.name || t('shell.settings.provider')">
          <template #header-actions>
            <v-switch v-model="provider.enabled" :label="t('shell.settings.enabled')" density="compact"/>
            <v-btn icon="mdi-delete-outline" variant="text" size="small"
                   :aria-label="t('shell.settings.deleteProvider')" @click="settings.oauthProviders.splice(index, 1)"/>
          </template>
          <div class="settings-grid">
            <div class="form-stack">
              <v-text-field v-model="provider.id" :label="t('shell.settings.id')"/>
              <v-text-field v-model="provider.name" :label="t('shell.settings.name')"/>
              <v-text-field v-model="provider.authorizationEndpoint"
                            :label="t('shell.settings.authorizationEndpoint')"/>
              <v-text-field v-model="provider.tokenEndpoint" :label="t('shell.settings.tokenEndpoint')"/>
              <v-text-field v-model="provider.userInfoEndpoint" :label="t('shell.settings.userInfoEndpoint')"/>
              <v-text-field :model-value="`${origin}/oauth/callback/${provider.id}`"
                            :label="t('shell.settings.callback')" readonly/>
            </div>
            <div class="form-stack">
              <v-text-field v-model="provider.clientId" :label="t('shell.settings.clientId')" autocomplete="off"/>
              <v-text-field v-model="provider.clientSecret" :label="t('shell.settings.clientSecret')" type="password"
                            autocomplete="new-password"/>
              <v-text-field v-model="provider.scope" :label="t('shell.settings.scope')"/>
              <v-text-field v-model="provider.subjectField" :label="t('shell.settings.subjectField')"/>
              <v-text-field v-model="provider.nameField" :label="t('shell.settings.nameField')"/>
              <div class="form-row">
                <v-text-field v-model="provider.emailField" :label="t('shell.settings.emailField')"/>
                <v-text-field v-model="provider.avatarField" :label="t('shell.settings.avatarField')"/>
              </div>
              <v-switch v-model="provider.useBasicAuthentication" :label="t('shell.settings.basicAuthentication')"/>
            </div>
          </div>
        </ContentCard>
      </div>
      <EmptyState v-if="!settings.oauthProviders.length" :title="t('shell.settings.noProviders')"
                  icon="mdi-account-key-outline"/>
    </template>
  </template>
  <v-snackbar v-model="saved" color="success">{{ t('shell.settings.saved') }}</v-snackbar>
</template>

<script setup lang="ts">
import {useI18n} from 'vue-i18n'
import ContentCard from '@/components/common/ContentCard.vue'
import ContentLoadError from '@/components/common/ContentLoadError.vue'
import FormLoading from '@/components/common/FormLoading.vue'
import SettingsTabLoading from '@/components/settings/SettingsTabLoading.vue'
import {computed, nextTick, onMounted, onUnmounted, ref, watch} from 'vue'
import {MediaAPI} from '@/apis/MediaAPI'
import {useAction} from '@/composables/useAction'
import {useContentResource} from '@/composables/useContentResource'
import {useAuthStore} from '@/stores/auth'
import {usePreferencesStore} from '@/stores/preferences'
import type {AppLanguage} from '@/localization/types'
import type {ServerSettings} from '@/models/settings'
import {QUALITY_OPTIONS, isValidAiContextWindow, isValidAiRequestLimit, normalizeAiSettings} from '@/models/settings'
import PageHeader from '@/components/common/PageHeader.vue'
import EmptyState from '@/components/common/EmptyState.vue'
import LanguageSelect from '@/components/common/LanguageSelect.vue'
import DataDirectorySettings from '@/components/common/DataDirectorySettings.vue'
import RegistrationSettings from '@/components/common/RegistrationSettings.vue'
import {AiSettingsAPI} from '@/apis/AiSettingsAPI'
import AiProviderAssignments from '@/components/common/AiProviderAssignments.vue'
import AiProviderSettings from '@/components/common/AiProviderSettings.vue'
import AgentGlobalPromptSettings from '@/components/agent/AgentGlobalPromptSettings.vue'
import AiSettingsPanel from '@/components/common/AiSettingsPanel.vue'
import TranscodingSettingsPanel from '@/components/common/TranscodingSettingsPanel.vue'
import {isValidTranscodingSettings, normalizeTranscodingSettings} from '@/models/transcoding'
import BandwidthSettingsPanel from '@/components/common/BandwidthSettingsPanel.vue'
import OperationsDefaultsPanel from '@/components/operationsAnalytics/OperationsDefaultsPanel.vue'
import MedalCollectionSettings from '@/components/operationsAnalytics/MedalCollectionSettings.vue'
import { defaultAudienceMedalSettings, validAudienceMedalSettings } from '@/models/audienceMedals'
import {isValidBandwidthSettings, normalizeBandwidthSettings} from '@/models/bandwidth'
import {defaultOperationsAnalyticsParameters, isValidOperationsAnalyticsDefaults} from '@/models/operationsAnalyticsParameters'

const {t} = useI18n()
const preferences = usePreferencesStore()
const qualityOptions = computed(() => QUALITY_OPTIONS.map(item => ({value: item.value, title: t(item.titleKey)})))
const tab = ref('general')
const {data: settings, error, load: loadSettings} = useContentResource(async () => clearSecrets(await MediaAPI.settings()))
const {data: paths, error: pathsError, load: loadPaths} = useContentResource(MediaAPI.settingsPaths)
const aiRoles = ['analytics', 'agent'] as const
const {data: aiConfiguration, error: aiError, load: loadAi} = useContentResource(AiSettingsAPI.configuration)
watch(tab, active => {
  if (active === 'ai' && !aiConfiguration.value) void loadAi()
})
function openLinkedTab() {
  const url = new URL(window.location.href)
  const target = url.searchParams.get('tab') || url.hash.slice(1)
  if (target && ['ai', 'analytics', 'agent', 'providers', 'model-providers'].includes(target)) {
    tab.value = 'ai'
    const section = target === 'model-providers' ? 'providers' : target
    if (section !== 'ai') {
      const scroll = () => void nextTick(() => document.getElementById(section)?.scrollIntoView?.({block: 'start'}))
      if (aiConfiguration.value) scroll()
      else watch(aiConfiguration, value => { if (value) scroll() }, {once: true})
    }
  }
}
function assignedProvider(role: typeof aiRoles[number]) {
  const c = aiConfiguration.value!.catalog
  const provider = role === 'agent' ? c.agentDefaultProviderId : c.analyticsProviderId
  return c.providers.find(p => p.id === provider)
}
function assignmentModel(role: typeof aiRoles[number]) {
  const c = aiConfiguration.value!.catalog
  return (role === 'agent' ? c.agentDefaultModel : c.analyticsModel) || assignedProvider(role)?.defaultModel || ''
}
const saved = ref(false)
const origin = window.location.origin
const {busy: saving, error: saveError, run: runSave} = useAction()
const auth = useAuthStore()
const byteField = (key: 'segmentBytes' | 'cacheLimitBytes' | 'minimumFreeBytes') => computed({
  get: () => settings.value ? settings.value[key] / 1024 ** 3 : 0,
  set: (value: number) => {
    if (settings.value) {
      settings.value[key] = Math.round(Number(value) * 1024 ** 3)
    }
  },
})
const segmentGiB = byteField('segmentBytes')
const cacheGiB = byteField('cacheLimitBytes')
const minimumFreeGiB = byteField('minimumFreeBytes')

function selectDefaultLanguage(language: AppLanguage | null): void {
  if (settings.value && language) {
    settings.value.defaultLanguage = language
  }
}

function clearSecrets(value: ServerSettings): ServerSettings {
  value.publicWebUrl ??= ''
  value.taskLogRetentionDays ??= 7
  value.bandwidth = normalizeBandwidthSettings(value.bandwidth)
  value.transcoding = normalizeTranscodingSettings(value.transcoding)
  value.operationsAnalyticsDefaults ??= { recentDays: 14, parameters: defaultOperationsAnalyticsParameters() }
  value.audienceMedals = { ...defaultAudienceMedalSettings(), ...value.audienceMedals }
  value.smtp.password = ''
  value.ai = {...normalizeAiSettings(value.ai), apiKey: '', clearApiKey: false}
  value.oauthProviders ??= []
  for (const provider of value.oauthProviders) {
    provider.clientSecret = ''
  }
  return value
}

onMounted(() => {
  openLinkedTab()
  window.addEventListener('popstate', openLinkedTab)
  window.addEventListener('hashchange', openLinkedTab)
  void loadSettings()
  void loadPaths()
})

onUnmounted(() => {
  window.removeEventListener('popstate', openLinkedTab)
  window.removeEventListener('hashchange', openLinkedTab)
})

function addProvider(): void {
  settings.value?.oauthProviders.push({
    id: '',
    name: '',
    enabled: false,
    authorizationEndpoint: '',
    tokenEndpoint: '',
    userInfoEndpoint: '',
    clientId: '',
    clientSecret: '',
    scope: 'profile email',
    subjectField: 'sub',
    nameField: 'displayName',
    emailField: 'email',
    avatarField: 'avatarUrl',
    useBasicAuthentication: false
  })
}

async function save(): Promise<void> {
  if (tab.value === 'ai') {
    const draft = aiConfiguration.value
    if (!draft) return
    await runSave(async () => {
      for (const role of aiRoles) {
        if (!isValidAiContextWindow(draft[role])) throw new Error(t('aiSettings.invalidContextWindow'))
        if (![draft[role].requestTimeoutSeconds, draft[role].maxRequestRetries].every(isValidAiRequestLimit)) {
          throw new Error(t('aiSettings.invalidRequestLimit'))
        }
      }
      const result = await AiSettingsAPI.saveConfiguration(draft)
      aiConfiguration.value = result
      if (settings.value) {
        settings.value.ai = {...result.analytics}
        settings.value.agent = {...result.agent}
      }
      saved.value = true
    })
    return
  }
  if (!settings.value) { return }
  await runSave(async () => {
    if (!Number.isFinite(settings.value!.segmentBytes) || settings.value!.segmentBytes <= 0) {
      throw new Error(t('shell.settings.invalidSegmentSize'))
    }
    if (!Number.isInteger(settings.value!.streamDisconnectTimeoutMinutes) || settings.value!.streamDisconnectTimeoutMinutes < 1 || settings.value!.streamDisconnectTimeoutMinutes > 1440) {
      throw new Error(t('shell.settings.invalidStreamDisconnectTimeout'))
    }
    if (settings.value!.oauthProviders.some(provider => !provider.id.trim() || !provider.name.trim())) {
      throw new Error(t('shell.settings.invalidProvider'))
    }
    if ([settings.value!.recordingRetentionDays, settings.value!.trashRetentionDays, settings.value!.taskLogRetentionDays].some(value => !Number.isInteger(value) || value < 0 || value > 3650)) {
      throw new Error(t('shell.settings.invalidRetention'))
    }
    if (!settings.value!.bandwidth || !isValidBandwidthSettings(settings.value!.bandwidth)) {
      throw new Error(t('bandwidthSettings.invalidSettings'))
    }
    if (!settings.value!.transcoding || !isValidTranscodingSettings(settings.value!.transcoding)) {
      throw new Error(t('transcoding.invalidSettings'))
    }
    if (!settings.value!.operationsAnalyticsDefaults || !isValidOperationsAnalyticsDefaults(settings.value!.operationsAnalyticsDefaults)) {
      throw new Error(t('operationsAnalytics.parameters.invalid'))
    }
    if (!settings.value!.audienceMedals || !validAudienceMedalSettings(settings.value!.audienceMedals)) {
      throw new Error(t('audienceMedals.invalidSettings'))
    }
    const {ai, agent, ...general} = settings.value!
    await MediaAPI.updateSettings(general)
    settings.value = clearSecrets(await MediaAPI.settings())
    preferences.setDefaultLanguage(settings.value.defaultLanguage)
    auth.providers = await (await import('@/apis/AuthAPI')).AuthAPI.providers()
    saved.value = true
  })
}
</script>
