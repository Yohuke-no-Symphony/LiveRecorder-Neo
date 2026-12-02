<template>
  <div class="shared-view">
    <ContentLoadError v-if="error" :message="error" @retry="read(false)"/>
    <ContentLoading v-if="loading && !page"/>
    <ContentCard v-if="page" :title="page.title || t('agentChat.untitled')">
      <template v-if="page.canJoin" #header-actions>
        <v-btn color="primary" size="small" prepend-icon="mdi-plus" :loading="joining" :disabled="loading || joining" @click="join">
          {{ t('agentChat.joinShare') }}
        </v-btn>
      </template>
      <v-alert v-if="joinError" type="error" density="compact">{{ joinError }}</v-alert>
      <div class="shared-page">
        <v-btn v-if="page.nextBefore" variant="text" size="small" :loading="loading" :disabled="joining" @click="read(true)">{{ t('agentChat.more') }}</v-btn>
        <article v-for="{turn, attachments, linkedFiles, timeline} in sharedTurns" :key="turn.id">
          <AgentQuestion :text="turn.question" :mentions="turn.mentions"/>
          <template v-for="part in timeline" :key="part.key">
            <AgentQuestion v-if="part.kind === 'guidance'" :text="part.text" :mentions="part.mentions" :label="t('agentChat.guidance')"/>
            <AgentUserInputTranscript v-else-if="part.kind === 'userInput'" :input="part.input" :state="part.state"/>
            <AgentActivityGroup v-else-if="part.kind === 'activityGroup'" :items="part.items">
              <p v-for="entry in part.items" :key="entry.key" class="muted shared-activity">
                <v-icon :icon="agentToolIcon(entry.activity.name)" size="16"/> {{ activityLabel(entry.activity) }}
              </p>
            </AgentActivityGroup>
            <AgentHtmlPreview v-else-if="part.kind === 'report'" :id="reportElementId(turn.id, part.file.id)"
                              :file="part.file" source="share" :source-id="token"/>
            <AgentMarkdown v-else :block="part.block" :files="linkedFiles"
                          @file="file => isHtmlReport(file) ? focusReport(turn.id, file.id) : previewId = file.id"/>
          </template>
          <p v-if="turn.state !== 'Completed'" class="muted">{{ t('agentChat.states.' + turn.state) }}</p>
          <div v-for="file in attachments" :key="file.id" class="shared-file">
            <button v-if="file.contentType === 'image/png'" type="button" class="shared-image" :aria-label="t('agentChat.preview') + ' · ' + file.name"
                    @click="previewId = file.id">
              <img :src="AgentAPI.sharedFile(token, file.id)" :alt="file.name" loading="lazy"/>
            </button>
            <a :href="AgentAPI.sharedFile(token,file.id) + '?download=1'" :download="file.name">
              <v-icon icon="mdi-download" size="16"/> {{ file.name }}
            </a>
          </div>
        </article>
      </div>
    </ContentCard>
    <v-dialog v-if="preview" :model-value="true" width="auto" max-width="calc(100% - 48px)" :aria-label="preview.name"
              @update:model-value="open => { if (!open) previewId = undefined }">
      <AgentImagePreview :key="preview.id" :name="preview.name" :src="AgentAPI.sharedFile(token, preview.id)"
                         :download-url="AgentAPI.sharedFile(token, preview.id) + '?download=1'" @close="previewId = undefined"/>
    </v-dialog>
  </div>
</template>
<script setup lang="ts">
import {computed, onMounted, onScopeDispose, ref} from 'vue'
import {useI18n} from 'vue-i18n'
import {AgentAPI} from '@/apis/AgentAPI'
import {ApiError} from '@/apis/APIBase'
import type {AgentConversation, AgentSharePage, AgentSharedTurn} from '@/models/agentChat'
import ContentCard from '@/components/common/ContentCard.vue'
import ContentLoadError from '@/components/common/ContentLoadError.vue'
import ContentLoading from '@/components/common/ContentLoading.vue'
import AgentActivityGroup from './AgentActivityGroup.vue'
import {agentToolIcon, groupAgentActivities} from './agentActivityGroups'
import AgentHtmlPreview from './AgentHtmlPreview.vue'
import {focusReport, isHtmlReport, reportElementId, reportTimeline} from './agentReports'
import AgentMarkdown from './AgentMarkdown.vue'
import AgentImagePreview from './AgentImagePreview.vue'
import AgentQuestion from './AgentQuestion.vue'
import AgentUserInputTranscript from './AgentUserInputTranscript.vue'
import {agentTimeline} from './agentTimeline'
const props = defineProps<{token: string}>()
const emit = defineEmits<{joined: [item: AgentConversation]; unauthorized: []}>()
const {t,te} = useI18n()
const page = ref<AgentSharePage>(), loading = ref(false), joining = ref(false)
const error = ref(''), joinError = ref('')
const previewId = ref<string>()
const preview = computed(() => page.value?.files.find(file => file.id === previewId.value && file.contentType === 'image/png'))
const sharedTurns = computed(() => {
  if (!page.value) { return [] }
  const byId = new Map(page.value.files.map(file => [file.id, file]))
  return page.value.turns.map(turn => {
    const files = turn.artifactIds.map(id => byId.get(id)).filter(file => file !== undefined)
    const linkedFiles = files.filter(file => isHtmlReport(file) || file.contentType === 'image/png')
    return {turn, linkedFiles, attachments:files.filter(file => !isHtmlReport(file)),
      timeline:groupAgentActivities(reportTimeline(agentTimeline(turn), linkedFiles, true))}
  })
})
const controller = new AbortController()
async function read(older: boolean) {
  if (loading.value) { return }
  loading.value = true
  error.value = ''
  try {
    const previous = page.value
    const result = await AgentAPI.sharedPage(props.token, older ? previous?.nextBefore ?? undefined : undefined, controller.signal)
    if (controller.signal.aborted) { return }
    if (previous?.revision !== result.revision) { previewId.value = undefined }
    page.value = older && previous?.revision === result.revision
      ? {...result, turns: [...result.turns, ...previous.turns], files: [...result.files, ...previous.files]}
      : result
  } catch (cause) {
    if (!controller.signal.aborted) { report(cause) }
  } finally { loading.value = false }
}

function report(cause: unknown) {
  error.value = (cause as Error).message
  if (cause instanceof ApiError && [401, 403, 404, 410].includes(cause.status)) {
    page.value = undefined
    previewId.value = undefined
    joinError.value = ''
    if (cause.status === 401) { emit('unauthorized') }
    if (cause.status === 404 || cause.status === 410) { error.value = t('agentChat.shareUnavailable') }
  }
}

async function join() {
  if (!page.value?.canJoin || joining.value || loading.value) { return }
  joining.value = true
  joinError.value = ''
  try {
    const item = await AgentAPI.joinShare(props.token)
    if (!controller.signal.aborted) { emit('joined', item) }
  } catch (cause) {
    if (controller.signal.aborted) { return }
    if (cause instanceof ApiError && cause.status === 403) {
      page.value = undefined
      previewId.value = undefined
      await read(false)
      if (page.value) { joinError.value = cause.message }
    } else if (cause instanceof ApiError && [401, 404, 410].includes(cause.status)) {
      report(cause)
    } else {
      joinError.value = (cause as Error).message
    }
  } finally { joining.value = false }
}
function activityLabel(activity: AgentSharedTurn['activities'][number]): string {
  const toolKey = 'agentChat.tools.' + activity.name
  const stateKey = 'agentChat.states.' + activity.state
  return (te(toolKey) ? t(toolKey) : activity.name) + ' · ' + (te(stateKey) ? t(stateKey) : activity.state)
}
onMounted(() => read(false))
onScopeDispose(() => controller.abort())
</script>
<style scoped>
.shared-view {
  --agent-question-bg: color-mix(in srgb, rgb(var(--v-theme-primary)) 16%, rgb(var(--v-theme-surface)));
  --agent-question-fg: color-mix(in srgb, rgb(var(--v-theme-primary)) 36%, rgb(var(--v-theme-on-surface)));
  max-width: 780px;
  min-width: 0;
  margin-inline: auto;
}
.shared-page { display: grid; min-width: 0; gap: var(--ui-layout-gap); }
.shared-page > button { justify-self: center; }
article { display:grid; min-width: 0; gap:8px; }
.shared-activity { margin:0; font-size:.85rem; overflow-wrap:anywhere; color:rgba(var(--v-theme-on-surface),.67); }
.shared-file { display:grid; max-width:100%; justify-self:start; justify-items:start; gap:4px; overflow-wrap:anywhere; }
.shared-file a { color:inherit; }
.shared-image { display:block; max-width:100%; padding:0; border:0; background:transparent; cursor:zoom-in; }
.shared-image img { display:block; width:auto; height:auto; max-width:100%; max-height:340px; }
</style>
