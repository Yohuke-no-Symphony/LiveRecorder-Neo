// @vitest-environment jsdom
import {afterEach, describe, expect, it, vi} from 'vitest'
import {flushPromises, mount, type VueWrapper} from '@vue/test-utils'
import {defineComponent, h, type PropType} from 'vue'
import {createPinia} from 'pinia'
import {createMemoryHistory, createRouter, RouterView} from 'vue-router'
import {AgentAPI} from '../src/apis/AgentAPI'
import {ApiError} from '../src/apis/APIBase'
import {i18n} from '../src/plugins/i18n'
import {useAuthStore} from '../src/stores/auth'
import type {AgentConversation, AgentSharePage, AgentTurn} from '../src/models/agentChat'
import AgentShareDialog from '../src/components/agent/AgentShareDialog.vue'
import AgentSharedView from '../src/components/agent/AgentSharedView.vue'
import AgentView from '../src/views/AgentView.vue'

const mounted: VueWrapper[] = []
afterEach(() => { mounted.splice(0).forEach(wrapper => wrapper.unmount()); vi.useRealTimers(); vi.restoreAllMocks() })
const card = defineComponent({setup:(_, {slots}) => () => h('section',slots.default?.())})
const dialog = defineComponent({props:{modelValue:Boolean},setup:(props,{slots}) => () =>
  props.modelValue ? h('section',{role:'dialog'},slots.default?.()) : null})
const button = defineComponent({props:{type:String,disabled:Boolean,loading:Boolean},setup:(props,{slots}) => () =>
  h('button',{type:props.type ?? 'button',disabled:props.disabled || props.loading},slots.default?.())})
const field = defineComponent({props:{modelValue:String,label:String,disabled:Boolean},emits:['update:modelValue'],setup:(props,{emit}) => () =>
  h('input',{value:props.modelValue,'aria-label':props.label,disabled:props.disabled,onInput:(e:Event) => emit('update:modelValue',(e.target as HTMLInputElement).value)})})
const selector = defineComponent({
  props:{modelValue:String,disabled:Boolean,label:String,itemTitle:{type:String,required:true},itemValue:{type:String,required:true},
    items:{type:Array as PropType<Record<string,string>[]>,required:true}},
  emits:['update:modelValue'],
  setup:(props,{emit}) => () => h('select',{value:props.modelValue ?? '',disabled:props.disabled,'aria-label':props.label,
    onChange:(e:Event) => emit('update:modelValue',(e.target as HTMLSelectElement).value)},[
    h('option',{value:''}), ...props.items.map(item => h('option',{value:item[props.itemValue]},item[props.itemTitle])),
  ]),
})
const row = defineComponent({props:{title:String},setup:(props,{slots}) => () => h('div',[props.title,slots.append?.()])})
const globals = {plugins:[i18n],stubs:{VBtn:button,VIcon:true,VDialog:dialog,ContentCard:card,VTextField:field,VAutocomplete:selector,
  VSelect:selector,VList:card,VListItem:row,VAlert:card,ConfirmDialog:true,ContentLoading:true}}
function action(wrapper: VueWrapper, text: string)
{
  const result = wrapper.findAll('button').find(button => button.text() === text)
  expect(result, 'button ' + text).toBeDefined()
  return result!
}
const chat = (id:string):AgentConversation => ({id,title:id,createdAtUtc:'2026-12-01',updatedAtUtc:'2026-12-02'})
const turn = (id:string,state='Completed'):AgentTurn => ({id,question:'问题 '+id,state,draft:'答复 '+id,activities:[],guidance:[],
  createdAtUtc:'2026-12-01',updatedAtUtc:'2026-12-02'})
function page():AgentSharePage
{
  return {id:'s',revision:'r1',title:'一份共享快照',publishedAtUtc:'2026-12-02',nextBefore:'older',files:[
    {id:'file',name:'统计图.png',contentType:'image/png',size:120},
    {id:'other',name:'不在此回合的附件',contentType:'text/plain',size:20},
  ],turns:[{...turn('t1'),draft:'答复 [统计图](sandbox:/统计图.png)',question:'比较 @星星',mentions:[{kind:'user',id:'27',start:3,length:3}],model:'m',guidance:['仅晚场'],
    guidanceOffsets:[2],activities:[{name:'read_statistics',state:'Completed',draftOffset:2}],artifactIds:['file']}]}
}

describe('Agent 会话授权和快照', () => {
  it('授权需要选中账号和已结束回合，授权期间防止重复发布，撤销后刷新授权列表', async () => {
    vi.useFakeTimers()
    vi.spyOn(AgentAPI,'recipients').mockResolvedValue([{id:'r1',displayName:'同名'},{id:'r2',displayName:'同名'}])
    const grant = {recipientId:'r2',displayName:'同名',publishedAtUtc:'2026-12-02'}
    vi.spyOn(AgentAPI,'managedShares').mockResolvedValueOnce([]).mockResolvedValueOnce([grant]).mockResolvedValueOnce([])
    let complete!: () => void
    const publish = vi.spyOn(AgentAPI,'publishShare').mockImplementation(() => new Promise<void>(resolve => {complete=resolve}))
    const revoke = vi.spyOn(AgentAPI,'revokeShare').mockResolvedValue(undefined)
    const wrapper = mount(AgentShareDialog,{props:{conversationId:'a',turns:[turn('t1'),turn('t2'),turn('active','Running')]},global:globals})
    mounted.push(wrapper)
    await vi.advanceTimersByTimeAsync(1)
    const recipient = wrapper.get('select[aria-label="接收账号"]')
    const through = wrapper.get('select[aria-label="分享到哪一轮"]')
    expect(action(wrapper,'发布快照').element.disabled).toBe(true)
    expect(through.findAll('option').map(o => o.element.value)).toEqual(['','t2','t1'])
    await recipient.setValue('r2')
    await through.setValue('t1')
    await wrapper.get('form').trigger('submit')
    await wrapper.get('form').trigger('submit')
    expect(publish).toHaveBeenCalledExactlyOnceWith('a','r2','t1')
    expect((recipient.element as HTMLSelectElement).disabled).toBe(true)
    expect((through.element as HTMLSelectElement).disabled).toBe(true)
    expect(action(wrapper,'关闭').element.disabled).toBe(true)
    expect(action(wrapper,'发布快照').element.disabled).toBe(true)
    expect(wrapper.emitted('busy')?.at(-1)).toEqual([true])
    complete()
    await flushPromises()
    expect(wrapper.get('[role=status]').text()).toBe('已发布快照')
    await action(wrapper,'撤销分享').trigger('click')
    await flushPromises()
    expect(revoke).toHaveBeenCalledExactlyOnceWith('a','r2')
    expect(wrapper.get('[role=status]').text()).toBe('已撤销分享')
    expect(wrapper.findAll('button').some(row => row.text() === '撤销分享')).toBe(false)
  })

  it('没有可分享回合时即使选好接收者也不能发布，关闭不产生写请求', async () => {
    vi.useFakeTimers()
    vi.spyOn(AgentAPI,'recipients').mockResolvedValue([{id:'r1',displayName:'接收者'}])
    vi.spyOn(AgentAPI,'managedShares').mockResolvedValue([])
    const publish = vi.spyOn(AgentAPI,'publishShare')
    const wrapper = mount(AgentShareDialog,{props:{conversationId:'a',turns:[turn('q','Queued')]},global:globals})
    mounted.push(wrapper)
    await vi.advanceTimersByTimeAsync(1)
    await wrapper.get('select[aria-label="接收账号"]').setValue('r1')
    expect(action(wrapper,'发布快照').element.disabled).toBe(true)
    await action(wrapper,'关闭').trigger('click')
    expect(wrapper.emitted('close')).toHaveLength(1)
    expect(publish).not.toHaveBeenCalled()
  })

  it('共享快照只提供展示、授权附件和独立分支，重试复用同一请求', async () => {
    vi.spyOn(AgentAPI,'sharedPage').mockResolvedValue(page())
    const fork = vi.spyOn(AgentAPI,'forkShared').mockRejectedValueOnce(new Error('暂时离线')).mockResolvedValueOnce(chat('new'))
    const wrapper = mount(AgentSharedView,{props:{shareId:'s'},global:globals})
    mounted.push(wrapper)
    await flushPromises()
    expect(wrapper.get('h1').text()).toBe('一份共享快照')
    expect(wrapper.get('.agent-mention-badge').attributes('title')).toBe('27')
    expect(wrapper.text()).toContain('汇总直播数据')
    expect(wrapper.find('textarea, [contenteditable], summary').exists()).toBe(false)
    expect(wrapper.findAll('a').map(a => a.attributes('href'))).toEqual([expect.stringMatching(/\/api\/agent\/shares\/s\/artifacts\/file\?download=1$/u)])
    const thumbnail = wrapper.get('button.shared-image')
    expect(thumbnail.get('img').attributes('alt')).toBe('统计图.png')
    await thumbnail.trigger('click')
    const preview = wrapper.get('[role="dialog"]')
    expect(preview.get('img').attributes('src')).toMatch(/\/api\/agent\/shares\/s\/artifacts\/file$/u)
    await preview.get('button[aria-label="关闭"]').trigger('click')
    expect(wrapper.find('[role="dialog"]').exists()).toBe(false)
    await wrapper.get('.agent-file-link').trigger('click')
    expect(wrapper.get('[role="dialog"] img').attributes('alt')).toBe('统计图.png')
    await wrapper.get('[role="dialog"] button[aria-label="关闭"]').trigger('click')
    await action(wrapper,'分支到我的会话').trigger('click')
    await flushPromises()
    expect(wrapper.text()).toContain('暂时离线')
    await action(wrapper,'分支到我的会话').trigger('click')
    await flushPromises()
    expect(fork.mock.calls[0]).toEqual(['s','r1',expect.any(String)])
    expect(fork.mock.calls[1]).toEqual(fork.mock.calls[0])
    expect(wrapper.emitted('fork')).toEqual([[chat('new')]])
  })

  it.each(['page','fork'])('授权撤销在 %s 操作收到拒绝后移除快照、附件和分支入口', async kind => {
    const denial = new ApiError(403,'授权已撤销')
    vi.spyOn(AgentAPI,'sharedPage').mockResolvedValueOnce(page()).mockRejectedValue(denial)
    vi.spyOn(AgentAPI,'forkShared').mockRejectedValue(denial)
    const wrapper = mount(AgentSharedView,{props:{shareId:'s'},global:globals})
    mounted.push(wrapper)
    await flushPromises()
    await action(wrapper,kind === 'page' ? '加载更早记录' : '分支到我的会话').trigger('click')
    await flushPromises()
    expect(wrapper.text()).toContain('授权已撤销')
    expect(wrapper.findAll('article, a, img')).toHaveLength(0)
    expect(wrapper.text()).not.toContain('分支到我的会话')
  })
})

async function openHistory()
{
  const records = [chat('a'),chat('b'),{...chat('hidden'),title:'',accessRestricted:true}]
  vi.spyOn(AgentAPI,'list').mockResolvedValue({items:records})
  vi.spyOn(AgentAPI,'models').mockResolvedValue({defaultModel:'old',models:['old','new'],defaultProviderId:'p1',defaultReasoningEffort:'Low',
    providers:[{id:'p1',name:'甲',defaultModel:'old',models:[{id:'old',reasoningEfforts:['Default','Low']}]},
      {id:'p2',name:'乙',defaultModel:'new',models:[{id:'new',reasoningEfforts:['Default','High']}]}]})
  const original = {...turn('previous'),providerId:'p1',model:'old',reasoningEffort:'Low'}
  vi.spyOn(AgentAPI,'read').mockResolvedValue({conversation:chat('a'),turns:[original],artifacts:[]})
  vi.spyOn(AgentAPI,'watch').mockImplementation((_,signal) => new Promise(resolve => signal.addEventListener('abort',() => resolve(),{once:true})))
  const router = createRouter({history:createMemoryHistory(),routes:[{path:'/agent/:conversationId?',name:'agent-chat',component:AgentView}]})
  await router.push('/agent/a')
  const pinia = createPinia()
  useAuthStore(pinia).user = {id:'owner',email:'owner@example.test',displayName:'所有者',role:'User',status:'Active',permissions:['agent.use']}
  const wrapper = mount(RouterView,{global:{...globals,plugins:[router,pinia,i18n]}})
  mounted.push(wrapper)
  await flushPromises()
  return {wrapper,original}
}

describe('已有 Agent 会话', () => {
  it('历史列表与页头均能改名，取消保留原名，受限会话无改名按钮', async () => {
    const rename = vi.spyOn(AgentAPI,'rename').mockImplementation(async (id,title) => ({...chat(id),title,updatedAtUtc:'2026-12-03'}))
    const {wrapper} = await openHistory()
    expect(wrapper.findAll('.agent-history-row').find(row => row.text().includes('无权访问的对话'))!.find('[title="重命名"]').exists()).toBe(false)
    await wrapper.get('button[aria-label="重命名 · b"]').trigger('click')
    await wrapper.get('input[aria-label="会话名称"]').setValue('临时')
    await action(wrapper,'关闭').trigger('click')
    expect(rename).not.toHaveBeenCalled()
    await wrapper.get('button[aria-label="重命名"]').trigger('click')
    await wrapper.get('input[aria-label="会话名称"]').setValue('   ')
    expect(action(wrapper,'保存名称').element.disabled).toBe(true)
    await wrapper.get('input[aria-label="会话名称"]').setValue('  新标题  ')
    await wrapper.get('[role=dialog] form').trigger('submit')
    await flushPromises()
    expect(rename).toHaveBeenCalledWith('a','新标题')
    expect(wrapper.get('.agent-top h1').text()).toBe('新标题')
    expect(wrapper.get('.agent-history-row.is-selected a').text()).toBe('新标题')
    await wrapper.get('button[aria-label="重命名 · b"]').trigger('click')
    await wrapper.get('input[aria-label="会话名称"]').setValue('列表新标题')
    await wrapper.get('[role=dialog] form').trigger('submit')
    await flushPromises()
    expect(rename).toHaveBeenCalledWith('b','列表新标题')
    expect(wrapper.get('.agent-top h1').text()).toBe('新标题')
  })

  it('列表标签可按方向键切换，接收者打开分享后只显示授权快照', async () => {
    const shared = page()
    vi.spyOn(AgentAPI,'received').mockResolvedValue({items:[{id:shared.id,title:shared.title,publishedAtUtc:shared.publishedAtUtc}]})
    vi.spyOn(AgentAPI,'sharedPage').mockResolvedValue(shared)
    const {wrapper} = await openHistory()
    const tabs = wrapper.findAll('[role=tab]')
    expect(tabs.map(tab => tab.attributes('aria-selected'))).toEqual(['true','false'])
    await tabs[0]!.trigger('keydown',{key:'ArrowRight'})
    await flushPromises()
    expect(wrapper.get('[role=tabpanel]').attributes('aria-labelledby')).toBe(tabs[1]!.attributes('id'))
    await tabs[1]!.trigger('keydown',{key:'Home'})
    expect(tabs[0]!.attributes('aria-selected')).toBe('true')
    await tabs[0]!.trigger('keydown',{key:'End'})
    await flushPromises()
    await wrapper.get('[role=tabpanel] a').trigger('click')
    await flushPromises()
    expect(wrapper.get('.shared-view h1').text()).toBe(shared.title)
    expect(wrapper.find('.agent-composer, [title="重命名"], [title="分享会话"]').exists()).toBe(false)
  })

  it('历史对话通过真实 composer 选择新供应商、模型与强度，只用于发送的新回合', async () => {
    const send = vi.spyOn(AgentAPI,'send').mockResolvedValue(turn('next','Queued'))
    const {wrapper,original} = await openHistory()
    await wrapper.get('.picker-trigger').trigger('click')
    await wrapper.get('.model-toggle').trigger('click')
    await wrapper.get('[role=group][aria-label="乙"] [role=option]').trigger('click')
    const effort = wrapper.get<HTMLInputElement>('input[type=range]')
    expect(effort.element.max).toBe('1')
    await effort.setValue('1')
    expect(effort.attributes('aria-valuetext')).toBe('高')
    await effort.trigger('keydown.esc')
    const input = wrapper.get('[role=textbox] p')
    input.element.textContent = '按新模型继续'
    await flushPromises()
    await wrapper.get('.agent-composer').trigger('submit')
    await flushPromises()
    expect(send).toHaveBeenCalledExactlyOnceWith('a',expect.any(String),'按新模型继续',[],'new',{providerId:'p2',reasoningEffort:'High'})
    expect(original).toMatchObject({providerId:'p1',model:'old',reasoningEffort:'Low'})
    expect(wrapper.get('.agent-turn-model').text()).toContain('old')
  })
})
