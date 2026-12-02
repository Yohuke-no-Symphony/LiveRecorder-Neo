// @vitest-environment jsdom
import {afterEach, describe, expect, it, vi} from 'vitest'
import {flushPromises, mount, type VueWrapper} from '@vue/test-utils'
import {i18n} from '../src/plugins/i18n'
import {AgentAPI} from '../src/apis/AgentAPI'
import type {AgentArtifact, AgentTurn, AgentSharedTurn} from '../src/models/agentChat'
import AgentTurnView from '../src/components/agent/AgentTurn.vue'
import AgentSharedView from '../src/components/agent/AgentSharedView.vue'
import {agentTimeline} from '../src/components/agent/agentTimeline'

const global = {plugins:[i18n],stubs:{
  VIcon:true, VBtn:{template:'<button><slot/></button>'}, VAlert:true, VDialog:true,
  ContentCard:{template:'<section><slot/></section>'}, ContentLoading:true, AgentHtmlPreview:true,
}}
const mounted: VueWrapper[] = []
afterEach(() => { mounted.splice(0).forEach(wrapper => wrapper.unmount()); vi.restoreAllMocks() })
const tool = (name: string, draftOffset = 0) => ({id:name,name,draftOffset,state:'Completed'})
const base: AgentTurn = {id:'t',question:'问题',draft:'',state:'Running',activities:[],guidance:[],createdAtUtc:'2026-12-01',updatedAtUtc:'2026-12-01'}
const first: AgentTurn = {...base,activities:[tool('工具甲')],guidance:['开始','补充甲','补充乙'],
  guidanceActivityCounts:[0,1,1],guidanceOffsets:[0,0,0]}
const later: AgentTurn = {...first, draft:'🌙后续',activities:[...first.activities,tool('工具乙'),tool('工具丙',2)],
  guidance:[...first.guidance,'补充丙'],guidanceOffsets:[0,0,0,2],guidanceActivityCounts:[0,1,1,2]}
function owner(turn: AgentTurn, files: AgentArtifact[] = []): VueWrapper
{
  const wrapper = mount(AgentTurnView,{global,props:{conversationId:'c',turn,files,active:true,busy:false,canContinue:false}})
  mounted.push(wrapper)
  return wrapper
}
async function sharedView(turn: AgentTurn): Promise<VueWrapper>
{
  const shared: AgentSharedTurn = {id:'snapshot',question:turn.question,model:'m',state:'Completed',draft:turn.draft,
    activities:turn.activities.map(a => ({name:a.name,state:a.state,draftOffset:a.draftOffset ?? 0,
      userInput:a.userInput && {question:a.userInput.question,answer:a.userInput.answer && {kind:a.userInput.answer.kind,text:a.userInput.answer.text}}})),
    guidance:turn.guidance,guidanceOffsets:turn.guidanceOffsets ?? [],guidanceActivityCounts:turn.guidanceActivityCounts,
    mentions:[],artifactIds:[],createdAtUtc:turn.createdAtUtc}
  vi.spyOn(AgentAPI,'sharedPage').mockResolvedValue({id:'s',title:'快照',revision:'1',canJoin:false,publishedAtUtc:'2026-12-01',turns:[shared],files:[]})
  const wrapper = mount(AgentSharedView,{props:{token:'s'},global})
  mounted.push(wrapper)
  await flushPromises()
  return wrapper
}
function visibleItems(wrapper: VueWrapper): string[]
{
  return wrapper.findAll('.agent-question, .tool-call summary, .agent-prose, .shared-question, article > .muted')
    .map(el => el.text().replace(/^补充指引/u,'').replace(/ · 已完成$/u,''))
}

describe('Agent 工具与补充指引时间线', () => {
  it('同一字符位置的多个补充以活动数锚定，SSE 追加工具与正文以及重新打开都保留先后', async () => {
    const wrapper = owner(first)
    expect(visibleItems(wrapper)).toEqual(['问题','开始','工具甲','补充甲','补充乙'])
    const firstGuidance = wrapper.findAll('.agent-question')[1]!.element
    await wrapper.setProps({turn:{...first,activities:[...first.activities,tool('工具乙')]}})
    expect(visibleItems(wrapper)).toEqual(['问题','开始','工具甲','补充甲','补充乙','工具乙'])
    expect(wrapper.findAll('.agent-question')[1]!.element).toBe(firstGuidance)
    await wrapper.setProps({turn:later})
    const expected = ['问题','开始','工具甲','补充甲','补充乙','工具乙','🌙','补充丙','工具丙','后续']
    expect(visibleItems(wrapper)).toEqual(expected)
    expect(visibleItems(owner(structuredClone(later)))).toEqual(expected)
  })

  it('只读快照按同一时间线穿插工具、正文与补充，保留完整的 UTF-16 边界', async () => {
    const wrapper = await sharedView(later)
    expect(visibleItems(wrapper)).toEqual(visibleItems(owner(later)))
  })

  it('未知活动数的旧记录依已有正文位置及以前确认的活动数定位，后续同位置工具不改变已展示顺序', () => {
    const base = {...first,draft:'甲乙',guidance:['旧指引','已知','未知'],guidanceOffsets:[0,1,1],guidanceActivityCounts:[-1,1,-1]}
    function order(turn: AgentTurn): string[]
    {
      return agentTimeline(turn).map(item => item.kind === 'activity' ? item.activity.name : item.text)
    }
    expect(order({...base,guidanceActivityCounts:undefined})).toEqual(['旧指引','工具甲','甲','已知','未知','乙'])
    expect(order({...base,activities:[...base.activities,tool('新工具',1)]})).toEqual(['旧指引','工具甲','甲','已知','未知','新工具','乙'])
  })
})

describe('Agent 过程请求折叠', () => {
  const groupSelector = 'details.agent-activity-group'

  it('手动展开单个工具后收到下一项，组和原工具明细继续展开', async () => {
    const read = {...tool('read_events'),output:'原始事件'}
    const wrapper = owner({...base,activities:[read]})
    const detail = wrapper.get<HTMLDetailsElement>('.tool-call details')
    const opened = new Promise<void>(resolve => detail.element.addEventListener('toggle', () => resolve(), {once:true}))
    await detail.get('summary').trigger('click')
    await opened
    await wrapper.setProps({turn:{...base,activities:[{...read},tool('list_files')]}})
    const group = wrapper.get<HTMLDetailsElement>(groupSelector)
    expect(group.element.open).toBe(true)
    expect(group.get('.tool-call details[open] pre').text()).toBe('原始事件')
  })

  it('单项直接显示，成组后跟随当前工具，追加与重连保留手动开合', async () => {
    const reads = [tool('read_events'), tool('get_session_metrics')]
    const script = {...tool('run_python'), state:'Running', arguments:'{"path":"analysis.py"}'}
    const wrapper = owner({...base, activities:[reads[0]!]})
    expect(wrapper.find(groupSelector).exists()).toBe(false)
    expect(wrapper.get('.tool-call summary').text()).toContain('读取直播事件')

    await wrapper.setProps({turn:{...base,activities:reads}})
    const group = () => wrapper.get<HTMLDetailsElement>(groupSelector)
    expect(group().element.open).toBe(false)
    expect(group().get('summary').text()).toContain('2 项')
    await wrapper.setProps({turn:{...base,activities:[...reads, script]}})
    expect(group().element.open).toBe(false)
    expect(group().get('summary').text()).toContain('正在运行 Python 脚本')

    await group().get('summary').trigger('click')
    await flushPromises()
    const rows = group().findAll('.tool-call summary')
    expect(rows.map(row => row.text())).toEqual(['读取直播事件','读取场次指标',expect.stringContaining('运行 Python 脚本')])
    await rows[2]!.trigger('click')
    expect(group().get('.tool-call details[open] pre').text()).toContain('analysis.py')
    const finished = {...base,state:'Completed',activities:[...reads,{...script,state:'Failed',output:'脚本出错'},tool('read_report')]}
    await wrapper.setProps({turn:structuredClone(finished),active:false})
    expect(group().element.open).toBe(true)
    const summary = group().get('summary').text()
    expect(summary).toContain('读取数据、运行脚本')
    expect(summary.match(/读取数据/gu)).toHaveLength(1)
    expect(summary).toContain('4 项')
    expect(group().get('.tool-call details[open]').text()).toContain('脚本出错')
    await group().get('summary').trigger('click')
    await wrapper.setProps({turn:structuredClone(finished)})
    expect(group().element.open).toBe(false)
    expect(group().get('summary').text()).toContain('1 项失败')
    await group().get('summary').trigger('click')
    expect(owner(finished).get<HTMLDetailsElement>(groupSelector).element.open).toBe(false)
  })

  it('在正文、内嵌报告、补充指引及待审批操作处保留独立位置', async () => {
    const draft = '[查看报告](report)'
    const offset = draft.length
    const file = {id:'report',name:'明细.html',turnId:base.id,size:10,contentType:'text/html'}
    const activities = [tool('read_events'), tool('get_session_metrics'), tool('read_file',offset), tool('list_files',offset),
      tool('read_evidence',offset), {...tool('create_clip',offset),state:'AwaitingApproval'}, tool('write_file',offset), tool('publish_file',offset)]
    const wrapper = owner({...base,draft,activities,state:'AwaitingApproval',guidance:['继续'],guidanceOffsets:[offset],guidanceActivityCounts:[4]}, [file])
    const sequence = wrapper.findAll(`${groupSelector}, .agent-prose, #agent-report-t-report, .agent-question, .tool-confirm`).map(node => {
      if (node.element.matches(groupSelector)) { return '步骤组' }
      if (node.element.id === 'agent-report-t-report') { return '报告预览' }
      if (node.classes().includes('tool-confirm')) { return '审批' }
      return node.text()
    })
    expect(sequence).toEqual(['问题','步骤组','查看报告','报告预览','步骤组','补充指引继续','审批','步骤组'])
    const confirm = wrapper.get('.tool-confirm')
    expect(confirm.element.closest(groupSelector)).toBeNull()
    await confirm.get('button').trigger('click')
    expect(wrapper.emitted('approve')).toEqual([['create_clip',true]])
    expect(wrapper.findAll(groupSelector).map(group => group.get('summary').text())).toEqual([
      expect.stringContaining('2 项'),expect.stringContaining('2 项'),expect.stringContaining('2 项'),
    ])
  })

  it('只读分享可展开无 ID 的重复工具，仅显示公开工具名称与状态', async () => {
    const wrapper = await sharedView({...base, activities:[
      {...tool('read_events'),id:'a'}, {...tool('read_events'),id:'b',state:'Failed'}, tool('run_python'),
    ]})
    const group = wrapper.get<HTMLDetailsElement>(groupSelector)
    expect(group.element.open).toBe(false)
    expect(group.get('summary').text()).toContain('3 项')
    expect(group.get('summary').text()).toContain('1 项失败')
    await group.get('summary').trigger('click')
    await flushPromises()
    expect(group.element.open).toBe(true)
    expect(group.findAll('.muted').map(row => row.text())).toEqual(['读取直播事件 · 已完成','读取直播事件 · 失败','运行 Python 脚本 · 已完成'])
    expect(group.find('pre, code, details, button').exists()).toBe(false)
  })

  it('历史及分享在原位置只读展示问题和最终回答，分隔前后工具组并显示跳过和取消', async () =>
  {
    const input = {question:'按哪个指标排序？',options:[{label:'内部备选'},{label:'弹幕数'}]}
    const question = {id:'ask',name:'request_user_input',state:'Completed',draftOffset:1,
      userInput:{...input,answer:{kind:'option' as const,optionIndex:1,text:'弹幕数'}}}
    const finished = {...base,state:'Completed',draft:'甲乙',activities:[
      tool('read_file',1),tool('list_files',1),question,tool('read_session_analytics',1),tool('list_sessions',1),
      {...question,id:'skipped',userInput:{question:'补充日期？',answer:{kind:'skip' as const}}},
      {...question,id:'cancelled',state:'Cancelled',userInput:{question:'需要导出吗？',answer:{kind:'cancelled' as const}}},
    ]}
    for (const wrapper of [owner(finished),await sharedView(finished)])
    {
      const order = wrapper.findAll('.agent-prose,.agent-activity-group,.agent-input-transcript').map(node =>
        node.classes().includes('agent-activity-group') ? '工具组' : node.text())
      expect(order).toEqual(['甲','工具组',expect.stringContaining('弹幕数'),'工具组',expect.stringContaining('已跳过'),expect.stringContaining('已取消'),'乙'])
      expect(wrapper.get('.agent-input-transcript').text()).toContain('按哪个指标排序？')
      expect(wrapper.text()).not.toContain('内部备选')
      expect(wrapper.find('.agent-input-transcript button,.agent-input-transcript textarea').exists()).toBe(false)
    }
  })
})
