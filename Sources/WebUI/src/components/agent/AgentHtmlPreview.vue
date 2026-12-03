<template>
  <div class="report-slot" :class="{'report-expanded': expanded}" tabindex="-1">
    <dialog ref="card" open class="agent-html-preview" :role="expanded ? 'dialog' : 'region'" :aria-label="file.name"
            @cancel.prevent="collapse">
      <CardHeader :title="file.name">
        <template #actions>
          <v-btn :icon="expanded ? 'mdi-arrow-collapse' : 'mdi-arrow-expand'" variant="text" size="small"
                 :title="expandLabel" :aria-label="expandLabel" :aria-expanded="expanded" @click="toggle"/>
          <v-btn icon="mdi-download-outline" variant="text" size="small" :href="downloadUrl" :download="file.name"
                 :title="t('agentChat.download')" :aria-label="t('agentChat.download')"/>
        </template>
      </CardHeader>
      <div v-if="referencePath" class="playback-reference" ref="reference">
        <AgentOperationsReportLink v-if="operationsId" :report-id="operationsId" :label="t('agentChat.operationsPreview')" @preview="collapse"/>
        <a v-else :href="referencePath" target="_blank" rel="noopener noreferrer">{{
          t(isArchiveEvidenceLink(referencePath) ? 'agentChat.openArchive' : 'agentChat.openPlayback') }}</a>
        <v-btn icon="mdi-close" variant="text" size="x-small" :aria-label="t('agentChat.close')" @click="referencePath = ''"/>
      </div>
      <ContentLoadError v-if="failed" :message="t('agentChat.reportLoadFailed')" @retry="retry++"/>
      <ContentLoading v-else-if="!documentHtml"/>
      <iframe v-else ref="frame" @load="syncTheme" :title="file.name" sandbox="allow-scripts" referrerpolicy="no-referrer" :srcdoc="documentHtml"/>
    </dialog>
  </div>
</template>

<script setup lang="ts">
import {computed, nextTick, onBeforeUnmount, onMounted, ref, watch} from 'vue'
import {useI18n} from 'vue-i18n'
import {useTheme} from 'vuetify'
import reportThemeScript from './agentReportTheme.js?raw'
import {AgentAPI} from '@/apis/AgentAPI'
import AgentOperationsReportLink from './AgentOperationsReportLink.vue'
import {operationsReportId} from '@/utilities/operationsReportLink'
import {isArchiveEvidenceLink, isPlaybackLink} from '@/utilities/playbackLink'
import type {AgentArtifact} from '@/models/agentChat'
import CardHeader from '@/components/common/CardHeader.vue'
import ContentLoadError from '@/components/common/ContentLoadError.vue'
import ContentLoading from '@/components/common/ContentLoading.vue'

const props = defineProps<{file: Pick<AgentArtifact, 'id' | 'name'>; source: 'conversation' | 'share'; sourceId: string}>()
const {t} = useI18n()
const theme = useTheme()
const scheme = computed(() => theme.current.value.dark ? 'dark' : 'light')
const frame = ref<HTMLIFrameElement>()
const referencePath = ref('')
const reference = ref<HTMLElement>()
const operationsId = computed(() => operationsReportId(referencePath.value))
async function receivePlaybackReference(event: MessageEvent) {
  if (!frame.value || event.source !== frame.value.contentWindow || event.origin !== 'null') return
  const {type, path} = event.data ?? {}
  if (!(type === 'agent-report-playback' && (isPlaybackLink(path) || isArchiveEvidenceLink(path))) &&
      !(type === 'agent-report-operations' && operationsReportId(path))) return
  referencePath.value = path
  await nextTick()
  reference.value?.querySelector('a')?.focus()
}
onMounted(() => window.addEventListener('message', receivePlaybackReference))
onBeforeUnmount(() => window.removeEventListener('message', receivePlaybackReference))
const card = ref<HTMLDialogElement>()
const expanded = ref(false)
const retry = ref(0)
const failed = ref(false)
const documentHtml = ref('')
const expandLabel = computed(() => t(expanded.value ? 'agentChat.collapseReport' : 'agentChat.expandReport'))
const downloadUrl = computed(() => (props.source === 'share' ? AgentAPI.sharedFile : AgentAPI.artifactUrl)(props.sourceId, props.file.id) + '?download=1')
const policy = "default-src 'none'; base-uri 'none'; connect-src 'none'; form-action 'none'; frame-src 'none'; object-src 'none'; worker-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; img-src data: blob:; font-src data:"
// Parse the policy before any report bytes, including reports with their own head or doctype.
const preamble = '<!doctype html><meta charset="utf-8"><meta http-equiv="Content-Security-Policy" content="' + policy + '">' +
  '<meta name="referrer" content="no-referrer"><meta name="color-scheme" content="light dark">' +
  `<style>
    :where(:root) { background-color: Canvas; color: CanvasText; }
    /* A chart's previous canvas width must not set the minimum width of its grid or flex column. */
    :where([_echarts_instance_^="ec_"]) { contain: inline-size; }
  </style>`

watch([() => props.source, () => props.sourceId, () => props.file.id, retry], async ([source, id, fileId], _, onCleanup) => {
  const controller = new AbortController()
  onCleanup(() => controller.abort())
  documentHtml.value = ''
  referencePath.value = ''
  failed.value = false
  try
  {
    const response = await (source === 'share' ? AgentAPI.sharedArtifact : AgentAPI.artifact)(id, fileId, controller.signal)
    const html = await response.text()
    if (!controller.signal.aborted)
    {
      const bridge = '<script data-scheme="' + scheme.value + '">' + reportThemeScript + '<' + '/script>'
      documentHtml.value = preamble + bridge + html
    }
  }
  catch { if (!controller.signal.aborted) { failed.value = true } }
}, {immediate:true})

function syncTheme()
{
  // A sandboxed srcdoc has an opaque origin. Only send the public theme preference.
  frame.value?.contentWindow?.postMessage({type:'agent-report-theme', scheme:scheme.value}, '*')
}
watch(scheme, syncTheme)

function collapse()
{
  if (!expanded.value || !card.value) { return }
  card.value.close()
  card.value.show()
  expanded.value = false
}

function toggle()
{
  if (!card.value) { return }
  if (expanded.value) { collapse(); return }
  card.value.close()
  card.value.showModal()
  expanded.value = true
}
</script>

<style scoped>
.report-slot { width: 100%; min-width: 0; --report-height: clamp(16rem, 50dvh, 34rem); }
.report-expanded { min-height: calc(var(--report-height) + 3.25rem); }
.agent-html-preview { position: static; inset: auto; box-sizing: border-box; margin: 0; width: 100%; max-width: none; padding: 0; overflow: hidden; border: 1px solid rgba(var(--v-theme-on-surface), .16); border-radius: 12px; color: rgb(var(--v-theme-on-surface)); background: rgb(var(--v-theme-surface)); }
.agent-html-preview[open] { display: flex; flex-direction: column; }
.agent-html-preview:modal { position: fixed; inset: 0; margin: auto; width: min(96vw, 100rem); height: 92dvh; max-height: 96dvh; }
.agent-html-preview::backdrop { background: rgb(0 0 0 / 60%); }
.agent-html-preview :deep(.card-header) { flex-wrap: nowrap; }
.agent-html-preview iframe { display: block; width: 100%; min-width: 0; height: var(--report-height); border: 0; border-top: 1px solid rgba(var(--v-theme-on-surface), .12); color-scheme: inherit; background: rgb(var(--v-theme-surface)); }
.agent-html-preview:modal iframe { flex: 1; min-height: 0; }
.playback-reference { display: flex; align-items: center; justify-content: space-between; padding: 4px 1rem; }
.playback-reference a { color: rgb(var(--v-theme-primary)); }
</style>
