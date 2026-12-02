<template>
  <div class="agent-prose">
    <template v-for="(block, key) in blocks" :key="key">
      <pre v-if="block.kind === 'code'" tabindex="0"><code>{{ block.value }}</code></pre>
      <ol v-else-if="block.kind === 'ordered'"><li v-for="(item, i) in block.items" :key="i"><InlineText :value="item"/></li></ol>
      <ul v-else-if="block.kind === 'list'"><li v-for="(item, i) in block.items" :key="i"><InlineText :value="item"/></li></ul>
      <div v-else-if="block.kind === 'table'" class="agent-table" tabindex="0"><table><thead><tr>
        <th v-for="(cell, i) in block.head" :key="i"><InlineText :value="cell"/></th>
      </tr></thead><tbody><tr v-for="(row, i) in block.rows" :key="i">
        <td v-for="(cell, j) in row" :key="j"><InlineText :value="cell"/></td>
      </tr></tbody></table></div>
      <h3 v-else-if="block.kind === 'heading'"><InlineText :value="block.value"/></h3>
      <p v-else-if="block.kind === 'paragraph'"><InlineText :value="block.value"/></p>
    </template>
  </div>
</template>

<script setup lang="ts" generic="TFile extends Pick<AgentArtifact, 'id' | 'name'>">
import {computed, h} from 'vue'
import AgentOperationsReportLink from './AgentOperationsReportLink.vue'
import {markdownTokens, parseMarkdown, type MarkdownBlock} from './agentMarkdown'
import type {AgentArtifact} from '@/models/agentChat'

const props = defineProps<{text?: string; block?: MarkdownBlock; files?: TFile[]}>()
const emit = defineEmits<{file: [file: TFile]}>()
const blocks = computed(() => props.block ? [props.block] : parseMarkdown(props.text ?? ''))

function InlineText({value}: {value: string})
{
  const nodes = markdownTokens(value, props.files ?? []).map(token => {
    let content
    switch (token.kind)
    {
      case 'code': content = h('code', token.label); break
      case 'file': content = h('button', {type:'button', class:'agent-file-link', onClick:() => emit('file', token.file)}, token.label); break
      case 'operations': content = h(AgentOperationsReportLink, {reportId:token.reportId, label:token.label}); break
      case 'url': content = h('a', {href:token.url, target:'_blank', rel:'noopener noreferrer'}, token.label); break
      default: content = token.label
    }
    return token.strong ? h('strong', [content]) : content
  })
  return h('span', nodes)
}
</script>

<style scoped>
.agent-prose { display: grid; gap: .65rem; overflow-wrap: anywhere; line-height: 1.65; }
.agent-prose p { margin: 0; white-space: pre-wrap; }
.agent-prose h3, .agent-prose ul, .agent-prose ol { margin-block: 0; }
.agent-prose h3 { font-size: 1.03rem; }
.agent-prose ol, .agent-prose ul { padding-inline-start: 1.5em; }
.agent-prose pre, .agent-table { max-inline-size: 100%; overflow: auto; }
.agent-prose pre { padding: .8rem 1rem; border-radius: 8px; background: rgba(var(--v-theme-on-surface), .06); white-space: pre; }
.agent-prose table { border-collapse: collapse; font-size: .87rem; }
.agent-prose th, .agent-prose td { padding: .3em .7em; border: 1px solid rgba(var(--v-theme-on-surface), .16); text-align: start; }
.agent-prose :deep(.agent-file-link), .agent-prose :deep(a) { color: rgb(var(--v-theme-primary)); text-decoration: underline; }
</style>
