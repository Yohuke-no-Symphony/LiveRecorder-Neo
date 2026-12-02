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
import type {AgentArtifact} from '@/models/agentChat'

const props = defineProps<{text: string; files?: TFile[]}>()
const emit = defineEmits<{file: [file: TFile]}>()
type Block = {kind: 'heading' | 'code' | 'paragraph'; value: string} | {kind: 'list' | 'ordered'; items: string[]}
  | {kind: 'table'; head: string[]; rows: string[][]}
const listItem = /^(\s*)([-*]|\d+[.)])\s+(.+)$/u
const heading = /^#{1,6}\s+(.+)$/u
const tableDivider = /^\s*\|?\s*:?-{3,}:?\s*(\|\s*:?-{3,}:?\s*)*\|?\s*$/u
const cells = (line: string) => line.trim().replace(/^\||\|$/gu, '').split('|').map(cell => cell.trim())

const blocks = computed(() =>
{
  const lines = props.text.split(/\r?\n/u)
  const result: Block[] = []
  let i = 0
  while (i < lines.length)
  {
    const line = lines[i++]!
    if (!line.trim()) { continue }
    if (line.startsWith('```'))
    {
      const body = []
      while (i < lines.length && !lines[i]!.startsWith('```')) { body.push(lines[i++]!) }
      i++
      result.push({kind:'code', value:body.join('\n')})
      continue
    }
    const title = heading.exec(line)
    if (title) { result.push({kind:'heading', value:title[1]!}); continue }
    if (line.includes('|') && tableDivider.test(lines[i] ?? ''))
    {
      i++
      const rows: string[][] = []
      while (i < lines.length && lines[i]!.includes('|')) { rows.push(cells(lines[i++]!)) }
      result.push({kind:'table', head:cells(line), rows})
      continue
    }
    const item = listItem.exec(line)
    if (item)
    {
      const ordered = /^\d/u.test(item[2]!)
      const items = [item[3]!]
      while (i < lines.length)
      {
        const next = listItem.exec(lines[i]!)
        if (!next || ordered !== /^\d/u.test(next[2]!)) { break }
        items.push(next[3]!)
        i++
      }
      result.push({kind:ordered ? 'ordered' : 'list', items})
      continue
    }
    const previous = result.at(-1)
    if (previous?.kind === 'paragraph' && lines[i - 2]?.trim()) { previous.value += '\n' + line }
    else { result.push({kind:'paragraph', value:line}) }
  }
  return result
})

function InlineText({value}: {value: string})
{
  const pattern = /\*\*([^*]+)\*\*|`([^`]+)`|!?\[([^\]]*)\]\(([^\s)]+)\)/gu
  const nodes = []
  let previous = 0
  for (const match of value.matchAll(pattern))
  {
    nodes.push(value.slice(previous, match.index))
    if (match[1]) { nodes.push(h('strong', match[1])) }
    else if (match[2]) { nodes.push(h('code', match[2])) }
    else
    {
      const target = match[4]!
      const file = props.files?.find(item => item.id === target || item.name === target || target.endsWith('/' + item.name))
      const label = match[3] || file?.name || target
      if (file) { nodes.push(h('button', {type:'button', class:'agent-file-link', onClick:() => emit('file', file)}, label)) }
      else if (/^https?:\/\//iu.test(target)) { nodes.push(h('a', {href:target, target:'_blank', rel:'noopener noreferrer'}, label)) }
      else { nodes.push(label) }
    }
    previous = match.index + match[0].length
  }
  nodes.push(value.slice(previous))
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
