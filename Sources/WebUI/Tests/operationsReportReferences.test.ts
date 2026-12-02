// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { createPinia } from 'pinia'
import { defineComponent, h } from 'vue'
import { OperationsAiAPI } from '../src/apis/OperationsAiAPI'
import AiAnalysisDetailsDialog from '../src/components/analytics/AiAnalysisDetailsDialog.vue'
import OperationsPreferencesPanel from '../src/components/operationsAnalytics/OperationsPreferencesPanel.vue'
import { operationsAiJsonText, operationsRoomText } from '../src/components/operationsAnalytics/operationsRoomText'
import TaskTable from '../src/components/tasks/TaskTable.vue'
import type { AiAnalysisJob } from '../src/models/aiAnalysis'
import { PERMISSIONS } from '../src/models/auth'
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
const stubs = { VBtn: button, VCard: container, VCardText: container, VProgressLinear: true,
  OperationsDataTable: true, AiAnalysisDetailsDialog: true, StatusChip: true, VAlert: container }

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

describe('旧任务兼容', () =>
{
  it('后台任务移除旧报表问答入口', () =>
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
    expect(wrapper.find(openLabel).exists()).toBe(false)
  })
})
