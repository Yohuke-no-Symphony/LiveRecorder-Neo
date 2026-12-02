<template>
  <div class="shared-view">
    <header>
      <h1>{{ page?.title }}</h1>
      <v-btn v-if="page" size="small" :loading="forking" variant="text" prepend-icon="mdi-source-branch" @click="fork">{{ t('agentChat.copyShare') }}</v-btn>
    </header>
    <ContentLoadError v-if="error" :message="error" @retry="read(false)"/>
    <ContentLoading v-if="loading && !page"/>
    <div v-if="page" class="shared-scroll">
      <div class="shared-page">
        <v-btn v-if="page.nextBefore" variant="text" size="small" :loading="loading" @click="read(true)">{{ t('agentChat.more') }}</v-btn>
        <article v-for="{turn, attachments, linkedFiles, timeline} in sharedTurns" :key="turn.id">
          <p class="shared-question"><AgentMentionText :text="turn.question" :mentions="turn.mentions"/></p>
          <template v-for="part in timeline" :key="part.key">
            <p v-if="part.kind === 'guidance'" class="shared-question"><AgentMentionText :text="part.text" :mentions="part.mentions"/></p>
            <p v-else-if="part.kind === 'activity'" class="muted"><v-icon icon="mdi-tools" size="16"/> {{ activityLabel(part.activity) }}</p>
            <AgentHtmlPreview v-else-if="part.kind === 'report'" :id="reportElementId(turn.id, part.file.id)"
                              :file="part.file" source="share" :source-id="shareId"/>
            <AgentMarkdown v-else :block="part.block" :files="linkedFiles"
                          @file="file => isHtmlReport(file) ? focusReport(turn.id, file.id) : previewId = file.id"/>
          </template>
          <p v-if="turn.state !== 'Completed'" class="muted">{{ t('agentChat.states.' + turn.state) }}</p>
          <div v-for="file in attachments" :key="file.id" class="shared-file">
            <button v-if="file.contentType === 'image/png'" type="button" class="shared-image" :aria-label="t('agentChat.preview') + ' · ' + file.name"
                    @click="previewId = file.id">
              <img :src="AgentAPI.sharedFile(shareId, file.id)" :alt="file.name" loading="lazy"/>
            </button>
            <a :href="AgentAPI.sharedFile(shareId,file.id) + '?download=1'" :download="file.name">
              <v-icon icon="mdi-download" size="16"/> {{ file.name }}
            </a>
          </div>
        </article>
      </div>
    </div>
    <v-dialog v-if="preview" :model-value="true" width="auto" max-width="calc(100% - 48px)" :aria-label="preview.name"
              @update:model-value="open => { if (!open) previewId = undefined }">
      <AgentImagePreview :key="preview.id" :name="preview.name" :src="AgentAPI.sharedFile(shareId, preview.id)"
                         :download-url="AgentAPI.sharedFile(shareId, preview.id) + '?download=1'" @close="previewId = undefined"/>
    </v-dialog>
  </div>
</template>
<script setup lang="ts">
import AgentMentionText from './AgentMentionText.vue'
import {computed, onMounted, onScopeDispose, ref} from 'vue'
import {useI18n} from 'vue-i18n'
import {AgentAPI} from '@/apis/AgentAPI'
import {ApiError} from '@/apis/APIBase'
import type {AgentConversation,AgentSharePage,AgentSharedTurn} from '@/models/agentChat'
import ContentLoadError from '@/components/common/ContentLoadError.vue'
import ContentLoading from '@/components/common/ContentLoading.vue'
import AgentHtmlPreview from './AgentHtmlPreview.vue'
import {focusReport, isHtmlReport, reportElementId, reportTimeline} from './agentReports'
import AgentMarkdown from './AgentMarkdown.vue'
import AgentImagePreview from './AgentImagePreview.vue'
import {agentTimeline} from './agentTimeline'
const props = defineProps<{shareId:string}>()
const emit = defineEmits<{fork:[item:AgentConversation]}>()
const {t,te} = useI18n()
const page = ref<AgentSharePage>(), loading = ref(false), forking = ref(false), error = ref('')
const previewId = ref<string>()
const preview = computed(() => page.value?.files.find(file => file.id === previewId.value && file.contentType === 'image/png'))
const sharedTurns = computed(() => {
  if (!page.value) { return [] }
  const byId = new Map(page.value.files.map(file => [file.id, file]))
  return page.value.turns.map(turn => {
    const files = turn.artifactIds.map(id => byId.get(id)).filter(file => file !== undefined)
    const linkedFiles = files.filter(file => isHtmlReport(file) || file.contentType === 'image/png')
    return {turn, linkedFiles, attachments:files.filter(file => !isHtmlReport(file)),
      timeline:reportTimeline(agentTimeline(turn), linkedFiles, true)}
  })
})
const controller = new AbortController()
let forkId = ''
async function read(older: boolean) {
  if (loading.value) { return }
  loading.value = true
  error.value = ''
  try {
    const previous = page.value
    const result = await AgentAPI.sharedPage(props.shareId,older ? previous?.nextBefore ?? undefined : undefined,controller.signal)
    if (older && previous?.revision === result.revision) {
      result.turns.push(...previous.turns)
      result.files.push(...previous.files)
    }
    if (previous?.revision !== result.revision) { forkId = ''; previewId.value = undefined }
    page.value = result
  } catch(e) {
    report(e)
  } finally { loading.value = false }
}
function report(e: unknown) {
  error.value = (e as Error).message
  if (e instanceof ApiError && [401,403,404].includes(e.status)) { page.value = undefined; forkId = ''; previewId.value = undefined }
}
async function fork() {
  if (!page.value || forking.value) { return }
  forking.value = true
  forkId ||= Array.from(crypto.getRandomValues(new Uint8Array(16)), b => b.toString(16).padStart(2,'0')).join('')
  try {
    const result = await AgentAPI.forkShared(props.shareId,page.value.revision,forkId)
    if (!controller.signal.aborted) { emit('fork', result) }
  } catch(e) { report(e) }
  finally { forking.value = false }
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
.shared-view { display:flex; flex:1; flex-direction:column; min-height:0; min-width:0; }
header { display:flex; align-items:center; gap:8px; padding:5px 16px; }
h1 { font-size:1rem; flex:1; overflow:hidden; text-overflow:ellipsis; white-space:nowrap; }
.shared-scroll { flex:1; overflow:auto; }
.shared-page { max-width:780px; padding:18px; margin:auto; }
article { display:grid; gap:8px; margin-block-end:26px; }
.shared-question { justify-self:end; max-width:88%; padding:8px 14px; border-radius:14px; color:var(--agent-question-fg); background:var(--agent-question-bg); white-space:pre-wrap; overflow-wrap:anywhere; }
.shared-file { display:grid; max-width:100%; justify-self:start; justify-items:start; gap:4px; overflow-wrap:anywhere; }
.shared-file a { color:inherit; }
.shared-image { display:block; max-width:100%; padding:0; border:0; background:transparent; cursor:zoom-in; }
.shared-image img { display:block; width:auto; height:auto; max-width:100%; max-height:340px; }
</style>
