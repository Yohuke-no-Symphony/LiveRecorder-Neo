// @vitest-environment jsdom
import {afterEach, describe, expect, it, vi} from 'vitest'
import {flushPromises, mount, type VueWrapper} from '@vue/test-utils'
import {i18n} from '../src/plugins/i18n'
import {AgentAPI} from '../src/apis/AgentAPI'
import type {AgentTurn, AgentSharedTurn} from '../src/models/agentChat'
import AgentTurnView from '../src/components/agent/AgentTurn.vue'
import AgentSharedView from '../src/components/agent/AgentSharedView.vue'
import {agentTimeline} from '../src/components/agent/agentTimeline'

const global = {plugins:[i18n],stubs:{VIcon:true,VBtn:true,VAlert:true,ContentLoading:true}}
const mounted: VueWrapper[] = []
afterEach(() => { mounted.splice(0).forEach(wrapper => wrapper.unmount()); vi.restoreAllMocks() })
const tool = (name: string, draftOffset = 0) => ({id:name,name,draftOffset,state:'Completed'})
const first: AgentTurn = {id:'t',question:'问题',draft:'',state:'Running',activities:[tool('工具甲')],guidance:['开始','补充甲','补充乙'],
  guidanceActivityCounts:[0,1,1],guidanceOffsets:[0,0,0],createdAtUtc:'2026-12-01',updatedAtUtc:'2026-12-01'}
const later: AgentTurn = {...first, draft:'🌙后续',activities:[...first.activities,tool('工具乙'),tool('工具丙',2)],
  guidance:[...first.guidance,'补充丙'],guidanceOffsets:[0,0,0,2],guidanceActivityCounts:[0,1,1,2]}
function owner(turn: AgentTurn): VueWrapper
{
  const wrapper = mount(AgentTurnView,{global,props:{conversationId:'c',turn,files:[],active:true,busy:false,canContinue:false}})
  mounted.push(wrapper)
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
    const shared: AgentSharedTurn = {id:'snapshot',question:later.question,model:'m',state:'Completed',draft:later.draft,
      activities:later.activities.map(a => ({name:a.name,state:a.state,draftOffset:a.draftOffset ?? 0})),
      guidance:later.guidance,guidanceOffsets:later.guidanceOffsets!,guidanceActivityCounts:later.guidanceActivityCounts,
      mentions:[],artifactIds:[],createdAtUtc:later.createdAtUtc}
    vi.spyOn(AgentAPI,'sharedPage').mockResolvedValue({id:'s',title:'快照',revision:'1',canJoin:false,publishedAtUtc:'2026-12-01',turns:[shared],files:[]})
    const wrapper = mount(AgentSharedView,{props:{token:'s'},global})
    mounted.push(wrapper)
    await flushPromises()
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
