<template>
  <div class="md-source">
    <div class="md-source-label">{{ label }}</div>
    <div ref="host" class="md-source-editor" :class="{'md-invalid':overLimit}"/>
    <small v-if="limit" class="md-count" :class="{'text-error':overLimit}">{{ text.length }} / {{ limit }}</small>
  </div>
</template>

<script setup lang="ts">
import {onMounted, onScopeDispose, ref, computed, watch} from 'vue'
import {Annotation, Compartment, EditorState, Text, Transaction} from '@codemirror/state'
import {EditorView, keymap, lineNumbers, type ViewUpdate} from '@codemirror/view'
import {defaultKeymap, history, historyKeymap} from '@codemirror/commands'
import {HighlightStyle, syntaxHighlighting} from '@codemirror/language'
import {markdown} from '@codemirror/lang-markdown'
import {tags} from '@lezer/highlight'

const props = defineProps<{label:string; disabled?:boolean; limit?:number}>()
const text = defineModel<string>({required:true})
const overLimit = computed(() => !!props.limit && text.value.length > props.limit)
const host = ref<HTMLElement>()
let editor: EditorView | undefined
let source = text.value
const externalLoad = Annotation.define<boolean>()
const newline = /\r\n|\r|\n/g
const attributes = new Compartment()
const inputSettings = () => [
  EditorState.readOnly.of(!!props.disabled),
  EditorView.editable.of(!props.disabled),
  EditorView.contentAttributes.of({'aria-label':props.label,'aria-multiline':'true','aria-readonly':String(!!props.disabled),
    'aria-invalid':String(overLimit.value),spellcheck:'false',autocapitalize:'off'}),
]
const highlighting = HighlightStyle.define([
  {tag:tags.heading, class:'md-heading'}, {tag:tags.strong, fontWeight:'bold'}, {tag:tags.emphasis,fontStyle:'italic'},
  {tag:[tags.link,tags.url],class:'md-link'}, {tag:[tags.monospace,tags.processingInstruction],class:'md-code'},
  {tag:[tags.quote,tags.contentSeparator],class:'md-muted'}, {tag:tags.list,class:'md-list'},
])
function writeChanges(update: ViewUpdate): void {
  if (!update.docChanged || update.transactions.some(tr => tr.annotation(externalLoad))) return
  // CodeMirror counts a line break as one position. Map its changes onto the original Markdown source.
  const separators = source.match(newline) ?? []
  const extraUnits = [0]
  for (const separator of separators) extraUnits.push(extraUnits[extraUnits.length - 1]! + separator.length - 1)
  const rawOffset = (position: number) => position + extraUnits[update.startState.doc.lineAt(position).number - 1]!
  const addedLineEnding = separators[0] ?? '\n'
  const pieces: string[] = []
  let cursor = 0
  update.changes.iterChanges((from, to, _newFrom, _newTo, inserted) => {
    pieces.push(source.slice(cursor,rawOffset(from)),inserted.sliceString(0,inserted.length,addedLineEnding))
    cursor = rawOffset(to)
  })
  source = pieces.join('') + source.slice(cursor)
  text.value = source
}
onMounted(() => {
  source = text.value
  editor = new EditorView({parent:host.value, state:EditorState.create({doc:Text.of(source.split(newline)), extensions:[
    markdown(), syntaxHighlighting(highlighting), lineNumbers(), history(), keymap.of([...defaultKeymap,...historyKeymap]),
    EditorView.lineWrapping, attributes.of(inputSettings()),
    EditorView.updateListener.of(writeChanges),
  ]})})
})
watch([() => props.disabled, () => props.label, overLimit], () => {
  editor?.dispatch({effects:attributes.reconfigure(inputSettings())})
})
watch(text, value => {
  if (value === source) return
  source = value
  const doc = Text.of(value.split(newline))
  if (editor && !editor.state.doc.eq(doc)) {
    editor.dispatch({changes:{from:0,to:editor.state.doc.length,insert:doc},annotations:[externalLoad.of(true),Transaction.addToHistory.of(false)]})
  }
})
onScopeDispose(() => editor?.destroy())
</script>

<style scoped>
.md-source { display:grid; gap:5px; min-width:0; }
.md-source-label,.md-count { color:rgba(var(--v-theme-on-surface),.72); font-size:.8rem; }
.md-count { text-align:end; font-variant-numeric:tabular-nums; }
.md-source-editor { min-width:0; overflow:hidden; border:1px solid rgba(var(--v-theme-on-surface),.35); border-radius:8px; }
.md-source-editor:focus-within { border-color:rgb(var(--v-theme-primary)); box-shadow:inset 0 0 0 1px rgb(var(--v-theme-primary)); }
.md-source-editor.md-invalid { border-color:rgb(var(--v-theme-error)); }
.md-source :deep(.cm-editor) { color:rgb(var(--v-theme-on-surface)); }
.md-source :deep(.cm-editor.cm-focused) { outline:none; }
.md-source :deep(.cm-scroller) { min-height:11rem; max-height:min(43dvh,26rem); overflow:auto; font: .875rem/1.65 ui-monospace, monospace; }
.md-source :deep(.cm-content) { padding-block:8px; caret-color:rgb(var(--v-theme-on-surface)); }
.md-source :deep(.cm-gutters) { background:rgba(var(--v-theme-on-surface),.04); border-color:rgba(var(--v-theme-on-surface),.12); color:rgba(var(--v-theme-on-surface),.6); }
.md-source :deep(.md-heading),.md-source :deep(.md-link) { color:color-mix(in srgb,rgb(var(--v-theme-primary)) 70%,rgb(var(--v-theme-on-surface))); }
.md-source :deep(.md-heading) { font-weight:700; }
.md-source :deep(.md-list) { color:color-mix(in srgb,rgb(var(--v-theme-primary)) 24%,rgb(var(--v-theme-on-surface))); }
.md-source :deep(.md-link) { text-decoration:underline; }
.md-source :deep(.md-muted),.md-source :deep(.md-code) { color:rgb(var(--v-theme-secondary)); }
</style>
