// @vitest-environment jsdom
import {afterEach, describe, expect, it, vi} from 'vitest'
import {flushPromises, mount, type VueWrapper} from '@vue/test-utils'
import {defineComponent, h, type PropType} from 'vue'
import {createPinia} from 'pinia'
import {createMemoryHistory, createRouter, RouterLink, RouterView, type RouteLocationRaw} from 'vue-router'
import {AgentAPI} from '../src/apis/AgentAPI'
import {ApiError} from '../src/apis/APIBase'
import * as shareLinks from '../src/utilities/shareLinks'
import {i18n} from '../src/plugins/i18n'
import {useAuthStore} from '../src/stores/auth'
import type {AgentConversation, AgentShareLink, AgentSharePage, AgentTurn} from '../src/models/agentChat'
import AgentShareDialog from '../src/components/agent/AgentShareDialog.vue'
import AgentSharedView from '../src/components/agent/AgentSharedView.vue'
import AgentShareView from '../src/views/AgentShareView.vue'
import AgentView from '../src/views/AgentView.vue'

const mounted: VueWrapper[] = []
afterEach(() => { mounted.splice(0).forEach(wrapper => wrapper.unmount()); vi.useRealTimers(); vi.restoreAllMocks() })
const card = defineComponent({setup:(_, {slots}) => () => h('section',slots.default?.())})
const dialog = defineComponent({props:{modelValue:Boolean},setup:(props,{slots}) => () =>
  props.modelValue ? h('section',{role:'dialog'},slots.default?.()) : null})
const button = defineComponent({
  props:{type:String,disabled:Boolean,loading:Boolean,to:[String,Object] as PropType<RouteLocationRaw>},
  setup:(props,{slots}) => () => props.to ? h(RouterLink,{to:props.to},slots.default) :
    h('button',{type:props.type ?? 'button',disabled:props.disabled || props.loading},slots.default?.()),
})
const field = defineComponent({props:{modelValue:String,label:String,disabled:Boolean,readonly:Boolean},emits:['update:modelValue'],setup:(props,{emit}) => () =>
  h('input',{value:props.modelValue,'aria-label':props.label,disabled:props.disabled,readOnly:props.readonly,onInput:(e:Event) => emit('update:modelValue',(e.target as HTMLInputElement).value)})})
const selector = defineComponent({
  props:{modelValue:String,disabled:Boolean,label:String,itemTitle:{type:String,required:true},itemValue:{type:String,required:true},
    items:{type:Array as PropType<Record<string,string>[]>,required:true}},
  emits:['update:modelValue'],
  setup:(props,{emit}) => () => h('select',{value:props.modelValue ?? '',disabled:props.disabled,'aria-label':props.label,
    onChange:(e:Event) => emit('update:modelValue',(e.target as HTMLSelectElement).value)},[
    h('option',{value:''}), ...props.items.map(item => h('option',{value:item[props.itemValue]},item[props.itemTitle])),
  ]),
})
const checkbox = defineComponent({
  props: {modelValue: Boolean, disabled: Boolean, readonly: Boolean, label: String}, emits: ['update:modelValue'],
  setup: (props, {emit}) => () => h('input', {
    type: 'checkbox', checked: props.modelValue, disabled: props.disabled, 'aria-readonly': props.readonly, 'aria-label': props.label,
    onChange: (event: Event) => emit('update:modelValue', (event.target as HTMLInputElement).checked),
  }),
})
const snackbar = defineComponent({props:{modelValue:Boolean},setup:(props,{slots}) => () =>
  props.modelValue ? h('div',{'data-snackbar':''},slots.default?.()) : null})
const globals = {plugins:[i18n],stubs:{VBtn:button,VIcon:true,VDialog:dialog,VCard:card,VCardText:card,VTextField:field,
  VSelect:selector,VCheckbox:checkbox,VAlert:card,VSnackbar:snackbar,ConfirmDialog:true,ContentLoading:true}}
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
  return {id:'s',revision:'r1',canJoin:true,title:'一份共享快照',publishedAtUtc:'2026-12-02',nextBefore:'older',files:[
    {id:'file',name:'统计图.png',contentType:'image/png',size:120},
    {id:'other',name:'不在此回合的附件',contentType:'text/plain',size:20},
  ],turns:[{...turn('t1'),draft:'答复 [统计图](sandbox:/统计图.png)',question:'比较 @星星',mentions:[{kind:'user',id:'27',start:3,length:3}],model:'m',guidance:['仅晚场'],
    guidanceOffsets:[2],activities:[{name:'read_statistics',state:'Completed',draftOffset:2}],artifactIds:['file']}]}
}

function shareLink(id: string, throughTurnId: string, allowUnprivilegedView = false): AgentShareLink
{
  return {id, token: 'token-' + id, throughTurnId, throughQuestion: '问题 ' + throughTurnId, allowUnprivilegedView,
    publishedAtUtc: '2026-12-02T07:00:00Z'}
}

async function openShareDialog(turns: AgentTurn[])
{
  const router = createRouter({history: createMemoryHistory(), routes: [
    {path: '/', component: card}, {path: '/shares/agent/:token', name: 'shared-agent', component: AgentShareView},
  ]})
  await router.push('/')
  const wrapper = mount(AgentShareDialog, {props: {conversationId: 'a', turns}, global: {...globals, plugins: [router, i18n]}})
  mounted.push(wrapper)
  await flushPromises()
  return wrapper
}

describe('Agent 链接分享与快照', () => {
  it('创建后底部切换为关闭、撤销和复制，多条链接可以独立查看和操作', async () => {
    const previous = shareLink('old', 't2')
    const created = shareLink('new', 't1', true)
    vi.spyOn(AgentAPI, 'managedShares').mockResolvedValue([previous])
    let complete!: (link: AgentShareLink) => void
    const publish = vi.spyOn(AgentAPI, 'publishShare').mockImplementation(() => new Promise(resolve => { complete = resolve }))
    const revoke = vi.spyOn(AgentAPI, 'revokeShare').mockResolvedValue(undefined)
    const copy = vi.spyOn(shareLinks, 'copyShareLink').mockResolvedValueOnce(false).mockResolvedValue(true)
    const wrapper = await openShareDialog([turn('t1'), turn('t2'), turn('active', 'Running')])
    expect(wrapper.get<HTMLInputElement>('input[aria-label="链接"]').element.value).toContain('/shares/agent/token-old')
    await action(wrapper, '新建链接').trigger('click')
    expect(wrapper.get('.card-actions').findAll('button').map(button => button.text())).toEqual(['关闭', '创建分享链接'])
    const through = wrapper.get('select[aria-label="分享到哪一轮"]')
    const allow = wrapper.get<HTMLInputElement>('input[type=checkbox]')
    expect(through.findAll('option').map(option => option.element.value)).toEqual(['', 't2', 't1'])
    expect(allow.element.checked).toBe(false)
    await through.setValue('t1')
    await allow.setValue(true)
    await wrapper.get('form').trigger('submit')
    await wrapper.get('form').trigger('submit')
    expect(publish).toHaveBeenCalledExactlyOnceWith('a', 't1', true, expect.any(String))
    expect(allow.element.disabled).toBe(true)
    expect(action(wrapper, '关闭').element.disabled).toBe(true)
    expect(wrapper.emitted('busy')?.at(-1)).toEqual([true])
    complete(created)
    await flushPromises()
    expect(wrapper.find('form, time, li').exists()).toBe(false)
    expect(wrapper.get('.card-actions').findAll('button').map(button => button.text())).toEqual(['关闭', '撤销分享', '复制链接'])
    const saved = wrapper.get<HTMLSelectElement>('select[aria-label="已创建的链接"]')
    expect(saved.element.value).toBe('new')
    expect(saved.findAll('option').map(option => option.text())).toEqual(['', '问题 t1', '问题 t2'])
    const savedAccess = wrapper.get<HTMLInputElement>('input[type=checkbox]')
    expect(savedAccess.attributes('aria-readonly')).toBe('true')
    expect(savedAccess.element.checked).toBe(true)
    const url = new URL('/shares/agent/token-new', window.location.origin).href
    const previousUrl = new URL('/shares/agent/token-old', window.location.origin).href
    const linkField = wrapper.get<HTMLInputElement>('input[aria-label="链接"]')
    expect(linkField.element.value).toBe(url)
    await action(wrapper, '复制链接').trigger('click')
    expect(copy).toHaveBeenCalledWith(url)
    expect(wrapper.get('[role=status]').text()).toBe('请选择链接并手动复制。')
    await saved.setValue('old')
    expect(linkField.element.value).toBe(previousUrl)
    expect(savedAccess.element.checked).toBe(false)
    expect(wrapper.find('[role=status]').exists()).toBe(false)
    await action(wrapper, '复制链接').trigger('click')
    expect(copy).toHaveBeenLastCalledWith(previousUrl)
    expect(wrapper.get('[data-snackbar]').text()).toBe('链接已复制')
    await saved.setValue('new')
    await action(wrapper, '撤销分享').trigger('click')
    await flushPromises()
    expect(revoke).toHaveBeenCalledExactlyOnceWith('a', created.id)
    expect(wrapper.find('select').exists()).toBe(false)
    expect(linkField.element.value).toBe(previousUrl)
  })

  it('同次提交重试复用请求 ID，明确再次发布时生成新 ID', async () => {
    vi.spyOn(AgentAPI, 'managedShares').mockResolvedValue([])
    const publish = vi.spyOn(AgentAPI, 'publishShare')
      .mockRejectedValueOnce(new Error('暂时离线')).mockResolvedValueOnce(shareLink('first', 't'))
      .mockResolvedValueOnce(shareLink('second', 't'))
    const wrapper = await openShareDialog([turn('t')])
    for (let index = 0; index < 2; index++) {
      await wrapper.get('form').trigger('submit')
      await flushPromises()
    }
    await action(wrapper, '新建链接').trigger('click')
    await action(wrapper, '已创建的链接').trigger('click')
    expect(wrapper.get<HTMLInputElement>('input[aria-label="链接"]').element.value).toContain('/shares/agent/token-first')
    await action(wrapper, '新建链接').trigger('click')
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    const [first, retry, next] = publish.mock.calls
    expect(first).toEqual(['a', 't', false, expect.any(String)])
    expect(retry).toEqual(first)
    expect(next![3]).not.toEqual(first![3])
    expect(wrapper.get('select').findAll('option').map(option => option.element.value)).toEqual(['', 'second', 'first'])
  })

  it('没有已结束回合时不能发布，关闭不会写入', async () => {
    vi.spyOn(AgentAPI, 'managedShares').mockResolvedValue([])
    const publish = vi.spyOn(AgentAPI, 'publishShare')
    const wrapper = await openShareDialog([turn('q', 'Queued')])
    expect(action(wrapper, '创建分享链接').element.disabled).toBe(true)
    await wrapper.get('form').trigger('submit')
    await action(wrapper, '关闭').trigger('click')
    expect(wrapper.emitted('close')).toHaveLength(1)
    expect(publish).not.toHaveBeenCalled()
  })

  it('只读账号可阅读、预览和下载快照附件，浏览期间不加入会话', async () => {
    vi.spyOn(AgentAPI, 'sharedPage').mockResolvedValue({...page(), canJoin:false})
    const join = vi.spyOn(AgentAPI, 'joinShare')
    const wrapper = mount(AgentSharedView,{props:{token:'example'},global:globals})
    mounted.push(wrapper)
    await flushPromises()
    expect(wrapper.get('h2').text()).toBe('一份共享快照')
    expect(wrapper.get('.agent-mention-badge').attributes('title')).toBe('27')
    expect(wrapper.text()).toContain('汇总直播数据')
    expect(wrapper.text()).not.toContain('加入我的 Agent 记录')
    expect(wrapper.find('textarea, [contenteditable], summary').exists()).toBe(false)
    expect(wrapper.findAll('a').map(a => a.attributes('href'))).toEqual([expect.stringMatching(/\/api\/agent\/share-links\/example\/artifacts\/file\?download=1$/u)])
    const thumbnail = wrapper.get('button.shared-image')
    expect(thumbnail.get('img').attributes('alt')).toBe('统计图.png')
    await thumbnail.trigger('click')
    const preview = wrapper.get('[role="dialog"]')
    expect(preview.get('img').attributes('src')).toMatch(/\/api\/agent\/share-links\/example\/artifacts\/file$/u)
    await preview.get('button[aria-label="关闭"]').trigger('click')
    expect(wrapper.find('[role="dialog"]').exists()).toBe(false)
    await wrapper.get('.agent-file-link').trigger('click')
    expect(wrapper.get('[role="dialog"] img').attributes('alt')).toBe('统计图.png')
    expect(join).not.toHaveBeenCalled()
  })

  it.each(['page','join'])('授权撤销后 %s 操作清空卡片及附件', async kind => {
    const denial = new ApiError(403,'授权已撤销')
    vi.spyOn(AgentAPI,'sharedPage').mockResolvedValueOnce(page()).mockRejectedValue(denial)
    vi.spyOn(AgentAPI,'joinShare').mockRejectedValue(denial)
    const wrapper = mount(AgentSharedView,{props:{token:'s'},global:globals})
    mounted.push(wrapper)
    await flushPromises()
    await action(wrapper,kind === 'page' ? '加载更早记录' : '加入我的 Agent 记录').trigger('click')
    await flushPromises()
    expect(wrapper.text()).toContain('授权已撤销')
    expect(wrapper.findAll('article, a, img')).toHaveLength(0)
    expect(wrapper.text()).not.toContain('加入我的 Agent 记录')
  })

  it('失去加入资格时，允许无权限账号查看的快照仍可阅读和下载', async () => {
    vi.spyOn(AgentAPI, 'sharedPage').mockResolvedValueOnce(page()).mockResolvedValueOnce({...page(), canJoin:false})
    vi.spyOn(AgentAPI, 'joinShare').mockRejectedValue(new ApiError(403, '权限已更新'))
    const wrapper = mount(AgentSharedView, {props: {token:'s'}, global:globals})
    mounted.push(wrapper)
    await flushPromises()
    await action(wrapper, '加入我的 Agent 记录').trigger('click')
    await flushPromises()
    expect(wrapper.get('article a[download]').attributes('download')).toBe('统计图.png')
    expect(wrapper.text()).not.toContain('加入我的 Agent 记录')
  })
})

async function openHistory(turns?: AgentTurn[], parentId?: string)
{
  const records = [chat('a'),chat('b'),{...chat('hidden'),title:'',accessRestricted:true}]
  vi.spyOn(AgentAPI,'list').mockResolvedValue({items:records})
  vi.spyOn(AgentAPI,'models').mockResolvedValue({defaultModel:'old',models:['old','new'],defaultProviderId:'p1',defaultReasoningEffort:'Low',
    providers:[{id:'p1',name:'甲',defaultModel:'old',models:[{id:'old',reasoningEfforts:['Default','Low']}]},
      {id:'p2',name:'乙',defaultModel:'new',models:[{id:'new',reasoningEfforts:['Default','High']}]}]})
  const original = {...turn('previous'),providerId:'p1',model:'old',reasoningEffort:'Low'}
  const conversation = {...chat('a'),parentId}
  vi.spyOn(AgentAPI,'read').mockResolvedValue({conversation,turns:turns ?? [original],artifacts:[]})
  const stream = vi.spyOn(AgentAPI,'watch').mockImplementation((_,signal) => new Promise(resolve => signal.addEventListener('abort',() => resolve(),{once:true})))
  const router = createRouter({history:createMemoryHistory(),routes:[
    {path:'/agent/:conversationId?',name:'agent-chat',component:AgentView},
    {path:'/shares/agent/:token',name:'shared-agent',component:AgentShareView},
  ]})
  await router.push('/agent/a')
  const pinia = createPinia()
  useAuthStore(pinia).user = {id:'owner',email:'owner@example.test',displayName:'所有者',role:'User',status:'Active',permissions:['agent.use']}
  const wrapper = mount(RouterView,{global:{...globals,plugins:[router,pinia,i18n]}})
  mounted.push(wrapper)
  await flushPromises()
  return {wrapper,original,router,conversation,stream}
}

describe('已有 Agent 会话', () => {
  it('首轮生成时能从页头打开分享、管理已有链接，首轮结束后自动允许创建', async () => {
    vi.spyOn(AgentAPI,'managedShares').mockResolvedValue([shareLink('saved','t1')])
    const revoke = vi.spyOn(AgentAPI,'revokeShare').mockResolvedValue(undefined)
    const publish = vi.spyOn(AgentAPI,'publishShare').mockResolvedValue(shareLink('new','t1'))
    const {wrapper,router,conversation,stream} = await openHistory([turn('t1','Running')],'parent')
    expect(wrapper.get('.agent-top a[aria-label="打开原对话"]').attributes('href')).toBe('/agent/parent')
    const trigger = wrapper.get('.agent-top button[aria-haspopup="dialog"]')
    expect(trigger.text()).toBe('')
    expect(trigger.attributes('aria-label')).toBe('分享会话')
    expect(trigger.attributes('title')).toBe('分享会话')
    expect(trigger.attributes('type')).toBe('button')
    await trigger.trigger('click')
    await flushPromises()
    const modal = wrapper.get('[role=dialog][aria-label="分享会话"]')
    expect(router.currentRoute.value.fullPath).toBe('/agent/a')
    expect(modal.get('input[aria-label="链接"]').element).toHaveProperty('value', new URL('/shares/agent/token-saved', window.location.origin).href)
    await action(wrapper,'撤销分享').trigger('click')
    await flushPromises()
    expect(revoke).toHaveBeenCalledWith('a','saved')
    expect(modal.get('[role=status]').text()).toContain('首轮')
    expect(action(wrapper,'创建分享链接').element.disabled).toBe(true)
    await modal.get('form').trigger('submit')
    expect(publish).not.toHaveBeenCalled()
    const [, signal, snapshot] = stream.mock.calls[0]!
    expect(signal.aborted).toBe(false)
    snapshot({conversation,turns:[{...turn('t1'),draft:'首轮已写完'}],artifacts:[]})
    await flushPromises()
    expect(wrapper.get('.agent-main').text()).toContain('首轮已写完')
    expect(modal.get<HTMLSelectElement>('select').element.value).toBe('t1')
    expect(action(wrapper,'创建分享链接').element.disabled).toBe(false)
    await modal.get('form').trigger('submit')
    await flushPromises()
    expect(publish).toHaveBeenCalledExactlyOnceWith('a','t1',false,expect.any(String))
    expect(router.currentRoute.value.fullPath).toBe('/agent/a')
  })

  it('点击已有回合的分享入口保留路由与截止选择，截止前出现活动回合时重新选取', async () => {
    vi.spyOn(AgentAPI,'managedShares').mockRejectedValue(new ApiError(404,'分享链接暂时无法读取'))
    const {wrapper,router,conversation,stream} = await openHistory([turn('t1'),turn('t2'),turn('t3','Running')])
    await wrapper.get('.agent-top button[aria-haspopup="dialog"]').trigger('click')
    await flushPromises()
    const modal = wrapper.get('[role=dialog][aria-label="分享会话"]')
    expect(modal.text()).toContain('分享链接暂时无法读取')
    expect(wrapper.get('.agent-main').text()).not.toContain('分享链接暂时无法读取')
    const through = modal.get<HTMLSelectElement>('select')
    expect(through.element.value).toBe('t2')
    await through.setValue('t1')
    const snapshot = stream.mock.calls[0]![2]
    snapshot({conversation,turns:[turn('t3')],artifacts:[]})
    await flushPromises()
    expect(through.element.value).toBe('t1')
    await through.setValue('t3')
    snapshot({conversation,turns:[turn('t2','AwaitingUserInput')],artifacts:[]})
    await flushPromises()
    expect(through.element.value).toBe('t1')
    expect(through.findAll('option').map(option => option.element.value)).toEqual(['','t1'])
    expect(router.currentRoute.value.fullPath).toBe('/agent/a')
  })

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

  it('独立链接只加载快照，点击加入后才进入个人会话', async () => {
    vi.spyOn(AgentAPI, 'sharedPage').mockResolvedValue(page())
    const join = vi.spyOn(AgentAPI, 'joinShare').mockResolvedValue(chat('mine'))
    const list = vi.spyOn(AgentAPI, 'list')
    const models = vi.spyOn(AgentAPI, 'models')
    const router = createRouter({history:createMemoryHistory(), routes:[
      {path:'/shares/agent/:token', name:'shared-agent', component:AgentShareView},
      {path:'/agent/:conversationId?', name:'agent-chat', component:card},
    ]})
    await router.push('/shares/agent/share-token')
    const wrapper = mount(RouterView, {global:{...globals, plugins:[createPinia(), router, i18n]}})
    mounted.push(wrapper)
    await flushPromises()
    expect(wrapper.get('.shared-view h2').text()).toBe(page().title)
    expect(wrapper.find('.agent-composer, .agent-history').exists()).toBe(false)
    expect(list).not.toHaveBeenCalled()
    expect(models).not.toHaveBeenCalled()
    expect(join).not.toHaveBeenCalled()
    await action(wrapper, '加入我的 Agent 记录').trigger('click')
    await flushPromises()
    expect(join).toHaveBeenCalledExactlyOnceWith('share-token')
    expect(router.currentRoute.value.path).toBe('/agent/mine')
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
