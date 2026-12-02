// @vitest-environment jsdom
import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest'
import {flushPromises, mount, type VueWrapper} from '@vue/test-utils'
import {EditorView} from '@codemirror/view'
import {EditorState} from '@codemirror/state'
import {i18n} from '../src/plugins/i18n'
import {AgentPromptAPI} from '../src/apis/AgentPromptAPI'
import AgentGlobalPromptSettings from '../src/components/agent/AgentGlobalPromptSettings.vue'
import AgentPresetControls from '../src/components/agent/AgentPresetControls.vue'
import MarkdownSourceEditor from '../src/components/common/MarkdownSourceEditor.vue'
import type {AgentConversation} from '../src/models/agentChat'

const container = {template:'<div><header><slot name="header-actions"/></header><slot/><slot name="actions"/></div>'}
const dialog = {props:['modelValue'],template:'<div v-if="modelValue"><slot/></div>'}
const menu = {template:'<div><slot name="activator" :props="{}"/><slot/></div>'}
const textInput = {props:['modelValue','label'],emits:['update:modelValue'],template:'<input :aria-label="label" :value="modelValue" @input="$emit(\'update:modelValue\',$event.target.value)"/>'}
const choice = {props:['modelValue','label','items','disabled'],emits:['update:modelValue'],template:'<select :aria-label="label" :value="modelValue" :disabled="disabled" @change="$emit(\'update:modelValue\',$event.target.value)"><option v-for="i in items" :value="i.value">{{i.title}}</option></select>'}
const button = {props:['disabled','loading','type'],template:'<button :type="type || \'button\'" :disabled="disabled || loading"><slot/></button>'}
const field = {props:['modelValue','label','disabled'],emits:['update:modelValue'],template:'<textarea :value="modelValue" :aria-label="label" :disabled="disabled" @input="$emit(\'update:modelValue\',$event.target.value)"/>'}
const globals = {plugins:[i18n],stubs:{
  VCard:container,ContentCard:container,ContentLoadError:{props:['message'],template:'<p>{{message}}</p>'},ContentLoading:true,
  VDialog:dialog,VMenu:menu,VList:container,VListItem:{props:['title','active','disabled'],template:'<button :disabled="disabled" :aria-pressed="!!active">{{title}}</button>'},
  VListSubheader:container,VIcon:true,VDivider:true,VSpacer:true,VBtn:button,VSelect:choice,VTextField:textInput,VAlert:container,VSnackbar:dialog,
  MarkdownSourceEditor:field,
}}
const wrappers:VueWrapper[] = []
beforeEach(() => { i18n.global.locale.value='zh-CN'; vi.spyOn(AgentPromptAPI,'template').mockResolvedValue({text:'## 当前全局源码'}) })
afterEach(() => { wrappers.splice(0).forEach(x=>x.unmount()); vi.restoreAllMocks() })
function getButton(w:VueWrapper,label:string) {
  const result=w.findAll('button').find(b=>b.text()===label || b.attributes('aria-label')===label)
  expect(result,label).toBeDefined()
  return result!
}
const sample = {id:'p1',name:'复盘',text:'# 第一段\n\n保持 **Markdown**。'}
const chat:AgentConversation = {id:'c1',title:'今天',presetId:null,createdAtUtc:'2026-12-02',updatedAtUtc:'2026-12-02'}

describe('Agent 提示词设置', () => {
  it('CodeMirror 保留 Markdown 源码、响应外部替换并支持只读', async () => {
    const w=mount(MarkdownSourceEditor,{props:{modelValue:sample.text,label:'Markdown 源码',limit:12000},attachTo:document.body})
    wrappers.push(w)
    const view=EditorView.findFromDOM(w.get('.cm-editor').element as HTMLElement)!
    expect(view.state.doc.toString()).toBe(sample.text)
    expect(w.find('.md-heading').exists()).toBe(true)
    view.dispatch({changes:{from:view.state.doc.length,insert:'\n\n- 新项'}})
    expect(w.emitted('update:modelValue')?.at(-1)).toEqual([sample.text+'\n\n- 新项'])
    await w.setProps({modelValue:'日本語\n\n`source`',disabled:true,label:'ソース'})
    expect(view.state.doc.toString()).toBe('日本語\n\n`source`')
    expect(view.state.facet(EditorState.readOnly)).toBe(true)
    expect(w.get('.cm-content').attributes('aria-label')).toBe('ソース')
  })

  it('载入长 CRLF 模板不会回写，保留混合换行，新增列表项沿用 CRLF', async () => {
    const w=mount(MarkdownSourceEditor,{props:{modelValue:'',label:'Markdown 源码',limit:32000},attachTo:document.body})
    wrappers.push(w)
    const raw = '- 第一项\r\n1. 第二项\r\n' + 'x'.repeat(15000) + '\r\n尾部\n'
    await w.setProps({modelValue:raw})
    expect(w.emitted('update:modelValue')).toBeUndefined()
    expect(w.get('.md-count').text()).toContain(String(raw.length))
    expect(w.find('.md-list').exists()).toBe(true)
    const view=EditorView.findFromDOM(w.get('.cm-editor').element as HTMLElement)!
    const afterFirst=view.state.doc.line(1).to
    view.dispatch({changes:{from:afterFirst,insert:'\n- 插入项'}})
    const expected=raw.replace('- 第一项','- 第一项\r\n- 插入项')
    expect(w.emitted('update:modelValue')).toEqual([[expected]])
    await w.setProps({modelValue:expected})
    expect(w.emitted('update:modelValue')).toHaveLength(1)
    const lf=expected.replaceAll('\r\n','\n')
    await w.setProps({modelValue:lf})
    expect(w.emitted('update:modelValue')).toHaveLength(1)
    view.dispatch({changes:{from:0,insert:'# 标题\n'}})
    expect(w.emitted('update:modelValue')?.at(-1)).toEqual(['# 标题\n'+lf])
  })

  it('全局保存失败保留草稿，恢复内置文本需要确认', async () => {
    const builtin='## 默认\n\n- 行', custom='## 自定义'
    vi.spyOn(AgentPromptAPI,'global').mockResolvedValue({text:custom,defaultText:builtin})
    const save=vi.spyOn(AgentPromptAPI,'saveGlobal').mockRejectedValueOnce(Error('网络错误')).mockResolvedValue({text:custom,defaultText:builtin})
    const reset=vi.spyOn(AgentPromptAPI,'resetGlobal').mockResolvedValue({text:builtin,defaultText:builtin})
    const w=mount(AgentGlobalPromptSettings,{global:globals}); wrappers.push(w)
    expect(w.get('.global-prompt-setting .card-header-actions').text()).toContain('编辑全局提示词')
    expect(w.get('.global-prompt-setting').find('p').exists()).toBe(false)
    await getButton(w,'编辑全局提示词').trigger('click'); await flushPromises()
    await w.get('textarea').setValue('# 新草稿')
    await w.get('form').trigger('submit'); await flushPromises()
    expect(save).toHaveBeenCalledWith('# 新草稿')
    expect(w.get('textarea').element.value).toBe('# 新草稿')
    expect(w.text()).toContain('网络错误')
    await getButton(w,'恢复默认提示词').trigger('click')
    expect(reset).not.toHaveBeenCalled()
    await w.findAll('button').filter(b=>b.text()==='恢复默认提示词').at(-1)!.trigger('click'); await flushPromises()
    expect(reset).toHaveBeenCalledOnce()
    expect(w.get('textarea').element.value).toBe(builtin)
  })

  it('个人可创建、编辑、选择及删除，删除已选预设后回到仅全局', async () => {
    const empty={items:[],lastPresetId:null}, first={items:[sample],lastPresetId:null}
    vi.spyOn(AgentPromptAPI,'presets').mockResolvedValue(empty)
    const create=vi.spyOn(AgentPromptAPI,'create').mockResolvedValue(first)
    const update=vi.spyOn(AgentPromptAPI,'update').mockResolvedValue({...first,items:[{...sample,text:'# 更新'}]})
    const pick=vi.spyOn(AgentPromptAPI,'selectAccount').mockResolvedValue({...first,lastPresetId:sample.id})
    const remove=vi.spyOn(AgentPromptAPI,'delete').mockResolvedValue(empty)
    const w=mount(AgentPresetControls,{global:globals}); wrappers.push(w); await flushPromises()
    expect(w.get('header').text()).toContain('新建预设')
    await getButton(w,'新建预设').trigger('click')
    await flushPromises()
    expect(w.get('textarea').element.value).toBe('## 当前全局源码')
    await w.get('input').setValue(sample.name); await w.get('textarea').setValue('  ')
    expect(getButton(w,'保存提示词').element.disabled).toBe(true)
    await w.get('textarea').setValue(sample.text); await w.get('form').trigger('submit'); await flushPromises()
    expect(create).toHaveBeenCalledWith(sample.name,sample.text)
    await getButton(w,'编辑预设 · 复盘').trigger('click')
    expect(w.get('textarea').element.value).toBe(sample.text)
    expect(AgentPromptAPI.template).toHaveBeenCalledTimes(1)
    await w.get('textarea').setValue('# 更新'); await w.get('form').trigger('submit'); await flushPromises()
    expect(update).toHaveBeenCalledWith(sample.id,sample.name,'# 更新')
    await w.get('select').setValue('p1'); await flushPromises()
    expect(pick).toHaveBeenCalledWith('p1')
    expect(w.get('select').element.value).toBe('p1')
    await getButton(w,'删除预设 · 复盘').trigger('click')
    expect(remove).not.toHaveBeenCalled()
    await getButton(w,'删除预设').trigger('click'); await flushPromises()
    expect(remove).toHaveBeenCalledWith('p1')
    expect(w.get('select').element.value).toBe('')
  })

  it('允许将 32000 字符的当前全局原文完整另存为个人预设', async () => {
    const global = '# 标题\r\n' + '题'.repeat(31994)
    vi.mocked(AgentPromptAPI.template).mockResolvedValue({text:global})
    vi.spyOn(AgentPromptAPI,'presets').mockResolvedValue({items:[],lastPresetId:null})
    const create = vi.spyOn(AgentPromptAPI,'create').mockResolvedValue({items:[sample],lastPresetId:null})
    const w=mount(AgentPresetControls,{global:{...globals,stubs:{...globals.stubs,MarkdownSourceEditor}}}); wrappers.push(w); await flushPromises()
    await getButton(w,'新建预设').trigger('click'); await flushPromises()
    expect(w.get('.md-count').text()).toBe('32000 / 32000')
    expect(w.findComponent(MarkdownSourceEditor).emitted('update:modelValue')).toBeUndefined()
    await w.get('input').setValue('完整副本')
    expect(getButton(w,'保存提示词').element.disabled).toBe(false)
    await w.get('form').trigger('submit'); await flushPromises()
    expect(create).toHaveBeenCalledExactlyOnceWith('完整副本',global)
    expect(AgentPromptAPI.template).toHaveBeenCalledOnce()
  })

  it('迟到的全局模板不会覆盖键入过的草稿或后来打开的已有预设', async () => {
    vi.spyOn(AgentPromptAPI,'presets').mockResolvedValue({items:[sample],lastPresetId:null})
    const late: ((value:{text:string})=>void)[] = []
    vi.mocked(AgentPromptAPI.template).mockImplementation(() => new Promise(resolve => late.push(resolve)))
    const w=mount(AgentPresetControls,{global:globals}); wrappers.push(w); await flushPromises()
    await getButton(w,'新建预设').trigger('click')
    await w.get('textarea').setValue('我的草稿'); await w.get('textarea').setValue('')
    late[0]!({text:'# 远端模板'})
    await flushPromises(); expect(w.get('textarea').element.value).toBe('')
    await getButton(w,'取消').trigger('click')
    await getButton(w,'新建预设').trigger('click'); await getButton(w,'取消').trigger('click')
    await getButton(w,'编辑预设 · 复盘').trigger('click')
    late[1]!({text:'# 过时的模板'})
    await flushPromises(); expect(w.get('textarea').element.value).toBe(sample.text)
  })

  it('已有会话使用自己的选择，保存期间阻止重复修改，提交失败保留原名，支持显式仅全局', async () => {
    vi.spyOn(AgentPromptAPI,'presets').mockResolvedValue({items:[sample],lastPresetId:sample.id})
    const account=vi.spyOn(AgentPromptAPI,'selectAccount')
    let release!: (chat:AgentConversation)=>void
    const select=vi.spyOn(AgentPromptAPI,'selectConversation').mockImplementationOnce(()=>new Promise(resolve=>{release=resolve}))
      .mockRejectedValueOnce(Error('保存失败')).mockResolvedValue(chat)
    const w=mount(AgentPresetControls,{props:{compact:true,conversation:chat},global:globals}); wrappers.push(w); await flushPromises()
    expect(w.get('.preset-trigger').text()).toContain('仅使用全局提示词')
    await getButton(w,sample.name).trigger('click'); await getButton(w,sample.name).trigger('click')
    expect(select).toHaveBeenCalledExactlyOnceWith('c1','p1')
    expect(w.emitted('busy')?.at(-1)).toEqual([true])
    release({...chat,presetId:'p1'}); await flushPromises()
    const changed=w.emitted('conversation')!.at(-1)![0] as AgentConversation
    await w.setProps({conversation:changed})
    expect(w.get('.preset-trigger').text()).toContain('复盘')
    await getButton(w,'仅使用全局提示词').trigger('click'); await flushPromises()
    expect(w.get('.preset-trigger').text()).toContain('复盘')
    expect(w.text()).toContain('保存失败')
    await getButton(w,'仅使用全局提示词').trigger('click'); await flushPromises()
    expect(select).toHaveBeenLastCalledWith('c1',null)
    expect(w.emitted('account')?.at(-1)).toEqual([null])
    expect(account).not.toHaveBeenCalled()
  })
})
