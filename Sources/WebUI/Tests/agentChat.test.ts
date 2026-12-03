// @vitest-environment jsdom
import {afterEach, describe, expect, it, vi} from 'vitest'
import {flushPromises, mount} from '@vue/test-utils'
import {createPinia} from 'pinia'
import {createMemoryHistory, createRouter, RouterView} from 'vue-router'
import {defineComponent, h} from 'vue'
import {AgentAPI} from '../src/apis/AgentAPI'
import {ApiError} from '../src/apis/APIBase'
import {useAuthStore} from '../src/stores/auth'
import {i18n} from '../src/plugins/i18n'
import AgentView from '../src/views/AgentView.vue'
import AgentTurnView from '../src/components/agent/AgentTurn.vue'
import AgentComposer from '../src/components/agent/AgentComposer.vue'
import AgentMarkdown from '../src/components/agent/AgentMarkdown.vue'
import type {AgentConversation, AgentConversationSnapshot, AgentTurn, AgentUserInput} from '../src/models/agentChat'

function chat(id: string): AgentConversation
{
  return {id, title:id, createdAtUtc:'2026-12-01', updatedAtUtc:'2026-12-02'}
}
function turn(state: string): AgentTurn
{
  return {id:'t1', question:'@同名用户 的统计', draft:'这是结果', state, activities:[], guidance:[],
    mentions:[{kind:'user', id:'9007199254740998', start:0, length:5}], createdAtUtc:'2026-12-01', updatedAtUtc:'2026-12-02'}
}
function waitingTurn(source: AgentTurn, input: AgentUserInput): AgentTurn
{
  return {...source, state:'AwaitingUserInput', activities:[{
    id:'ask1', name:'request_user_input', state:'AwaitingUserInput', userInput:input,
  }]}
}
const button = defineComponent({props:{type:String, icon:String, disabled:Boolean, prependIcon:String}, setup:(props,{slots}) =>
  () => h('button',{type:props.type ?? 'button', disabled:props.disabled},slots.default?.())})
const alert = defineComponent({setup:(_,{slots}) => () => h('div',{role:'alert'},[slots.default?.(), slots.append?.()])})
const composer = defineComponent({
  props: {modelValue:String, label:String, sendLabel:String, canCancel:Boolean},
  emits:['update:modelValue','update:mentions','submit','cancel'],
  setup:(props,{emit}) => () => h('form',{onSubmit:(event: Event) => {event.preventDefault(); emit('submit')}},[
    h('textarea',{value:props.modelValue,'aria-label':props.label,onInput:(e: Event) => emit('update:modelValue',(e.target as HTMLTextAreaElement).value)}),
    h('button',{type:'submit','aria-label':props.sendLabel}),
    props.canCancel && h('button',{type:'button',onClick:() => emit('cancel')},'stop'),
  ]),
})
const mounted: (() => void)[] = []
function deferred<T>()
{
  let resolve!: (value: T) => void
  let reject!: (reason: Error) => void
  const promise = new Promise<T>((accept, fail) => { resolve = accept; reject = fail })
  return {resolve,reject,promise}
}
function mockEditorGeometry(): void
{
  const createRange = document.createRange.bind(document)
  vi.spyOn(document, 'createRange').mockImplementation(() => Object.assign(createRange(), {
    getClientRects:() => [], getBoundingClientRect:() => new DOMRect(),
  }))
}
async function setup(phase = 'Completed', initial = '/agent/a', pendingHistory?: Promise<{items: AgentConversation[]}>)
{
  const threads = [chat('a'), chat('b')]
  vi.spyOn(AgentAPI, 'models').mockResolvedValue({defaultModel:'model-a',models:['model-a','model-b']})
  const state = turn(phase)
  const events: ((page: AgentConversationSnapshot) => void)[] = []
  const read = vi.spyOn(AgentAPI,'read').mockImplementation(async id => ({conversation:chat(id), turns:id === 'a' ? [state] : [], artifacts:[]}))
  vi.spyOn(AgentAPI,'list').mockReturnValue(pendingHistory ?? Promise.resolve({items:threads}))
  vi.spyOn(AgentAPI,'watch').mockImplementation((_,signal,apply) => new Promise(resolve =>
  {
    events.push(apply)
    signal.addEventListener('abort',() => resolve(),{once:true})
  }))
  const router = createRouter({history:createMemoryHistory(), routes:[{path:'/agent/:conversationId?', name:'agent-chat', component:AgentView}]})
  await router.push(initial)
  const pinia = createPinia()
  const auth = useAuthStore(pinia)
  auth.user = {id:'owner',email:'owner@test',displayName:'User',role:'User',status:'Active',permissions:['agent.use']}
  const wrapper = mount(RouterView,{global:{plugins:[router,pinia,i18n],stubs:{VBtn:button,VIcon:true,VDialog:true,VAlert:alert,ConfirmDialog:true,AgentComposer:composer}}})
  mounted.push(() => wrapper.unmount())
  await flushPromises()
  return {wrapper,state,events,router,auth,read}
}
afterEach(() => { mounted.splice(0).forEach(cleanup => cleanup()); vi.restoreAllMocks(); vi.unstubAllGlobals(); vi.useRealTimers() })

describe('独立 Agent 对话工作台',() =>
{
  it('删除当前对话期间保留内容，忽略旧订阅的 404 和迟到的历史页', async () =>
  {
    const history = deferred<{items: AgentConversation[]}>()
    const deletion = deferred<void>()
    const stream = deferred<void>()
    vi.spyOn(AgentAPI,'delete').mockReturnValue(deletion.promise)
    const {wrapper,router} = await setup('Completed','/agent',history.promise)
    const watch = vi.mocked(AgentAPI.watch).mockReturnValueOnce(stream.promise)
    await router.push('/agent/a')
    await flushPromises()
    const dialog = wrapper.getComponent({name:'ConfirmDialog'})
    await wrapper.get('[aria-label="删除对话 · a"]').trigger('click')
    const signal = watch.mock.calls[0]![1]
    expect(signal.aborted).toBe(false)
    dialog.vm.$emit('confirm')
    stream.reject(new ApiError(404,'旧对话已删除'))
    await flushPromises()
    expect(wrapper.get('.agent-top h1').text()).toBe('a')
    expect(wrapper.find('.agent-main [role=alert]').exists()).toBe(false)
    expect(signal.aborted).toBe(true)
    deletion.resolve()
    await flushPromises()
    history.resolve({items:[chat('a'),chat('b')]})
    await flushPromises()
    expect(router.currentRoute.value.path).toBe('/agent')
    expect(wrapper.findAll('.agent-history-row a').map(link => link.text())).toEqual(['b'])
  })

  it('删除失败时错误留在确认框，取消可恢复详情读取，再次删除可以成功', async () =>
  {
    const pending = deferred<AgentConversationSnapshot>()
    const deletion = vi.spyOn(AgentAPI,'delete').mockRejectedValueOnce(new Error('删除失败')).mockResolvedValue(undefined)
    const {wrapper,router,read} = await setup('Completed','/agent')
    read.mockReturnValueOnce(pending.promise)
    await router.push('/agent/a')
    const dialog = wrapper.getComponent({name:'ConfirmDialog'})
    await wrapper.get('[aria-label="删除对话 · a"]').trigger('click')
    dialog.vm.$emit('confirm')
    pending.reject(new ApiError(404,'旧详情读取失败'))
    await flushPromises()
    expect(dialog.props('error')).toBe('删除失败')
    expect(wrapper.find('.agent-main [role=alert]').exists()).toBe(false)
    expect(read.mock.calls[0]![2]?.aborted).toBe(true)
    dialog.vm.$emit('update:modelValue', false)
    await flushPromises()
    expect(wrapper.get('.agent-top h1').text()).toBe('a')
    expect(read).toHaveBeenCalledTimes(2)
    await wrapper.get('[aria-label="删除对话 · a"]').trigger('click')
    expect(dialog.props('error')).toBe('')
    dialog.vm.$emit('confirm')
    await flushPromises()
    expect(deletion.mock.calls).toEqual([['a'],['a']])
    expect(router.currentRoute.value.path).toBe('/agent')
  })

  it('删除侧栏的其他对话时继续接收当前对话的更新', async () =>
  {
    const deletion = deferred<void>()
    vi.spyOn(AgentAPI,'delete').mockReturnValue(deletion.promise)
    const {wrapper,router,events,state} = await setup()
    await wrapper.get('[aria-label="删除对话 · b"]').trigger('click')
    wrapper.getComponent({name:'ConfirmDialog'}).vm.$emit('confirm')
    events[0]!({conversation:chat('a'),turns:[{...state,draft:'删除期间的新回复'}],artifacts:[]})
    await flushPromises()
    expect(wrapper.text()).toContain('删除期间的新回复')
    deletion.resolve()
    await flushPromises()
    expect(router.currentRoute.value.path).toBe('/agent/a')
    expect(wrapper.findAll('.agent-history-row a').map(link => link.text())).toEqual(['a'])
    expect(AgentAPI.watch).toHaveBeenCalledOnce()
  })

  it.each(['详情', '旧链接'])('%s加载失败后展示原错误，并能从提示中重试', async source =>
  {
    const {wrapper,router,read} = await setup('Completed','/agent')
    const legacy = vi.spyOn(AgentAPI,'legacy').mockResolvedValue({conversationId:'a',turnId:'t1'})
    const failing = source === '详情' ? read : legacy
    const message = source + '暂时无法访问'
    failing.mockRejectedValueOnce(new ApiError(404,message))
    await router.push(source === '详情' ? '/agent/a' : '/agent?legacy=old')
    await flushPromises()
    const notice = wrapper.get('.agent-main [role=alert]')
    expect(notice.text()).toContain(message)
    const retry = notice.get('button')
    expect(retry.text()).toBe('重试')
    await retry.trigger('click')
    await flushPromises()
    expect(failing).toHaveBeenCalledTimes(2)
    expect(wrapper.find('.agent-main [role=alert]').exists()).toBe(false)
    expect(wrapper.get('.agent-top h1').text()).toBe('a')
  })

  it('把录播时间和具体弹幕呈现为可打开的站内链接', () => {
    const timestamp = '/sessions/%E4%B8%AD%20a?at=0'
    const message = '/sessions/id?at=999&event=2000000000001&revision=2'
    const view = mount(AgentMarkdown, {props:{text:
      '[时间](' + timestamp + ') [弹幕](' + message + ') [空](/sessions/id?at=-1) [其他](/settings) [路径](/sessions/%2e%2e?at=0)'}})
    expect(view.findAll('a').map(a => a.attributes('href'))).toEqual([timestamp, message])
    view.unmount()
  })

  it('已选 @ 对象随编辑分支提交，源对话保留，切换时拒绝迟到的 SSE 快照',async () =>
  {
    const branch = vi.spyOn(AgentAPI,'branch').mockResolvedValue(chat('fork'))
    const {wrapper,state,events,router} = await setup()
    await wrapper.get('button[aria-label="编辑并重新发送"]').trigger('click')
    expect(wrapper.get<HTMLTextAreaElement>('textarea').element.value).toBe(state.question)
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(branch).toHaveBeenCalledWith('a','t1','edit',expect.any(String),state.question,state.mentions,undefined)
    expect(router.currentRoute.value.path).toBe('/agent/fork')
    events[0]!({conversation:chat('a'),turns:[{...state,draft:'迟到的快照'}],artifacts:[]})
    await flushPromises()
    expect(wrapper.text()).not.toContain('迟到的快照')
  })

  it('运行时发送引导并明确确认一次写入',async () =>
  {
    const steer = vi.spyOn(AgentAPI,'control').mockResolvedValue(undefined)
    const approve = vi.spyOn(AgentAPI,'approve').mockResolvedValue(undefined)
    const {wrapper,events,state} = await setup('Running')
    await wrapper.get('textarea').setValue('只统计上午')
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(steer).toHaveBeenCalledWith('a','t1','steer','只统计上午',[])
    events.at(-1)!({conversation:chat('a'),turns:[{...state,state:'AwaitingApproval',activities:[
      {id:'tool1',name:'write_file',arguments:'{"path":"report.csv"}',state:'AwaitingApproval'}
    ]}],artifacts:[]})
    await flushPromises()
    expect(wrapper.text()).toContain('report.csv')
    const allowed = wrapper.findAll('button').find(node => node.text() === '允许本次操作')!
    await allowed.trigger('click')
    await flushPromises()
    expect(approve).toHaveBeenCalledWith('a','t1','tool1',true)
  })

  it('提问替换底部输入框，选项立即且只提交一次，同轮恢复后保留原草稿', async () =>
  {
    const result = deferred<AgentTurn>()
    const answer = vi.spyOn(AgentAPI,'answerUserInput').mockReturnValue(result.promise)
    const control = vi.spyOn(AgentAPI,'control')
    const {wrapper,events,state} = await setup('Running')
    await wrapper.get('textarea').setValue('原来的补充指引')
    const userInput = {question:'要统计哪些观众？',options:[{label:'全部观众'},{label:'互动观众',description:'发过弹幕的观众',recommended:true}]}
    const waiting = waitingTurn(state,userInput)
    const snapshot = (turn: AgentTurn) => ({conversation:chat('a'),turns:[turn],artifacts:[]})
    events.at(-1)!(snapshot(waiting))
    await flushPromises()
    const options = wrapper.findAll('.input-option')
    expect(options.map(choice => choice.get('strong').text())).toEqual(['全部观众','互动观众'])
    expect(options[0]!.find('.option-recommended').exists()).toBe(false)
    expect(options[1]!.get('.option-recommended').text()).toBe('推荐')
    expect(options[1]!.get('.option-description').text()).toBe('发过弹幕的观众')
    expect(wrapper.findComponent(composer).exists()).toBe(false)
    expect(wrapper.find('button[aria-label="从此处分支"]').exists()).toBe(false)
    await options[1]!.trigger('click')
    await options[0]!.trigger('click')
    expect(answer.mock.calls).toEqual([['a','t1','ask1',{kind:'option',optionIndex:1}]])
    expect(control).not.toHaveBeenCalled()
    result.resolve({...waiting,state:'Queued',updatedAtUtc:'2026-12-03',activities:[{
      ...waiting.activities[0]!,state:'Completed',userInput:{...userInput,answer:{kind:'option',optionIndex:1,text:'互动观众'}},
    }]})
    await flushPromises()
    events.at(-1)!(snapshot(waiting))
    await flushPromises()
    expect(wrapper.find('.input-panel').exists()).toBe(false)
    expect(wrapper.get('.agent-input-transcript').text()).toContain('互动观众')
    expect(wrapper.get<HTMLTextAreaElement>('textarea').element.value).toBe('原来的补充指引')
  })

  it('自由回答可收起再编辑，输入法确认回车不会发送，失败后能重试原答案', async () =>
  {
    const answer = vi.spyOn(AgentAPI,'answerUserInput').mockRejectedValueOnce(new Error('连接中断')).mockResolvedValue(turn('Running'))
    const {wrapper,events,state} = await setup('Running')
    const waiting = waitingTurn(state,{question:'要统计的日期是哪天？'})
    events.at(-1)!({conversation:chat('a'),turns:[waiting],artifacts:[]})
    await flushPromises()
    const field = wrapper.get<HTMLTextAreaElement>('.input-footer textarea')
    await field.setValue('明天')
    await wrapper.get('[aria-label="收起问题"]').trigger('click')
    expect(wrapper.get<HTMLElement>('.input-panel').element.hidden).toBe(true)
    expect(answer).not.toHaveBeenCalled()
    await wrapper.get('.input-reopen').trigger('click')
    expect(field.element.value).toBe('明天')
    expect(wrapper.get<HTMLElement>('.input-panel').element.hidden).toBe(false)
    function dispatch(event: Event, time: number): void
    {
      Object.defineProperty(event,'timeStamp',{value:time})
      field.element.dispatchEvent(event)
    }
    const enter = () => new KeyboardEvent('keydown',{key:'Enter',bubbles:true,cancelable:true})
    dispatch(new CompositionEvent('compositionstart',{bubbles:true}),1000)
    dispatch(enter(),1100)
    dispatch(new CompositionEvent('compositionend',{bubbles:true}),1210)
    dispatch(enter(),1205)
    expect(answer).not.toHaveBeenCalled()
    dispatch(enter(),1420)
    await flushPromises()
    expect(wrapper.get('[role=alert]').text()).toBe('连接中断')
    expect(field.element.value).toBe('明天')
    await wrapper.get('.input-footer').trigger('submit')
    await flushPromises()
    expect(answer.mock.calls).toEqual(Array(2).fill(['a','t1','ask1',{kind:'text',text:'明天'}]))
    expect(wrapper.findComponent(composer).exists()).toBe(true)
  })

  it('跳过返回跳过结果，多端已答冲突时刷新为同轮的最终回答', async () =>
  {
    const answer = vi.spyOn(AgentAPI,'answerUserInput').mockRejectedValue(new ApiError(409,'回答已提交'))
    const {wrapper,events,state,read} = await setup('Running')
    const input = {question:'使用哪个区间？',options:[{label:'最近一周',recommended:true}]}
    const waiting = waitingTurn(state,input)
    events.at(-1)!({conversation:chat('a'),turns:[waiting],artifacts:[]})
    await flushPromises()
    read.mockResolvedValue({conversation:chat('a'),turns:[{...waiting,state:'Queued',activities:[{
      ...waiting.activities[0]!,state:'Completed',userInput:{...input,answer:{kind:'text',text:'最近一个月'}},
    }]}],artifacts:[]})
    await wrapper.findAll('.input-footer button').find(button => button.text() === '跳过')!.trigger('click')
    await flushPromises()
    expect(answer.mock.calls).toEqual([['a','t1','ask1',{kind:'skip'}]])
    expect(wrapper.get('.agent-input-transcript').text()).toContain('最近一个月')
    expect(wrapper.find('.input-panel,[role=alert]').exists()).toBe(false)
  })

  it('实时更新返回 404 时保留运行中的对话，读取最新内容后恢复订阅', async () =>
  {
    const {wrapper,router,read,state} = await setup('Running','/agent')
    const stream = deferred<void>()
    const watch = vi.mocked(AgentAPI.watch).mockReturnValueOnce(stream.promise)
    await router.push('/agent/a')
    await flushPromises()
    vi.useFakeTimers()
    const confirmation = deferred<AgentConversationSnapshot>()
    read.mockReturnValueOnce(confirmation.promise)
    stream.reject(new ApiError(404,'订阅暂不可用'))
    await flushPromises()
    expect(read).toHaveBeenCalledTimes(2)
    expect(wrapper.get('.agent-top h1').text()).toBe('a')
    expect(wrapper.find('.agent-load-error').exists()).toBe(false)
    confirmation.resolve({conversation:chat('a'),turns:[{...state,draft:'断线期间生成的内容'}],artifacts:[]})
    await flushPromises()
    expect(wrapper.text()).toContain('断线期间生成的内容')
    expect(watch).toHaveBeenCalledTimes(1)
    await vi.advanceTimersByTimeAsync(600)
    expect(watch).toHaveBeenCalledTimes(2)
    expect(router.currentRoute.value.path).toBe('/agent/a')
  })

  it.each([403,404])('详情确认 %i 后停止重连，显示详情接口的错误', async status =>
  {
    const {wrapper,router,read} = await setup('Running','/agent')
    const stream = deferred<void>()
    const watch = vi.mocked(AgentAPI.watch).mockReturnValueOnce(stream.promise)
    await router.push('/agent/a')
    await flushPromises()
    vi.useFakeTimers()
    read.mockRejectedValueOnce(new ApiError(status,'对话已无法访问'))
    stream.reject(new ApiError(404,'订阅暂不可用'))
    await flushPromises()
    expect(wrapper.get('.agent-load-error').text()).toContain('对话已无法访问')
    await vi.advanceTimersByTimeAsync(600)
    expect(watch).toHaveBeenCalledTimes(1)
  })

  it('首次订阅及重连都追踪仍在执行的提问回合，结束后移除追踪', async () =>
  {
    const {state,read,router} = await setup('Running')
    const watch = vi.mocked(AgentAPI.watch)
    expect(watch.mock.lastCall?.[3]).toBeUndefined()
    const waiting = waitingTurn(state,{question:'需要哪些记录？'})
    const snapshot = (turn: AgentTurn) => ({conversation:chat('b'),turns:[turn],artifacts:[]})
    read.mockResolvedValue(snapshot(waiting))
    const first = deferred<void>(), second = deferred<void>()
    watch.mockReturnValueOnce(first.promise).mockReturnValueOnce(second.promise)
    await router.push('/agent/b')
    await flushPromises()
    expect(watch.mock.lastCall?.[3]).toBe(waiting.id)
    vi.useFakeTimers()
    const answered = {...waiting,state:'Queued',activities:[{...waiting.activities[0]!,state:'Completed',
      userInput:{question:'需要哪些记录？',answer:{kind:'skip' as const}}}]}
    watch.mock.lastCall![2](snapshot(answered))
    first.resolve()
    await flushPromises()
    await vi.advanceTimersByTimeAsync(600)
    expect(watch.mock.lastCall?.[3]).toBe(waiting.id)
    watch.mock.lastCall![2](snapshot({...answered,state:'Completed'}))
    second.resolve()
    await flushPromises()
    await vi.advanceTimersByTimeAsync(1200)
    expect(watch.mock.lastCall?.[3]).toBeUndefined()
  })

  it('收起待回答卡片仍能停止当前回合', async () =>
  {
    const answer = vi.spyOn(AgentAPI,'answerUserInput')
    const control = vi.spyOn(AgentAPI,'control').mockResolvedValue(undefined)
    const {wrapper,events,state} = await setup('Running')
    events.at(-1)!({conversation:chat('a'),turns:[waitingTurn(state,{question:'需要哪些记录？'})],artifacts:[]})
    await flushPromises()
    await wrapper.get('[aria-label="收起问题"]').trigger('click')
    await wrapper.findAll('.input-collapsed button').find(button => button.text() === '停止')!.trigger('click')
    await flushPromises()
    expect(control).toHaveBeenCalledWith('a','t1','stop')
    expect(answer).not.toHaveBeenCalled()
  })

  it('新对话提交失败保存草稿和请求标识，再次提交沿用同一会话',async () =>
  {
    const create = vi.spyOn(AgentAPI,'create').mockResolvedValue(chat('new'))
    const send = vi.spyOn(AgentAPI,'send').mockRejectedValueOnce(new Error('服务离线')).mockResolvedValue(turn('Queued'))
    const {wrapper,router} = await setup('Completed','/agent')
    await wrapper.get('textarea').setValue('分析这场直播')
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(router.currentRoute.value.path).toBe('/agent/new')
    expect(wrapper.get<HTMLTextAreaElement>('textarea').element.value).toBe('分析这场直播')
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(create).toHaveBeenCalledTimes(1)
    expect(send).toHaveBeenCalledTimes(2)
    expect(send.mock.calls[0]).toEqual(send.mock.calls[1])
  })

  it('首句从发送到首个快照持续可见，保留编辑器、提及和历史位置', async () =>
  {
    const created = deferred<AgentConversation>()
    const sent = deferred<AgentTurn>()
    const history = deferred<{items: AgentConversation[]}>()
    const create = vi.spyOn(AgentAPI,'create').mockReturnValue(created.promise)
    const send = vi.spyOn(AgentAPI,'send').mockReturnValue(sent.promise)
    const {wrapper,router,events,read} = await setup('Completed','/agent',history.promise)
    const input = wrapper.get('textarea').element
    const queued = turn('Queued')
    await wrapper.get('textarea').setValue(queued.question)
    wrapper.findComponent(composer).vm.$emit('update:mentions',queued.mentions)
    const replace = vi.spyOn(router,'replace')
    await wrapper.get('form').trigger('submit')
    await wrapper.get('form').trigger('submit')
    const check = () => {
      expect(wrapper.get('.agent-question').text()).toBe(queued.question)
      expect(wrapper.get('.agent-mention-badge').attributes('title')).toBe(queued.mentions![0]!.id)
      expect(wrapper.find('.agent-welcome, .agent-fill, .agent-main [role=alert]').exists()).toBe(false)
      expect(wrapper.get('textarea').element).toBe(input)
    }
    check()
    created.resolve(chat('new'))
    await flushPromises()
    check()
    expect(replace).toHaveBeenCalledTimes(1)
    expect(create).toHaveBeenCalledTimes(1)
    expect(send).toHaveBeenCalledTimes(1)
    expect(read).not.toHaveBeenCalled()
    history.resolve({items:[chat('a')]})
    await flushPromises()
    expect(wrapper.get('.agent-history-row.is-selected a').text()).toBe('new')
    sent.resolve(queued)
    await flushPromises()
    check()
    expect(wrapper.get('[data-turn-id]').attributes('data-turn-id')).toBe(queued.id)
    events[0]!({conversation:chat('new'),turns:[],artifacts:[]})
    await flushPromises()
    check()
    expect(wrapper.findAll('.agent-question')).toHaveLength(1)
  })

  it('创建响应丢失后保留首句草稿和建会话标识', async () =>
  {
    const create = vi.spyOn(AgentAPI,'create').mockRejectedValueOnce(new Error('连接中断')).mockResolvedValue(chat('new'))
    const send = vi.spyOn(AgentAPI,'send').mockResolvedValue(turn('Queued'))
    const {wrapper,router} = await setup('Completed','/agent')
    await wrapper.get('textarea').setValue('首句')
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(router.currentRoute.value.path).toBe('/agent')
    expect(wrapper.get<HTMLTextAreaElement>('textarea').element.value).toBe('首句')
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(create.mock.calls[0]![1]).toEqual(expect.any(String))
    expect(create.mock.calls[1]).toEqual(create.mock.calls[0])
    expect(send).toHaveBeenCalledOnce()
  })

  it.each(['create','send','account'])('首句 %s 阶段切走后迟到响应不能取代当前页面', async phase =>
  {
    const created = deferred<AgentConversation>()
    const sent = deferred<AgentTurn>()
    vi.spyOn(AgentAPI,'create').mockReturnValue(created.promise)
    vi.spyOn(AgentAPI,'send').mockReturnValue(sent.promise)
    const {wrapper,router,auth} = await setup('Completed','/agent')
    await wrapper.get('textarea').setValue('正在新建')
    await wrapper.get('form').trigger('submit')
    if (phase === 'send') { created.resolve(chat('new')); await flushPromises() }
    if (phase === 'account') { auth.user = {...auth.user!,id:'other'} }
    else { await router.push('/agent/a') }
    created.resolve(chat('new'))
    sent.resolve(turn('Queued'))
    await flushPromises()
    expect(router.currentRoute.value.path).toBe(phase === 'account' ? '/agent' : '/agent/a')
    expect(wrapper.text()).not.toContain('正在新建')
    if (phase === 'account') { expect(AgentAPI.send).not.toHaveBeenCalled() }
    else { expect(AgentAPI.send).toHaveBeenCalledOnce() }
  })

  it('按 Markdown 节点呈现输出，仅已发布文件可打开工作台预览',async () =>
  {
    const file = {id:'f',name:'图表.png',turnId:'t',size:16,contentType:'image/png'}
    const view = mount(AgentMarkdown,{props:{text:'## 报告\n\n**摘要** [图](sandbox:/图表.png)\n\n<img src=x onerror=alert(1)>',files:[file]}})
    expect(view.get('h3').text()).toBe('报告')
    expect(view.get('strong').text()).toBe('摘要')
    expect(view.find('img').exists()).toBe(false)
    await view.get('button').trigger('click')
    expect(view.emitted('file')).toEqual([[file]])
    view.unmount()
  })
  it.each([undefined,'turn /42'])('SSE 保留跨 UTF-8 分片的快照，忽略保活事件并按需传递关注回合 %s', async watchTurnId =>
  {
    const snapshots = [{conversation:chat('a'), turns:[turn('Running')], artifacts:[]}]
    const wire = new TextEncoder().encode(': ping\r\n\r\nevent: snapshot\r\ndata: ' + JSON.stringify(snapshots[0]) + '\r\n\r\n')
    const bytes = new ReadableStream({ start(controller) {
      for (let i = 0; i < wire.length; i += 2) { controller.enqueue(wire.slice(i, i + 2)) }
      controller.close()
    } })
    const fetcher = vi.fn().mockResolvedValue(new Response(bytes))
    vi.stubGlobal('fetch', fetcher)
    const received: AgentConversationSnapshot[] = []
    await AgentAPI.watch('a', new AbortController().signal, value => received.push(value), watchTurnId)
    expect(received).toEqual(snapshots)
    const url = new URL(fetcher.mock.calls[0]![0])
    expect(url.pathname).toBe('/api/agent/conversations/a/events')
    expect(url.searchParams.get('watchTurnId')).toBe(watchTurnId ?? null)
  })

  it('迁移回合沿用存档的主播名称和状态，继续后展示新输出并可展开原文', async () =>
  {
    const saved = {id:'t1', question:'比较 [[room:1]]', draft:'旧正文', state:'Running', replies:[], evidence:[], activities:[],
      roomAliases:[{alias:'[[room:1]]', roomId:'29'}], displayNames:{'[[room:1]]':'海边电台'}}
    const initial = {...turn('Interrupted'), legacyJson:JSON.stringify(saved), resumeCount:0}
    const wrapper = mount(AgentTurnView, {props:{turn:initial,conversationId:'a',files:[],active:false,busy:false,canContinue:true},
      global:{plugins:[i18n], stubs:{VBtn:button}}})
    mounted.push(() => wrapper.unmount())
    expect(wrapper.text()).toContain('比较 海边电台')
    expect(wrapper.text()).toContain('已中断')
    expect(wrapper.find('.agent-shimmer').exists()).toBe(false)
    await wrapper.setProps({turn:{...initial,state:'Running',draft:'新正文',resumeCount:1},active:true})
    expect(wrapper.get('.agent-shimmer').text()).toBe('思考中')
    expect(wrapper.text()).toContain('新正文')
    expect(wrapper.get('details').text()).toContain('旧正文')
    expect(wrapper.get('details').element.open).toBe(false)
  })

  it('按 UTF-16 偏移在回答之间插入工具和引导，并显示真实压缩事件', async () =>
  {
    const state = {...turn('Completed'), draft:'🌙先整理。再总结。', compactionCount:1, model:'model-b',
      activities:[{id:'tool',name:'read_statistics',draftOffset:6,state:'Completed',arguments:'{}'}],
      guidance:['只看晚场'],guidanceOffsets:[6],guidanceActivityCounts:[1]}
    const wrapper = mount(AgentTurnView, {props:{turn:state,conversationId:'a',files:[],active:false,busy:false,canContinue:false},
      global:{plugins:[i18n],stubs:{VBtn:button,VIcon:true}}})
    mounted.push(() => wrapper.unmount())
    const ordered = wrapper.findAll('.agent-prose, .tool-call summary, .agent-question').map(entry => entry.text())
    expect(ordered).toEqual([state.question,'🌙先整理。','汇总直播数据','补充指引只看晚场','再总结。'])
    expect(wrapper.get('.tool-call details').element.hasAttribute('open')).toBe(false)
    expect(wrapper.text()).toContain('上下文已自动压缩')
    expect(wrapper.text()).toContain('model-b')
  })

  it('旧消息按类型恢复观众和主播的头像，图片失效时仍能区分同名徽章',async () =>
  {
    const state: AgentTurn = {...turn('Completed'),question:'@月 @月 @月',mentions:[
      {kind:'room',id:'29',start:0,length:2},{kind:'user',id:'29',start:3,length:2},
      {kind:'session',id:'recording-a',start:6,length:2},
    ]}
    const view = mount(AgentTurnView,{props:{turn:state,conversationId:'a',files:[],active:false,busy:false,canContinue:false},
      global:{plugins:[i18n],stubs:{VBtn:button,VIcon:true}}})
    mounted.push(() => view.unmount())
    const [room,user,session] = view.findAll('.agent-mention-badge')
    expect(room!.get('img').attributes('src')).toContain('/api/rooms/29/avatar')
    expect(user!.get('img').attributes('src')).toContain('/api/audience/29/avatar')
    expect(session!.find('img').exists()).toBe(false)
    expect(session!.text()).toBe('@月')
    await room!.get('img').trigger('error')
    expect(room!.find('img').exists()).toBe(false)
    expect(room!.get('.avatar-initial').text()).toBe('月')
    expect(user!.find('img').exists()).toBe(true)
  })

  it('空 @ 先选分类，观众候选与已选徽章使用同一 UID 的头像，退格和撤销以整个提及为单位', async () =>
  {
    mockEditorGeometry()
    const uid = '9007199254740998'
    const search = vi.spyOn(AgentAPI, 'mentions').mockResolvedValue({items:[{kind:'user',id:uid,name:'月光'}]})
    const wrapper = mount(AgentComposer, {attachTo:document.body, props:{modelValue:'',mentions:[],label:'消息',sendLabel:'发送',canCompose:true,canCancel:false},
      global:{plugins:[i18n],stubs:{VIcon:true}}})
    mounted.push(() => wrapper.unmount())
    const field = wrapper.get('[role=textbox]')
    await wrapper.get('.agent-mention-trigger').trigger('click')
    expect(search).not.toHaveBeenCalled()
    expect(wrapper.findAll('[role=option]').map(option => option.text())).toEqual(['录像','用户','主播','运营报表'])
    await field.trigger('keydown',{key:'ArrowDown',keyCode:40})
    await field.trigger('keydown',{key:'Enter',keyCode:13})
    await flushPromises()
    expect(search).toHaveBeenCalledWith('', expect.any(AbortSignal), 'user')
    expect(field.element.textContent).toBe('@')
    expect(document.activeElement).toBe(field.element)
    expect(wrapper.get('[role=option] img').attributes('src')).toContain('/api/audience/' + uid + '/avatar')
    await field.trigger('keydown',{key:'Enter',keyCode:13})
    expect(wrapper.get('.agent-mention-badge img').attributes('src')).toContain('/api/audience/' + uid + '/avatar')
    expect(wrapper.emitted('update:mentions')?.at(-1)).toEqual([[{kind:'user',id:uid,start:0,length:3}]])
    expect(wrapper.emitted('update:modelValue')?.at(-1)).toEqual(['@月光'])
    await field.trigger('keydown',{key:'Backspace',keyCode:8})
    expect(field.element.textContent).toBe('')
    expect(wrapper.find('.agent-mention-badge').exists()).toBe(false)
    await field.trigger('keydown',{key:'z',ctrlKey:true,keyCode:90})
    expect(wrapper.get('.agent-mention-badge').text()).toBe('@月光')
    expect(wrapper.emitted('submit')).toBeUndefined()
  })

  it('同名报表保留所选 ID，在编辑区作为一个徽标删除和撤销', async () =>
  {
    mockEditorGeometry()
    const name = '周报 · 2026-11-01 – 2026-11-07'
    const second = 'edba0dba7ccc449b8dfa4885cfd532ee'
    vi.spyOn(AgentAPI, 'mentions').mockResolvedValue({items: [
      {kind:'report', id:'d78ef28329f345c38a9f4f2f17db2a57', name, createdAtUtc:'2026-11-08T10:30:00Z'},
      {kind:'report', id:second, name, createdAtUtc:'2026-11-08T12:00:00Z'},
    ]})
    const wrapper = mount(AgentComposer, {attachTo:document.body, props:{modelValue:'',mentions:[],label:'消息',sendLabel:'发送',canCompose:true,canCancel:false},
      global:{plugins:[i18n],stubs:{VIcon:true}}})
    mounted.push(() => wrapper.unmount())
    await wrapper.get('.agent-mention-trigger').trigger('click')
    await wrapper.findAll('[role=option]').find(option => option.text() === '运营报表')!.trigger('click')
    await flushPromises()
    expect(AgentAPI.mentions).toHaveBeenCalledWith('', expect.any(AbortSignal), 'report')
    const choices = wrapper.findAll('[role=option]')
    expect(choices[0]!.text()).not.toEqual(choices[1]!.text())
    await choices[1]!.trigger('click')
    expect(wrapper.emitted('update:mentions')!.at(-1)![0]).toEqual([{kind:'report', id:second, start:0, length:name.length + 1}])
    const badge = wrapper.get('.agent-mention-badge[data-kind=report]')
    expect(badge.text()).toBe('@' + name)
    expect(badge.find('img').exists()).toBe(false)
    const field = wrapper.get('[role=textbox]')
    await field.trigger('keydown',{key:'Backspace',keyCode:8})
    expect(wrapper.find('.agent-mention-badge').exists()).toBe(false)
    await field.trigger('keydown',{key:'z',ctrlKey:true,keyCode:90})
    expect(wrapper.get('.agent-mention-badge').attributes('title')).toBe(second)
  })

  it('仅有投稿评论明细权限时可以提及评论作者，撤权后关闭入口', async () =>
  {
    mockEditorGeometry()
    const author = {kind:'user' as const,id:'9007199254740993',name:'评论作者'}
    const search = vi.spyOn(AgentAPI,'mentions').mockResolvedValue({items:[author]})
    const wrapper = mount(AgentComposer,{attachTo:document.body,props:{modelValue:'',mentions:[],label:'消息',sendLabel:'发送',
      canCompose:true,canCancel:false,canMentionRecordings:false,canMentionOperations:false,canMentionUsers:true},
      global:{plugins:[i18n],stubs:{VIcon:true}}})
    mounted.push(() => wrapper.unmount())
    await wrapper.get('.agent-mention-trigger').trigger('click')
    expect(wrapper.findAll('[role=option]').map(option => option.text())).toEqual(['用户'])
    await wrapper.get('[role=option]').trigger('click')
    await flushPromises()
    expect(search).toHaveBeenCalledWith('',expect.any(AbortSignal),'user')
    await wrapper.get('[role=option]').trigger('click')
    expect(wrapper.emitted('update:mentions')!.at(-1)![0]).toEqual([{kind:'user',id:author.id,start:0,length:5}])
    await wrapper.get('.agent-mention-trigger').trigger('click')
    await wrapper.setProps({canMentionUsers:false})
    expect(wrapper.find('[role=listbox]').exists()).toBe(false)
    expect(wrapper.get('.agent-mention-trigger').attributes('disabled')).toBeDefined()
  })

  it('切换分类中止旧请求，组词期间保留类别，直接输入全角 ＠关键词可搜索所有可见类别', async () =>
  {
    mockEditorGeometry()
    let finishRoom!: (value: {items: {kind:'room';id:string;name:string}[]}) => void
    const search = vi.spyOn(AgentAPI,'mentions').mockImplementation(async (query, _signal, kind) => {
      if (kind === 'room') { return new Promise(resolve => { finishRoom = resolve }) }
      if (query === '星') { return {items:[]} }
      return {items:[{kind:'session',id:'non-numeric-session',name:'月光歌回',streamerName:'小月',startedAtUtc:'2026-12-01T12:00:00Z'}]}
    })
    const wrapper = mount(AgentComposer, {attachTo:document.body, props:{modelValue:'',mentions:[],label:'消息',sendLabel:'发送',
      canCompose:true,canCancel:false,canMentionOperations:false},global:{plugins:[i18n],stubs:{VIcon:true}}})
    mounted.push(() => wrapper.unmount())
    const field = wrapper.get<HTMLElement>('[role=textbox]')
    function paste(text: string): void
    {
      const event = new Event('paste',{bubbles:true,cancelable:true})
      Object.defineProperty(event,'clipboardData',{value:{getData:() => text}})
      field.element.dispatchEvent(event)
    }
    field.element.focus()
    paste('＠')
    await flushPromises()
    expect(wrapper.findAll('[role=option]').map(option => option.text())).toEqual(['录像','主播'])
    await wrapper.findAll('[role=option]')[1]!.trigger('click')
    const roomSignal = search.mock.calls.at(-1)![1]!
    await wrapper.get('button[aria-label="返回分类"]').trigger('click')
    expect(roomSignal.aborted).toBe(true)
    await wrapper.findAll('[role=option]')[0]!.trigger('click')
    finishRoom({items:[{kind:'room',id:'29',name:'迟到的主播'}]})
    await flushPromises()
    expect(wrapper.get('[role=option]').text()).toContain('月光歌回')
    expect(wrapper.get('[role=option]').text()).toContain('小月')
    field.element.dispatchEvent(new CompositionEvent('compositionstart',{bubbles:true}))
    field.element.dispatchEvent(new CompositionEvent('compositionend',{bubbles:true,data:''}))
    await vi.waitFor(() => expect(wrapper.get('[role=option]').text()).toContain('月光歌回'))
    paste('月')
    await vi.waitFor(() => expect(search).toHaveBeenCalledWith('月',expect.any(AbortSignal),'session'))
    await field.trigger('keydown',{key:'Escape',keyCode:27})
    expect(wrapper.find('[role=listbox]').exists()).toBe(false)
    paste('＠星')
    await vi.waitFor(() => expect(search.mock.calls.at(-1)?.[0]).toBe('星'))
    expect(search.mock.calls.at(-1)?.[2]).toBeUndefined()
    expect(wrapper.get('[role=status]').text()).toBe('没有匹配的提及对象')
    await field.trigger('keydown',{key:'Enter',keyCode:13})
    expect(wrapper.emitted('submit')).toBeUndefined()
  })

  it('WebKit 在 compositionend 后派送较早的确认回车时不发送，下次回车可正常发送', async () =>
  {
    mockEditorGeometry()
    const wrapper = mount(AgentComposer,{attachTo:document.body, props:{modelValue:'月',mentions:[],label:'消息',sendLabel:'发送',canCompose:true,canCancel:false},
      global:{plugins:[i18n],stubs:{VIcon:true}}})
    mounted.push(() => wrapper.unmount())
    const field = wrapper.get<HTMLElement>('[role=textbox]').element
    field.focus()
    field.dispatchEvent(new CompositionEvent('compositionstart',{bubbles:true}))
    function dispatch(event: Event, stamp: number): void
    {
      Object.defineProperty(event, 'timeStamp', {value:stamp})
      field.dispatchEvent(event)
    }
    dispatch(new CompositionEvent('compositionend',{bubbles:true,data:'月'}), 1604)
    const enter = () => new KeyboardEvent('keydown',{key:'Enter',keyCode:13,bubbles:true,cancelable:true})
    dispatch(enter(), 1599)
    expect(wrapper.emitted('submit')).toBeUndefined()
    dispatch(enter(), 1770)
    expect(wrapper.emitted('submit')).toHaveLength(1)
  })

  it('供应商分组保留同名模型身份，切换模型时清理失效强度', async () =>
  {
    const providers = [
      {id:'a',name:'供应商一',defaultModel:'same',models:[{id:'same',reasoningEfforts:['Default','High']}]},
      {id:'b',name:'供应商二',defaultModel:'same',models:[{id:'same',reasoningEfforts:['Default','Low']}]},
    ]
    const wrapper = mount(AgentComposer,{props:{modelValue:'',mentions:[],label:'消息',sendLabel:'发送',canCompose:true,canCancel:false,
      providers,model:'same',providerId:'a',reasoningEffort:'High'},global:{plugins:[i18n],stubs:{VIcon:true}}})
    mounted.push(() => wrapper.unmount())
    await wrapper.get('.picker-trigger').trigger('click')
    await wrapper.get('.model-toggle').trigger('click')
    const groups = wrapper.findAll('[role=group]')
    expect(groups.map(group => group.attributes('aria-label'))).toEqual(['供应商一','供应商二'])
    expect(groups[0]!.get('[role=option]').attributes('aria-selected')).toBe('true')
    await groups[1]!.get('[role=option]').trigger('click')
    expect(wrapper.emitted('update:providerId')?.at(-1)).toEqual(['b'])
    expect(wrapper.emitted('update:reasoningEffort')?.at(-1)).toEqual(['Default'])
  })
  it('按模型支持档位显示强度条，单档隐藏，多档可重置并按 Esc 关闭', async () =>
  {
    const provider = {id:'p',name:'服务',defaultModel:'a',models:[{id:'a',reasoningEfforts:['Low']},{id:'b',reasoningEfforts:['Low','High']}]}
    const wrapper = mount(AgentComposer,{props:{modelValue:'',mentions:[],label:'消息',sendLabel:'发送',canCompose:true,canCancel:false,
      providers:[provider],defaultProviderId:'p',model:'a',reasoningEffort:'High'},global:{plugins:[i18n],stubs:{VIcon:true}}})
    mounted.push(() => wrapper.unmount())
    await wrapper.get('.picker-trigger').trigger('click')
    expect(wrapper.find('input[type=range]').exists()).toBe(false)
    expect(wrapper.find('.effort-head').exists()).toBe(false)
    await wrapper.setProps({model:'b'})
    expect(wrapper.get('input[type=range]').attributes('aria-valuetext')).toBe('高')
    await wrapper.get('button[aria-label="恢复默认思考强度"]').trigger('click')
    expect(wrapper.emitted('update:reasoningEffort')?.at(-1)).toEqual(['Low'])
    await wrapper.get('[role=dialog]').trigger('keydown.esc')
    expect(wrapper.find('[role=dialog]').exists()).toBe(false)
  })

})
