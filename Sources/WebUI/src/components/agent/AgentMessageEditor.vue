<template>
  <div ref="mountPoint" class="agent-editor" :data-placeholder="placeholder" :data-empty="empty || undefined"/>
</template>

<script setup lang="ts">
import {h, onMounted, onScopeDispose, ref, render, watch} from 'vue'
import {Slice} from 'prosemirror-model'
import {EditorState, Plugin, TextSelection} from 'prosemirror-state'
import {EditorView} from 'prosemirror-view'
import {closeHistory, history, redo, undo} from 'prosemirror-history'
import 'prosemirror-view/style/prosemirror.css'
import {mentionAtCaret, mentionNode, messageDoc, messageSchema, MESSAGE_LIMIT, readMessage, type MentionQuery} from './agentMentions'
import type {AgentMention, AgentMentionCandidate} from '@/models/agentChat'
import AgentMentionBadge from './AgentMentionBadge.vue'

const props = defineProps<{text: string; mentions: AgentMention[]; editable: boolean; label: string; placeholder: string
  listId?: string; activeOption?: string; handleKey: (event: KeyboardEvent) => boolean}>()
const emit = defineEmits<{change:[value: ReturnType<typeof readMessage>]; query:[value?: MentionQuery]; composing:[value: boolean]}>()
const mountPoint = ref<HTMLElement>()
const empty = ref(!props.text)
let view: EditorView | undefined
let published = {text:props.text, mentions:props.mentions}
let compositionEndTime = -Infinity
let compositionTimer: ReturnType<typeof setTimeout> | undefined
const limit = new Plugin({filterTransaction:tr => !tr.docChanged || readMessage(tr.doc).text.length <= MESSAGE_LIMIT})

function stateFor(doc: ReturnType<typeof messageDoc>)
{
  return EditorState.create({doc, plugins:[history(), limit]})
}

function attributes(): Record<string, string>
{
  const attributes: Record<string,string> = {role:'textbox', tabindex:'0', class:'agent-input', 'aria-label':props.label,
    'aria-placeholder':props.placeholder, 'aria-multiline':'true', 'aria-autocomplete':'list', 'aria-readonly':String(!props.editable)}
  if (props.listId) { attributes['aria-controls'] = props.listId }
  if (props.activeOption) { attributes['aria-activedescendant'] = props.activeOption }
  return attributes
}

function showQuery(): void
{
  if (view?.composing) { return }
  emit('query', view && props.editable && view.hasFocus() ? mentionAtCaret(view.state) : undefined)
}

function publish(): void
{
  if (!view || view.composing) { return }
  const next = readMessage(view.state.doc)
  empty.value = !next.text
  if (published.text === next.text && sameMentions(published.mentions, next.mentions)) { return }
  published = next
  emit('change', next)
}

function sameMentions(a: AgentMention[], b: AgentMention[]): boolean
{
  return a.length === b.length && a.every((v,i) => {
    const other = b[i]!
    return v.start === other.start && v.length === other.length && v.kind === other.kind && v.id === other.id
  })
}

watch(() => [props.text, props.mentions] as const, ([text, mentions]) => {
  if (!view || (published.text === text && sameMentions(published.mentions, mentions))) { return }
  published = {text, mentions}
  empty.value = !text
  view.updateState(stateFor(messageDoc(text, mentions)))
  emit('query', undefined)
})

watch(() => [props.editable, props.label, props.placeholder, props.listId, props.activeOption], () => {
  view?.setProps({attributes:attributes(), editable:() => props.editable})
  if (!props.editable) { emit('query', undefined) }
})

function onKey(editor: EditorView, event: KeyboardEvent): boolean
{
  if (!props.editable || editor.composing || event.isComposing || event.keyCode === 229) { return false }
  // WebKit may dispatch the confirming Enter after compositionend with an earlier native timestamp.
  if (event.key === 'Enter' && Math.abs(event.timeStamp - compositionEndTime) < 50)
  {
    compositionEndTime = -Infinity
    return true
  }
  if ((event.metaKey || event.ctrlKey) && !event.altKey)
  {
    const key = event.key.toLowerCase()
    if (key === 'z') { return (event.shiftKey ? redo : undo)(editor.state, editor.dispatch) }
    if (key === 'y' && !event.shiftKey) { return redo(editor.state, editor.dispatch) }
    return false
  }
  if (event.shiftKey && event.key === 'Enter')
  {
    const tr = editor.state.tr.deleteSelection()
    editor.dispatch(tr.split(tr.selection.from).scrollIntoView())
    return true
  }
  if (editor.state.selection.empty && !event.altKey && !event.shiftKey && (event.key === 'Backspace' || event.key === 'Delete'))
  {
    const {$from} = editor.state.selection
    const backward = event.key === 'Backspace'
    const neighbor = backward ? $from.nodeBefore : $from.nodeAfter
    if (neighbor?.type === messageSchema.nodes.mention)
    {
      const from = backward ? $from.pos - neighbor.nodeSize : $from.pos
      editor.dispatch(closeHistory(editor.state.tr.delete(from, from + neighbor.nodeSize)))
      return true
    }
  }
  return props.handleKey(event)
}

onMounted(() => {
  view = new EditorView(mountPoint.value!, {
    state:stateFor(messageDoc(props.text, props.mentions)), editable:() => props.editable, attributes:attributes(),
    nodeViews: {
      mention(node) {
        const dom = document.createElement('span')
        dom.contentEditable = 'false'
        const {kind, id, name} = node.attrs
        render(h(AgentMentionBadge, {kind, id, name}), dom)
        return {dom, destroy:() => render(null, dom)}
      },
    },
    dispatchTransaction(tr) {
      if (!view) { return }
      const previous = view.state
      const state = previous.apply(tr)
      view.updateState(state)
      if (state.doc !== previous.doc) { publish() }
      showQuery()
    },
    handleKeyDown:onKey,
    clipboardTextSerializer:slice => slice.content.textBetween(0, slice.content.size, '\n'),
    handlePaste:(editor, event) => {
      if (!event.clipboardData || !props.editable) { return false }
      const normalized = event.clipboardData.getData('text/plain').replace(/\r\n?/gu, '\n')
      if (!normalized) { return true }
      const slice = Slice.maxOpen(messageDoc(normalized).content)
      editor.dispatch(editor.state.tr.replaceSelection(slice).scrollIntoView())
      return true
    },
    handleDOMEvents:{
      focus() { showQuery(); return false },
      blur() { emit('query', undefined); return false },
      compositionstart() {
        clearTimeout(compositionTimer)
        empty.value = false
        emit('composing', true)
        return false
      },
      compositionend(_editor, event) {
        compositionEndTime = event.timeStamp
        clearTimeout(compositionTimer)
        compositionTimer = setTimeout(() => { publish(); showQuery(); emit('composing', false) }, 0)
        return false
      },
    },
  })
})

function insertMention(): void
{
  if (!view || !props.editable || view.composing) { return }
  view.focus()
  view.dispatch(view.state.tr.insertText('@').scrollIntoView())
}

function matchesQuery(editor: EditorView, expected: MentionQuery): boolean
{
  const query = mentionAtCaret(editor.state)
  return props.editable && !editor.composing && query?.from === expected.from && query.to === expected.to && query.query === expected.query
}

function clearMentionQuery(expected: MentionQuery): void
{
  if (!view || !matchesQuery(view, expected)) { return }
  view.focus()
  view.dispatch(view.state.tr.delete(expected.from + 1, expected.to).scrollIntoView())
}

function choose(item: AgentMentionCandidate, expected: MentionQuery): void
{
  if (!view || !matchesQuery(view, expected)) { return }
  const tr = closeHistory(view.state.tr.replaceWith(expected.from, expected.to, mentionNode(item)))
  view.focus()
  view.dispatch(tr.setSelection(TextSelection.create(tr.doc, expected.from + 1)).scrollIntoView())
}

onScopeDispose(() => { clearTimeout(compositionTimer); view?.destroy(); view = undefined })
defineExpose({insertMention, clearMentionQuery, choose})
</script>

<style scoped>
.agent-editor { position: relative; min-width: 0; }
.agent-editor[data-empty]::before { content:attr(data-placeholder); position:absolute; inset:3px 6px auto; pointer-events:none; color:rgba(var(--v-theme-on-surface),.53); line-height:1.45; }
.agent-editor :deep(.agent-input) {
  display:block; width:100%; min-height:2.7em; max-height:9em; overflow-y:auto; overflow-wrap:anywhere;
  margin:0; padding:3px 6px; border:0; border-radius:6px; outline:none; background:transparent;
  font:inherit; line-height:1.45; color:inherit; white-space:pre-wrap;
}
.agent-editor :deep(.agent-input p) { margin:0; }
</style>
