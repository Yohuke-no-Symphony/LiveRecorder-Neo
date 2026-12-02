<template>
  <aside class="agent-files" :aria-label="t('agentChat.files')">
    <header>
      <v-btn v-if="selected" icon="mdi-arrow-left" size="small" variant="text" :aria-label="t('agentChat.back')" @click="selected = undefined"/>
      <CardHeader embedded :title="selected?.name ?? t('agentChat.files')">
        <template #actions>
          <v-btn icon="mdi-close" size="small" variant="text" :aria-label="t('agentChat.close')" @click="emit('close')"/>
        </template>
      </CardHeader>
    </header>
    <div class="agent-file-body">
      <AgentHtmlPreview v-if="selected && isHtmlReport(selected)" :file="selected" source="conversation" :source-id="conversationId"/>
      <template v-else-if="selected">
        <a class="agent-download" :href="AgentAPI.artifactUrl(conversationId, selected.id) + '?download=1'" :download="selected.name">
          <v-icon size="16" icon="mdi-download-outline"/> {{ t('agentChat.download') }}
        </a>
        <p v-if="error" role="alert">{{ error }}</p>
        <template v-else-if="textFile">
          <ContentLoading v-if="busy"/>
          <pre v-else tabindex="0">{{ content }}</pre>
          <p v-if="truncated" class="muted">{{ t('agentChat.previewLimit') }}</p>
        </template>
        <p v-else>{{ t('agentChat.noPreview') }}</p>
      </template>
      <ul v-else-if="files.length"><li v-for="file in files" :key="file.id">
        <button type="button" @click="selected = file"><v-icon size="18" :icon="file.contentType === 'image/png' ? 'mdi-image-outline' : 'mdi-file-outline'"/>
          <span>{{ file.name }}</span></button>
      </li></ul>
      <p v-else class="muted">{{ t('agentChat.noFiles') }}</p>
    </div>
  </aside>
</template>

<script setup lang="ts">
import {computed, ref, watch} from 'vue'
import {useI18n} from 'vue-i18n'
import {AgentAPI} from '@/apis/AgentAPI'
import type {AgentArtifact} from '@/models/agentChat'
import AgentHtmlPreview from './AgentHtmlPreview.vue'
import {isHtmlReport} from './agentReports'
import CardHeader from '@/components/common/CardHeader.vue'
import ContentLoading from '@/components/common/ContentLoading.vue'
const props = defineProps<{conversationId: string; files: AgentArtifact[]}>()
const selected = defineModel<AgentArtifact>()
const emit = defineEmits<{close: []}>()
const {t} = useI18n()
const limit = 128 * 1024
const content = ref('')
const truncated = ref(false)
const busy = ref(false)
const error = ref('')
const textFile = computed(() => /^(text\/|application\/(json|x-ndjson|xml|csv|x-python))/iu.test(selected.value?.contentType ?? '') ||
  /\.(?:py|csv|txt|md|jsonl?|tsv|log)$/iu.test(selected.value?.name ?? ''))
watch([() => props.conversationId, selected], async ([id, file], _, onCleanup) =>
{
  content.value = error.value = ''
  busy.value = truncated.value = false
  if (!file || isHtmlReport(file) || !textFile.value) { return }
  const controller = new AbortController()
  onCleanup(() => controller.abort())
  busy.value = true
  try
  {
    const response = await AgentAPI.artifact(id, file.id, controller.signal)
    const reader = response.body?.getReader()
    if (!reader) { return }
    const decoder = new TextDecoder()
    let total = 0
    let text = ''
    try
    {
      while (total < limit)
      {
        const {done, value} = await reader.read()
        if (done) { break }
        const part = value.subarray(0, limit - total)
        text += decoder.decode(part, {stream: true})
        total += part.length
        if (value.length > part.length || file.size > limit) { truncated.value = !controller.signal.aborted }
      }
      if (!controller.signal.aborted) { content.value = text + decoder.decode() }
    }
    finally { await reader.cancel().catch(() => {}); reader.releaseLock() }
  }
  catch (reason) { if (!controller.signal.aborted) { error.value = reason instanceof Error ? reason.message : String(reason) } }
  finally { if (!controller.signal.aborted) { busy.value = false } }
}, {immediate: true})
</script>

<style scoped>
.agent-files { display: flex; flex-direction: column; min-height: 0; min-width: 0; height: 100%; background: rgb(var(--v-theme-surface)); }
.agent-files header { display: flex; align-items: center; gap: 4px; padding: var(--ui-card-header-padding) var(--ui-card-padding); border-bottom: 1px solid rgba(var(--v-theme-on-surface), .12); }
.agent-files .card-header { flex: 1; min-width: 0; flex-wrap: nowrap; }
.agent-file-body { overflow: auto; padding: var(--ui-card-padding); display: grid; align-content: start; gap: 12px; }
.agent-file-body ul { list-style: none; padding: 0; }
.agent-file-body li button { display: flex; width: 100%; align-items: center; padding: 7px; gap: 8px; text-align: start; overflow-wrap: anywhere; }
.agent-file-body pre { overflow: auto; font-size: .82rem; }
.agent-download { color: rgb(var(--v-theme-primary)); }
</style>
