import {Schema, type Node as EditorNode} from 'prosemirror-model'
import type {EditorState} from 'prosemirror-state'
import {messageSegments} from './agentMentionSegments'
import type {AgentMention, AgentMentionCandidate} from '@/models/agentChat'

export const MESSAGE_LIMIT = 12000

export const messageSchema = new Schema({
  nodes: {
    doc: {content:'paragraph+'},
    paragraph: {content:'inline*', group:'block', toDOM:() => ['p', 0], parseDOM:[{tag:'p'}]},
    text: {group:'inline'},
    mention: {
      inline:true, group:'inline', atom:true, selectable:false,
      attrs:{kind:{}, id:{}, name:{}},
      leafText:node => '@' + node.attrs.name,
      toDOM:node => ['span', {class:'agent-mention-badge', 'data-kind':node.attrs.kind,
        contenteditable:'false', title:'@' + node.attrs.name + ' · ' + node.attrs.id}, '@' + node.attrs.name],
    },
  },
})

export function readMessage(doc: EditorNode): {text: string; mentions: AgentMention[]}
{
  let text = ''
  const mentions: AgentMention[] = []
  doc.forEach((paragraph, _, index) => {
    if (index > 0) { text += '\n' }
    paragraph.forEach(node => {
      if (node.isText) { text += node.text; return }
      const label = '@' + node.attrs.name
      mentions.push({kind:node.attrs.kind, id:node.attrs.id, start:text.length, length:label.length})
      text += label
    })
  })
  return {text, mentions}
}

export function messageDoc(text: string, mentions: readonly AgentMention[] = []): EditorNode
{
  const paragraphs: EditorNode[] = []
  let row: EditorNode[] = []
  function append(value: string): void
  {
    value.split('\n').forEach((part, index) => {
      if (index > 0) { paragraphs.push(messageSchema.nodes.paragraph.create(null, row)); row = [] }
      if (part) { row.push(messageSchema.text(part)) }
    })
  }
  for (const part of messageSegments(text, mentions))
  {
    if (part.mention) { row.push(mentionNode({kind:part.mention.kind, id:part.mention.id, name:part.text.slice(1)})) }
    else { append(part.text) }
  }
  paragraphs.push(messageSchema.nodes.paragraph.create(null, row))
  return messageSchema.nodes.doc.create(null, paragraphs)
}

export function mentionNode(candidate: AgentMentionCandidate): EditorNode
{
  return messageSchema.nodes.mention.create(candidate)
}

export interface MentionQuery { from: number; to: number; query: string }

export function mentionAtCaret(state: EditorState): MentionQuery | undefined
{
  const {empty, $from} = state.selection
  const text = $from.nodeBefore?.text
  if (!empty || !text) { return }
  const start = Math.max(text.lastIndexOf('@'), text.lastIndexOf('＠'))
  if (start < 0) { return }
  const query = text.slice(start + 1)
  if (query.length > 2048 || /[\r\n\t，。！？、；：…“”「」『』（）【】《》,!?;:]/u.test(query)) { return }
  if (start > 0 && /[a-z0-9._%+-]/iu.test(text[start - 1]!) && /^[a-z0-9_-]+(?:\.[a-z0-9_-]+)+$/iu.test(query)) { return }
  return {from:$from.pos - query.length - 1, to:$from.pos, query}
}
