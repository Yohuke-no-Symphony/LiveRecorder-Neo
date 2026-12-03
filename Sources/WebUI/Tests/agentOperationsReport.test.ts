// @vitest-environment jsdom
import {afterEach, describe, expect, it, vi} from 'vitest'
import {flushPromises, mount, type VueWrapper} from '@vue/test-utils'
import {createPinia} from 'pinia'
import {createMemoryHistory, createRouter} from 'vue-router'
import {createVuetify} from 'vuetify'
import {AgentAPI} from '../src/apis/AgentAPI'
import {ApiError} from '../src/apis/APIBase'
import AgentHtmlPreview from '../src/components/agent/AgentHtmlPreview.vue'
import AgentMentionText from '../src/components/agent/AgentMentionText.vue'
import AgentMarkdown from '../src/components/agent/AgentMarkdown.vue'
import OperationsAnalyticsView from '../src/views/OperationsAnalyticsView.vue'
import {OperationsAnalyticsAPI as reports} from '../src/apis/OperationsAnalyticsAPI'
import {markdownTokens} from '../src/components/agent/agentMarkdown'
import {operationsReportId} from '../src/utilities/operationsReportLink'
import {useAuthStore} from '../src/stores/auth'
import {i18n} from '../src/plugins/i18n'

const id = '1234567890abcdef1234567890abcdef'
const path = '/operations-analytics?report=' + id
const wrappers: VueWrapper[] = []
afterEach(() => { wrappers.splice(0).forEach(w => w.unmount()); vi.restoreAllMocks() })

async function globals(permissions = ['recordings.view', 'analytics.operations.view'])
{
  const pinia = createPinia()
  const auth = useAuthStore(pinia)
  auth.user = {id:'reader', email:'read@example.test', displayName:'读者', role:'User', status:'Active', permissions}
  const router = createRouter({history:createMemoryHistory(), routes:[{path:'/shares/agent/:id', component:{template:'<div/>'}}]})
  await router.push('/shares/agent/test-share')
  i18n.global.locale.value = 'zh-CN'
  const global = {plugins:[i18n, pinia, router, createVuetify()], stubs:{
    VDialog:{template:'<div v-if="modelValue" role="dialog"><slot/></div>', props:['modelValue']},
    ContentCard:{template:'<section><h2>{{title}}</h2><slot name="header-actions"/><slot/></section>',props:['title']},
    VAlert:{template:'<div role="alert"><slot/></div>'}, VBtn:true, VProgressCircular:true,
    OperationsRoomReport:true, OperationsArchiveCoverage:true, OperationsReportProgressDialog:true,
  }}
  return {global, auth}
}

describe('Agent 中的运营报表', () => {
  it('直播档案证据保留场次、时间和事件位置', () => {
    const archive = '/archives/live/example-archive?at=1000&event=12'
    expect(markdownTokens(`[原始弹幕](${archive})`, [])).toContainEqual({kind: 'url', label: '原始弹幕', url: archive})
    for (const unsafe of ['/archives/live/%2E%2E?at=0', '/archives/live/%2Fvideo?at=0', archive + '&revision=2'])
      expect(markdownTokens(`[原始弹幕](${unsafe})`, []).some(token => token.kind === 'url')).toBe(false)
    const platform = '/archives/streamers/streamer-123/videos'
    expect(markdownTokens(`[视频快照](${platform})`, [])).toContainEqual({kind: 'url', label: '视频快照', url: platform})
    for (const unsafe of ['/archives/streamers/%2E%2E/guards', '/archives/streamers/%2Fadmin/audience', platform + '/download'])
      expect(markdownTokens(`[平台档案](${unsafe})`, []).some(token => token.kind === 'url')).toBe(false)
  })

  it('规范链接才能预览，支持 Markdown 及独立裸地址，保留代码、外部链接和未授权路由边界', () => {
    expect(operationsReportId(path)).toBe(id)
    for (const candidate of [null,path+'\n',path+'&snapshot=true',path+'#x',path+'0',path.toUpperCase(),
      'https://elsewhere.test'+path,'/'+path,'/operations-analytics?report=%2Fetc','/analytics?report='+id])
      expect(operationsReportId(candidate)).toBeUndefined()
    expect(markdownTokens('[报告]('+path+')，链接：'+path+'。',[]).filter(token=>token.kind==='operations')).toHaveLength(2)
    for (const text of ['`'+path+'`','https://elsewhere.test'+path,path+'&extra=1',path+'?x',path+'#fragment'])
      expect(markdownTokens(text,[]).some(t=>t.kind==='operations')).toBe(false)
  })

  it('仅用户点击时用当前登录者读取报告，权限丢失时关闭数据视图', async () => {
    const {global,auth} = await globals()
    const coverage = {selectedSessions:1, indexedSessions:1, pendingSessions:0, missingSessions:0, failedSessions:0, sourceCount:1, missingSourceCount:0, coverageGaps:0}
    const totals = {interactionUsers:1, payingUsers:0, observedAmount:0, danmuCount:1, giftCount:0, giftQuantity:0,
      superChatCount:0, guardCount:0, guardQuantity:0, redPocketCount:0, unknownRedPocketAmountCount:0, unknownAmountCount:0,
      unknownGiftQuantity:0, knownRedPocketAmount:0, superChatAmount:0, giftAmount:0, guardAmount:0, quotedAmount:0}
    const read = vi.spyOn(reports,'get').mockResolvedValue({id,status:'Completed',progress:100,coverage,report:{
      schemaVersion:1, reportId:id, fingerprint:id,timeZone:'Asia/Shanghai',query:{roomIds:['1'],startDate:'2026-11-01',endDate:'2026-11-01'},
      coverage, totals, rooms:[], exclusiveUsers:1, overlaps:[], roomDistribution:[], streamerDistribution:[],
      days:[], revenueFlows:[], firstFlows:[], combinationCount:0, interactionsByHour:{},
    }})
    const catalog = vi.spyOn(reports,'rooms')
    const create = vi.spyOn(reports,'create')
    const w = mount(AgentMarkdown,{global,props:{text:'[运营报告]('+path+')'}}); wrappers.push(w)
    expect(w.get('a').attributes('href')).toBe(path)
    expect(read).not.toHaveBeenCalled()
    await w.get('a').trigger('click')
    await vi.waitFor(()=>expect(w.getComponent(OperationsAnalyticsView).props('previewReportId')).toBe(id))
    await flushPromises()
    expect(read).toHaveBeenCalledExactlyOnceWith(id,expect.any(AbortSignal))
    expect(w.find('operations-room-report-stub').exists()).toBe(true)
    expect(w.find('operations-generation-dialog-stub').exists()).toBe(false)
    expect(create).not.toHaveBeenCalled()
    expect(catalog).not.toHaveBeenCalled()
    auth.user!.permissions = ['agent.use']
    await flushPromises()
    expect(w.find('operations-room-report-stub').exists()).toBe(false)
    expect(w.text()).toContain('当前账号没有查看此运营报表的权限')
  })

  it('已发送的报表徽标保留名称并可预览，旧的不规范引用只能显示徽标', async () => {
    const {global} = await globals([])
    const w = mount(AgentMentionText,{global,props:{text:'@已知报告',mentions:[{id,kind:'report',start:0,length:5}]}})
    wrappers.push(w)
    expect(w.get('a .agent-mention-badge').text()).toBe('@已知报告')
    expect(w.get('a').attributes('href')).toBe(path)
    await w.get('a').trigger('click')
    expect(w.get('[role="alert"]').text()).toContain('当前账号没有查看此运营报表的权限')
    await w.setProps({mentions:[{id:'invalid',kind:'report',start:0,length:5}]})
    expect(w.find('a').exists()).toBe(false)
    expect(w.get('.agent-mention-badge').text()).toBe('@已知报告')
  })

  it.each([403,404])('分享接收者遇到 %i 不展示原作者快照，HTML 链接需再次点击', async status => {
    const {global} = await globals()
    const read = vi.spyOn(reports,'get').mockRejectedValue(new ApiError(status,'request failed'))
    vi.spyOn(AgentAPI,'sharedArtifact').mockResolvedValue(new Response('<a href="'+path+'">运营报告</a>'))
    const w = mount(AgentHtmlPreview,{attachTo:document.body,props:{file:{id:'file',name:'report.html'},source:'share',sourceId:'test-share'},global})
    wrappers.push(w)
    await flushPromises()
    const frame = w.get('iframe').element
    const post = (source:Window|null, ref:string) => window.dispatchEvent(new MessageEvent('message',{origin:'null',source,data:{type:'agent-report-operations',path:ref}}))
    post(window,path); post(frame.contentWindow,path+'&injected=1')
    await flushPromises()
    expect(w.find('.playback-reference').exists()).toBe(false)
    post(frame.contentWindow,path)
    await flushPromises()
    expect(read).not.toHaveBeenCalled()
    await w.get('.playback-reference a').trigger('click')
    await vi.waitFor(()=>expect(w.get('[role="alert"]').text()).toContain(status === 404 ? '此报表已删除，或当前账号无权查看' : '当前账号没有查看此运营报表的权限'))
    expect(read).toHaveBeenCalledExactlyOnceWith(id,expect.any(AbortSignal))
    expect(w.find('operations-room-report-stub').exists()).toBe(false)
  })
})
