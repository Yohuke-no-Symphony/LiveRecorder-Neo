// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { createPinia } from 'pinia'
import { defineComponent, h } from 'vue'
import { OperationsAiAPI } from '../src/apis/OperationsAiAPI'
import AiAnalysisDetailsDialog from '../src/components/analytics/AiAnalysisDetailsDialog.vue'
import OperationsPreferencesPanel from '../src/components/operationsAnalytics/OperationsPreferencesPanel.vue'
import OperationsReportChat from '../src/components/operationsAnalytics/OperationsReportChat.vue'
import { operationsAiJsonText, operationsRoomText } from '../src/components/operationsAnalytics/operationsRoomText'
import TaskTable from '../src/components/tasks/TaskTable.vue'
import type { AiAnalysisJob } from '../src/models/aiAnalysis'
import { PERMISSIONS } from '../src/models/auth'
import type { OperationsAiTurn, OperationsAiTurnEvent, OperationsAiTurnHistory } from '../src/models/operationsAi'
import type { OperationsAnalyticsReport } from '../src/models/operationsAnalytics'
import type { TaskSummary } from '../src/models/taskHistory'
import { i18n } from '../src/plugins/i18n'
import { useAuthStore } from '../src/stores/auth'

const report = { reportId: 'report-1', query: { roomIds: ['88', '29'] } } as OperationsAnalyticsReport
const roomIdentity = (roomId: string) => ({ name: roomId === '88' ? '月光电台' : '海边电台' })
const aliases = [{ alias: 'Room 1', roomId: '88' }, { alias: 'Room 2', roomId: '29' }]
const permissions = [PERMISSIONS.viewRecordings, PERMISSIONS.viewOperationsAnalytics, PERMISSIONS.generateAnalytics]
const openLabel = 'button[aria-label="打开报表问答"]'
const mounted: VueWrapper[] = []
const container = defineComponent({ setup: (_, { slots }) => () => h('div', slots.default?.()) })
const button = defineComponent({
  props: { disabled: Boolean, loading: Boolean, type: String },
  setup: (props, { slots }) => () => h('button', { type: props.type ?? 'button', disabled: props.disabled || props.loading }, slots.default?.()),
})
const textarea = defineComponent({
  props: { disabled: Boolean, label: String, modelValue: String },
  emits: ['update:modelValue'],
  setup: (props, { emit }) => () => h('textarea', { value: props.modelValue, disabled: props.disabled, 'aria-label': props.label,
    onInput: (event: Event) => emit('update:modelValue', (event.target as HTMLTextAreaElement).value) }),
})
const stubs = { VBtn: button, VCard: container, VCardText: container, VTextarea: textarea, VProgressLinear: true,
  OperationsDataTable: true, AiAnalysisDetailsDialog: true, StatusChip: true, VAlert: container }

function state(values: Partial<OperationsAiTurn> = {}): OperationsAiTurn
{
  return { id: 'turn-1', revision: 1, question: '哪个房间更活跃？', replies: [], state: 'Queued', draft: '',
    activities: [], evidence: [], roomAliases: aliases, createdAtUtc: '2026-11-30T01:00:00Z', cancelRequested: false, ...values }
}

function history(turns: OperationsAiTurn[] = [], nextBefore?: string): OperationsAiTurnHistory
{
  return { enabled: true, workerAvailable: true, turns, roomAliases: aliases, nextBefore }
}

function renderChat(options: { selectedTurnId?: string; readOnlySnapshot?: boolean; writable?: boolean } = {})
{
  const pinia = createPinia()
  const auth = useAuthStore(pinia)
  auth.user = { id: 'owner', displayName: '报表所有者', email: 'owner@example.test', role: 'User', status: 'Active',
    permissions: options.writable === false ? permissions.slice(0, 2) : permissions }
  const wrapper = mount(OperationsReportChat, {
    attachTo: document.body,
    props: { report, roomIdentity, selectedTurnId: options.selectedTurnId, readOnlySnapshot: options.readOnlySnapshot },
    global: { plugins: [i18n, pinia], stubs },
  })
  mounted.push(wrapper)
  return { wrapper, auth }
}

function streamFrames()
{
  const readers: ((event: OperationsAiTurnEvent) => void)[] = []
  const signals: AbortSignal[] = []
  const close: (() => void)[] = []
  const watch = vi.spyOn(OperationsAiAPI, 'watchTurn').mockImplementation((_reportId, _turnId, signal, apply) =>
  {
    readers.push(apply)
    signals.push(signal)
    return new Promise<void>(resolve =>
    {
      close.push(resolve)
      signal.addEventListener('abort', () => resolve(), { once: true })
    })
  })
  return { readers, signals, close, watch }
}

beforeEach(() => { i18n.global.locale.value = 'zh-CN' })

afterEach(() =>
{
  mounted.splice(0).forEach(wrapper => wrapper.unmount())
  vi.useRealTimers()
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
})

describe('报表房间引用', () =>
{
  it('解析稳定引用和三语房间编号，并保留数字边界和历史原文', () =>
  {
    const format = operationsRoomText(['88', '29'], id => roomIdentity(id).name)
    expect(format('[[room:1]]、Room 2、直播间1、ルーム 2')).toBe('月光电台、海边电台、月光电台、海边电台')
    expect(format('Room 10 · Room 1.5 · Classroom 1 · Room 2nd · [[room:9]]')).toBe(
      'Room 10 · Room 1.5 · Classroom 1 · Room 2nd · [[room:9]]')
    expect(format('直播间88、Room 29、[[room:88]]')).toBe('月光电台、海边电台、[[room:88]]')
    expect(format('正在对比 [[room:2]', true)).toBe('正在对比 ')
    expect(format('正在对比 [[roo', true)).toBe('正在对比 ')
    expect(format('正在对比 [[room:2]]', true)).toBe('正在对比 海边电台')
    expect(format('已保存的原始内容 [[roo')).toBe('已保存的原始内容 [[roo')
    const json = operationsAiJsonText('{"Room":"[[room:1]]","kind":"Danmu","text":"Room 2","total":4}',
      operationsRoomText(['88'], () => '月光 "<电台>"'))
    expect(JSON.parse(json)).toEqual({ Room: '月光 "<电台>"', kind: 'Danmu', text: 'Room 2', total: 4 })
    const truncated = { preview: '{"text":"原文 Room 1', truncated: true }
    expect(JSON.parse(operationsAiJsonText(JSON.stringify(truncated), format))).toEqual(truncated)
  })

  it('偏好分析映射标题、结论和元数据，同时保持归档原文', async () =>
  {
    const pinia = createPinia()
    useAuthStore(pinia).user = { id: 'owner', displayName: '所有者', email: 'owner@example.test', role: 'User',
      status: 'Active', permissions }
    vi.spyOn(OperationsAiAPI, 'status').mockResolvedValue({
      enabled: true, workerAvailable: true, roomAliases: aliases,
      job: { id: 'preferences', state: 'Completed', title: 'Room 1 和 Room 2' } as AiAnalysisJob,
      result: { overview: 'Room 1 最活跃', limitations: ['Room 2 样本有限'],
        findings: [{ category: 'Room', summary: '直播间 1 常有连续互动', evidenceIds: ['archive'] }] },
      evidence: [{ id: 'archive', kind: 'Danmu', label: 'Room 2 · 12:00', text: '原始弹幕：Room 1 <img src=x>' }],
    })
    const wrapper = mount(OperationsPreferencesPanel, { props: { report, roomIdentity }, global: { plugins: [i18n, pinia], stubs } })
    mounted.push(wrapper)
    await flushPromises()
    expect(wrapper.text()).toContain('月光电台 最活跃')
    expect(wrapper.text()).toContain('海边电台 样本有限')
    expect(wrapper.text()).toContain('月光电台 常有连续互动')
    expect(wrapper.text()).toContain('海边电台 · 12:00')
    expect(wrapper.text()).not.toContain('房间代号')
    expect(wrapper.text()).toContain('原始弹幕：Room 1 <img src=x>')
    expect(wrapper.find('img').exists()).toBe(false)
    expect(wrapper.getComponent(AiAnalysisDetailsDialog).props('job')?.title).toBe('月光电台 和 海边电台')
  })
})

describe('报表问答', () =>
{
  it('解析服务器推送的快照和完整正文前缀，兼容断开的 UTF-8 分片', async () =>
  {
    const turn = state({ state: 'Running' })
    const bytes = new TextEncoder().encode(': keep-alive\r\n\r\n' +
      'id: 1\r\nevent: turn\r\ndata: ' + JSON.stringify(turn) + '\r\n\r\n' +
      'id: 2\nevent: draft\ndata: {"draft":"月光 [[room:1]]"}\n\n')
    const body = new ReadableStream<Uint8Array>({
      start(controller)
      {
        for (let offset = 0; offset < bytes.length; offset += 2) { controller.enqueue(bytes.slice(offset, offset + 2)) }
        controller.close()
      },
    })
    const fetch = vi.fn().mockResolvedValue(new Response(body, { headers: { 'Content-Type': 'text/event-stream' } }))
    vi.stubGlobal('fetch', fetch)
    const events: OperationsAiTurnEvent[] = []
    await OperationsAiAPI.watchTurn('report-1', 'turn-1', new AbortController().signal, event => events.push(event))
    expect(events).toEqual([{ kind: 'turn', turn }, { kind: 'draft', revision: 2, draft: '月光 [[room:1]]' }])
    expect(fetch.mock.calls[0]?.[0]).toContain('/report-1/ai/turns/turn-1/events?snapshot=true')
    expect(fetch.mock.calls[0]?.[1].headers.get('Accept')).toBe('text/event-stream')
  })

  it('检视实际读取结果和流式正文，使用澄清答复继续同一轮次并恢复焦点', async () =>
  {
    vi.spyOn(OperationsAiAPI, 'turns').mockResolvedValue(history())
    const ask = vi.spyOn(OperationsAiAPI, 'ask').mockResolvedValue(state())
    const reply = vi.spyOn(OperationsAiAPI, 'reply').mockResolvedValue(state({ revision: 6,
      replies: [{ clientReplyId: 'r1', clarificationId: 'c1', question: '选择 [[room:2]]？', reply: '海边电台' }],
    }))
    const streams = streamFrames()
    const { wrapper } = renderChat()
    await wrapper.get(openLabel).trigger('click')
    await flushPromises()
    expect(document.activeElement).toBe(wrapper.get('[role="dialog"]').element)
    await wrapper.get('textarea').setValue('哪个房间更活跃？')
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(ask).toHaveBeenCalledWith('report-1', expect.any(String), '哪个房间更活跃？', expect.any(AbortSignal))

    streams.readers[0]?.({ kind: 'turn', turn: state({ revision: 2, state: 'Running',
      activities: [{ id: 'a1', tool: 'read_report_analytics', state: 'Completed',
        inputJson: '{"room":"[[room:2]]"}', outputJson: '{"count":14}' }],
    }) })
    streams.readers[0]?.({ kind: 'draft', revision: 3, draft: '当前关注 [[room:' })
    await flushPromises()
    expect(wrapper.text()).toContain('当前关注')
    expect(wrapper.text()).not.toContain('[[room:')
    const reading = wrapper.get<HTMLDetailsElement>('details.operations-chat-reading')
    reading.element.open = true
    await reading.trigger('toggle')
    expect(reading.text()).toContain('读取报表统计')
    expect(reading.text()).toContain('"room": "海边电台"')
    expect(reading.text()).toContain('"count": 14')
    streams.readers[0]?.({ kind: 'draft', revision: 4, draft: '当前关注 [[room:2]]' })
    await flushPromises()
    expect(wrapper.text()).toContain('当前关注 海边电台')

    streams.readers[0]?.({ kind: 'turn', turn: state({ revision: 5, state: 'AwaitingReply',
      clarification: { id: 'c1', question: '选择 [[room:2]]？', options: ['[[room:2]]'] },
    }) })
    await flushPromises()
    expect(streams.signals[0]?.aborted).toBe(true)
    await wrapper.get('.operations-chat-options button').trigger('click')
    await flushPromises()
    expect(reply).toHaveBeenCalledWith('report-1', 'turn-1', expect.any(String), 'c1', '海边电台', expect.any(AbortSignal))
    streams.readers[1]?.({ kind: 'turn', turn: state({ revision: 7, state: 'Completed',
      answer: { text: '[[room:2]] 有 14 条互动。', evidenceIds: [] },
    }) })
    await flushPromises()
    expect(wrapper.text()).toContain('海边电台 有 14 条互动。')
    await wrapper.get('[role="dialog"]').trigger('keydown', { key: 'Escape' })
    await flushPromises()
    expect(document.activeElement).toBe(wrapper.get(openLabel).element)
  })

  it('断线时保存已有正文并重连，提交失败重试沿用同一请求标识', async () =>
  {
    vi.useFakeTimers()
    vi.spyOn(OperationsAiAPI, 'turns').mockResolvedValue(history())
    const ask = vi.spyOn(OperationsAiAPI, 'ask').mockRejectedValueOnce(new Error('网络不可用')).mockResolvedValue(state())
    const streams = streamFrames()
    const { wrapper } = renderChat()
    await wrapper.get(openLabel).trigger('click')
    await flushPromises()
    await wrapper.get('textarea').setValue('哪个房间更活跃？')
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(wrapper.get<HTMLTextAreaElement>('textarea').element.value).toBe('哪个房间更活跃？')
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(ask.mock.calls[0]?.[1]).toBe(ask.mock.calls[1]?.[1])
    streams.readers[0]?.({ kind: 'draft', revision: 2, draft: '已收到的正文' })
    streams.close[0]?.()
    await flushPromises()
    expect(wrapper.text()).toContain('已收到的正文')
    expect(wrapper.text()).toContain('正在重新连接')
    await vi.advanceTimersByTimeAsync(1000)
    expect(streams.watch).toHaveBeenCalledTimes(2)
    await wrapper.get('button[aria-label="关闭"]').trigger('click')
    expect(streams.signals[1]?.aborted).toBe(true)
  })

  it('打开指定旧回合并按页读取原账号历史，账号切换后清空显示', async () =>
  {
    const get = vi.spyOn(OperationsAiAPI, 'turns')
      .mockResolvedValueOnce(history([state({ state: 'Completed' })], 'turn-1'))
      .mockResolvedValueOnce(history([state({ id: 'old-page', state: 'Completed', question: '更早的问题' })]))
      .mockResolvedValue(history())
    const old = vi.spyOn(OperationsAiAPI, 'turn').mockResolvedValue(state({ id: 'old-linked', state: 'Completed', question: '被链接的问题' }))
    const { wrapper, auth } = renderChat({ selectedTurnId: 'old-linked', readOnlySnapshot: true })
    await flushPromises()
    expect(old).toHaveBeenCalledWith('report-1', 'old-linked', expect.any(AbortSignal))
    expect(wrapper.text()).toContain('被链接的问题')
    expect(wrapper.find('form').exists()).toBe(false)
    expect(document.activeElement).toBe(wrapper.get('[data-turn-id="old-linked"]').element)
    await wrapper.findAll('button').find(button => button.text() === '加载较早的问答')?.trigger('click')
    await flushPromises()
    expect(get).toHaveBeenCalledWith('report-1', 'turn-1', expect.any(AbortSignal))
    expect(wrapper.text()).toContain('更早的问题')
    auth.user = { ...auth.user!, id: 'another-owner' }
    await flushPromises()
    expect(wrapper.find('[role="dialog"]').exists()).toBe(false)
  })

  it('停止等待补充条件的回合，再恢复提问', async () =>
  {
    vi.spyOn(OperationsAiAPI, 'turns').mockResolvedValue(history([state({
      state: 'AwaitingReply', clarification: { id: 'c1', question: '选哪个房间？', options: [] },
    })]))
    const cancel = vi.spyOn(OperationsAiAPI, 'cancelTurn').mockResolvedValue(undefined)
    vi.spyOn(OperationsAiAPI, 'turn').mockResolvedValue(state({ revision: 2, state: 'Cancelled' }))
    const { wrapper } = renderChat()
    await wrapper.get(openLabel).trigger('click')
    await flushPromises()
    await wrapper.get('button[aria-label="停止本轮"]').trigger('click')
    await flushPromises()
    expect(cancel).toHaveBeenCalledWith('report-1', 'turn-1', expect.any(AbortSignal))
    expect(wrapper.text()).toContain('本轮已停止')
    expect(wrapper.get('textarea').attributes('aria-label')).toBe('提问')
    expect(wrapper.get('textarea').attributes('disabled')).toBeUndefined()
  })

  it('后台任务可直接打开等待补充条件的报表问答', () =>
  {
    const pinia = createPinia()
    useAuthStore(pinia).user = { id: 'owner', displayName: '所有者', email: 'owner@example.test', role: 'User',
      status: 'Active', permissions }
    const task: TaskSummary = { id: 'turn-1', operationsReportId: 'report-1', kind: 'ai', type: 'OperationsQuestionAnswer',
      state: 'AwaitingReply', title: '运营报表', canViewResults: true, createdAtUtc: '2026-11-30T01:00:00Z',
      origin: 'User', stages: [], sessionId: '', progress: 0, attempt: 1, cancelRequested: false,
      canCancel: false, canRetry: false, canDelete: false, outputCount: 0 }
    const wrapper = mount(TaskTable, { props: { items: [task], administration: false },
      global: { plugins: [i18n, pinia], stubs: {
        ...stubs, StatusChip: false, VChip: container, VTable: container, TaskStages: true, UserIdentityLink: true,
        VTooltip: { template: '<slot name="activator" :props="{}" />' },
      } } })
    mounted.push(wrapper)
    expect(wrapper.text()).toContain('等待补充条件')
    expect(wrapper.get(openLabel).attributes('href')).toBe('/operations-analytics?report=report-1&aiTurn=turn-1')
  })
})
