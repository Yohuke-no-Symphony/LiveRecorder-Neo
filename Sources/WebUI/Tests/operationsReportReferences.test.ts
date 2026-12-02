// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { mount, type VueWrapper } from '@vue/test-utils'
import { createPinia } from 'pinia'
import { defineComponent, h } from 'vue'
import { operationsAiJsonText, operationsRoomText } from '../src/components/operationsAnalytics/operationsRoomText'
import TaskTable from '../src/components/tasks/TaskTable.vue'
import { PERMISSIONS } from '../src/models/auth'
import type { TaskSummary } from '../src/models/taskHistory'
import { i18n } from '../src/plugins/i18n'
import { useAuthStore } from '../src/stores/auth'

const roomIdentity = (roomId: string) => ({ name: roomId === '88' ? '月光电台' : '海边电台' })
const permissions = [PERMISSIONS.viewRecordings, PERMISSIONS.viewOperationsAnalytics]
const openLabel = 'button[aria-label="打开报表问答"]'
const mounted: VueWrapper[] = []
const container = defineComponent({ setup: (_, { slots }) => () => h('div', slots.default?.()) })
const button = defineComponent({
  props: { disabled: Boolean, loading: Boolean, type: String },
  setup: (props, { slots }) => () => h('button', { type: props.type ?? 'button', disabled: props.disabled || props.loading }, slots.default?.()),
})
const stubs = { VBtn: button, VCard: container, VCardText: container, VProgressLinear: true,
  StatusChip: true, VAlert: container }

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

})

describe('旧任务兼容', () =>
{
  it.each(['OperationsQuestionAnswer', 'AudiencePreferences', 'Analysis'])('历史 %s 只保留记录，没有运行和结果操作', type =>
  {
    const pinia = createPinia()
    useAuthStore(pinia).user = { id: 'owner', displayName: '所有者', email: 'owner@example.test', role: 'User',
      status: 'Active', permissions }
    const task: TaskSummary = { id: 'turn-1', operationsReportId: 'report-1', kind: 'ai', type,
      state: 'AwaitingReply', title: '运营报表', canViewResults: true, createdAtUtc: '2026-11-30T01:00:00Z',
      origin: 'User', stages: [], sessionId: '', progress: 0, attempt: 1, cancelRequested: false,
      canCancel: true, canRetry: true, canDelete: false, outputCount: 0 }
    const wrapper = mount(TaskTable, { props: { items: [task], administration: false },
      global: { plugins: [i18n, pinia], stubs: {
        ...stubs, StatusChip: false, VChip: container, VTable: container, TaskStages: true, UserIdentityLink: true,
        VTooltip: { template: '<slot name="activator" :props="{}" />' },
      } } })
    mounted.push(wrapper)
    expect(wrapper.text()).toContain('等待补充条件')
    expect(wrapper.find(openLabel).exists()).toBe(false)
    expect(wrapper.find('button[aria-label="取消任务"], button[aria-label="重试"], a[aria-label="查看分析"]').exists()).toBe(false)
  })
})
