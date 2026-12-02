import { describe, expect, it } from 'vitest'
import {EditorState, TextSelection} from 'prosemirror-state'
import {mentionAtCaret, messageDoc, readMessage} from '../src/components/agent/agentMentions'
import { operationsAiJsonText, operationsRoomText } from '../src/components/operationsAnalytics/operationsRoomText'
import type { AgentMention } from '../src/models/agentChat'

describe('报表提及引用', () =>
{
  const text = '@同名 @同名'
  const mentions: AgentMention[] = [
    { start: 0, length: 3, kind: 'user', id: '111' },
    { start: 4, length: 3, kind: 'user', id: '222' },
  ]

  it('多行、表情和同名身份按 UTF-16 偏移往返，删除节点即移除完整提及', () =>
  {
    const prefix = '🌙\n'
    const refs = mentions.map(item => ({...item, start:item.start + prefix.length}))
    const doc = messageDoc(prefix + text, refs)
    expect(readMessage(doc)).toEqual({text:prefix + text, mentions:refs})
    const state = EditorState.create({doc})
    const first = doc.child(0).nodeSize + 1
    expect(readMessage(state.tr.delete(first, first + 1).doc)).toEqual({
      text:prefix + ' @同名', mentions:[{...mentions[1], start:prefix.length + 1}],
    })
  })

  it('录像使用原始场次 ID，与同名主播混排时可还原提及、复制纯文本', () =>
  {
    const question = '🌙 @歌回 @歌回'
    const refs: AgentMention[] = [
      {kind:'session', id:'d910c3fa5b534e4394f178371457e225',start:3,length:3},
      {kind:'room',id:'42',start:7,length:3},
    ]
    const doc = messageDoc(question, refs)
    expect(readMessage(doc)).toEqual({text:question,mentions:refs})
    expect(doc.content.textBetween(0, doc.content.size, '\n')).toBe(question)
  })

  it('检索半角或全角提及、支持含空格昵称，遇中文标点或邮箱退出', () =>
  {
    function query(text: string, mentions: AgentMention[] = [])
    {
      const doc = messageDoc(text, mentions)
      return mentionAtCaret(EditorState.create({doc,selection:TextSelection.atEnd(doc)}))?.query
    }
    expect(query('比较 @Blue Moon')).toBe('Blue Moon')
    expect(query('比较＠月')).toBe('月')
    for (const punctuation of '，。！？、；：…“”（）') { expect(query('@月' + punctuation)).toBeUndefined() }
    expect(query(text, mentions)).toBeUndefined()
    expect(query('Alice@')).toBe('')
    expect(query('a@example.com')).toBeUndefined()
  })

  it('还原流式观众代号，保留弹幕原文和昵称里的房间字样', () =>
  {
    const alias = '[[user:1234567890abcdef]]'
    const format = operationsRoomText(['1'], () => '木屋', [{ alias, uid: '2', name: 'Room 1' }])
    expect(format(alias + ' 在 [[room:1]] 发言')).toBe('Room 1 在 木屋 发言')
    expect(format('来自 [[user:1234567', true)).toBe('来自 ')
    expect(JSON.parse(operationsAiJsonText(JSON.stringify({ kind: 'Danmu', user: alias, text: alias }), format)))
      .toEqual({ kind: 'Danmu', user: 'Room 1', text: alias })
  })

  it('回答与澄清选项中出现同名观众时显示各自的 UID', () =>
  {
    const users = [
      { alias: '[[user:0123456789abcdef]]', uid: '9007199254740993', name: '小明' },
      { alias: '[[user:1123456789abcdef]]', uid: '9007199254740994', name: '小明' },
    ]
    const format = operationsRoomText([], () => '', users)
    expect(users.map(user => format(user.alias))).toEqual(['小明 (UID 9007199254740993)', '小明 (UID 9007199254740994)'])
  })
})
