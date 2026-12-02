// @vitest-environment jsdom
import {afterEach, describe, expect, it, vi} from 'vitest'
import {flushPromises, mount, type VueWrapper} from '@vue/test-utils'
import {createVuetify} from 'vuetify'
import {i18n} from '../src/plugins/i18n'
import {AgentAPI} from '../src/apis/AgentAPI'
import AgentTurnView from '../src/components/agent/AgentTurn.vue'
import AgentFiles from '../src/components/agent/AgentFiles.vue'
import AgentSharedView from '../src/components/agent/AgentSharedView.vue'
import type {AgentArtifact, AgentTurn} from '../src/models/agentChat'

const global = {plugins:[i18n, createVuetify()],stubs:{VIcon:true,VBtn:true,VDialog:true,ContentLoading:true}}
const mounted: VueWrapper[] = []
const turn: AgentTurn = {id:'turn', question:'总结', state:'Running', draft:'', activities:[], guidance:[], createdAtUtc:'2026-01-01', updatedAtUtc:'2026-01-01'}
function file(id: string, name: string, contentType = 'text/html'): AgentArtifact
{
  return {id, name, contentType, turnId:turn.id, size:100}
}
const first = file('first', '甲 report.html')
const second = file('second', '乙.html')
const png = file('img', '图.png', 'image/png')
const csv = file('csv', '表.csv', 'text/csv')
const html = '<!doctype html><html><body><select><option>A</option></select></body></html>'
afterEach(() => { mounted.splice(0).forEach(view => view.unmount()); vi.restoreAllMocks(); vi.unstubAllGlobals() })

describe('Agent 内嵌 HTML 报告', () => {
  it('首个段落、列表或表格引用后显示一次，代码内示例不计；未引用的报告在回合结束时显示', async () => {
    const read = vi.spyOn(AgentAPI, 'artifact').mockImplementation(async () => new Response(html))
    const files = [first, second, file('third', '丙.html'), file('last', '未引用.html'), png, csv]
    const draft = '`[代码](乙.html)`\n\n**[报告](%E7%94%B2%20report.html)**\n\n- [再次打开](first)\n- [另一份](乙.html)\n\n| 文件 |\n| --- |\n| [表格](丙.html) |\n\n正文'
    const wrapper = mount(AgentTurnView, {global, attachTo:document.body, props:{turn:{...turn,draft}, files, conversationId:'owner', active:true, busy:false, canContinue:false}})
    mounted.push(wrapper)
    await flushPromises()
    const cards = wrapper.findAll('.report-slot')
    expect(cards.map(card => card.element.previousElementSibling?.tagName)).toEqual(['DIV','DIV','DIV'])
    expect(cards.map(card => card.element.previousElementSibling?.firstElementChild?.tagName)).toEqual(['P','UL','DIV'])
    expect(cards[2]!.element.previousElementSibling?.querySelector('table')).toBeTruthy()
    expect(cards.map(card => card.get('h2').text())).toEqual(['甲 report.html','乙.html','丙.html'])
    expect(read).toHaveBeenCalledTimes(3)
    const frame = cards[0]!.get('iframe').element
    expect(frame.getAttribute('sandbox')).toBe('allow-scripts')
    expect(frame.getAttribute('referrerpolicy')).toBe('no-referrer')
    expect(frame.srcdoc.indexOf('Content-Security-Policy')).toBeLessThan(frame.srcdoc.indexOf(html))
    expect(frame.srcdoc).toContain("connect-src 'none'")
    expect(frame.srcdoc).toContain('color-scheme')
    const reference = '/sessions/session-1?at=1000&event=2&revision=0'
    const referenceMessage = (source: Window | null, path: string) => new MessageEvent('message', {
      source, origin:'null', data:{type:'agent-report-playback', path},
    })
    window.dispatchEvent(referenceMessage(window, reference))
    window.dispatchEvent(referenceMessage(frame.contentWindow, '//example.test/'))
    await flushPromises()
    expect(cards[0]!.find('.playback-reference').exists()).toBe(false)
    window.dispatchEvent(referenceMessage(frame.contentWindow, reference))
    await flushPromises()
    expect(cards[0]!.get('.playback-reference a').attributes('href')).toBe(reference)
    expect(cards[1]!.find('.playback-reference').exists()).toBe(false)
    const scroll = vi.fn()
    Object.defineProperty(cards[0]!.element, 'scrollIntoView', {value:scroll, configurable:true})
    await wrapper.get('li .agent-file-link').trigger('click')
    expect(document.activeElement).toBe(cards[0]!.element)
    expect(scroll).toHaveBeenCalledOnce()
    await wrapper.setProps({turn:{...turn,draft:draft+'补充',guidance:['继续'],guidanceOffsets:[draft.length],state:'Completed'},active:false})
    await flushPromises()
    expect(wrapper.get('iframe').element).toBe(frame)
    expect(wrapper.findAll('iframe')).toHaveLength(4)
    expect(read).toHaveBeenCalledTimes(4)
    expect(wrapper.findAll('.agent-attachment').map(entry => entry.text())).toEqual(['图.png','表.csv'])
  })

  it('分享与文件列表使用各自的鉴权入口，关闭预览后迟到的内容不会展示', async () => {
    const privateRead = vi.spyOn(AgentAPI, 'artifact').mockImplementation(async () => new Response(html))
    const sharedRead = vi.spyOn(AgentAPI, 'sharedArtifact').mockImplementation(async () => new Response(html))
    vi.spyOn(AgentAPI, 'sharedPage').mockResolvedValue({id:'s',revision:'1',canJoin:false,title:'快照',publishedAtUtc:'2026-01-01',
      turns:[{...turn,state:'Completed',draft:'[报告](first)',model:'m',mentions:[],guidanceOffsets:[],activities:[],artifactIds:['first']}],files:[first]})
    const shared = mount(AgentSharedView, {global,props:{token:'s'}})
    mounted.push(shared)
    await flushPromises()
    expect(shared.get('iframe').attributes('title')).toBe(first.name)
    expect(sharedRead).toHaveBeenCalledWith('s','first',expect.any(AbortSignal))
    expect(privateRead).not.toHaveBeenCalled()
    const files = mount(AgentFiles,{global,props:{files:[first,csv],conversationId:'c',modelValue:first}})
    mounted.push(files)
    await flushPromises()
    expect(privateRead).toHaveBeenCalledTimes(1)
    expect(files.get('iframe').attributes('title')).toBe(first.name)
    let finish!: (response:Response) => void
    privateRead.mockImplementationOnce(() => new Promise(resolve => { finish = resolve }))
    await files.setProps({modelValue:second})
    const signal = privateRead.mock.calls.at(-1)![2]!
    await files.setProps({modelValue:undefined})
    expect(signal.aborted).toBe(true)
    finish(new Response('late'))
    await flushPromises()
    expect(files.find('iframe').exists()).toBe(false)
  })
})
