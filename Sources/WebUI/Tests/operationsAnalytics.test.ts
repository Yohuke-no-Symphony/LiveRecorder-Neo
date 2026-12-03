// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { defineComponent, h, watch } from 'vue'
import { createMemoryHistory, createRouter } from 'vue-router'
import { createVuetify } from 'vuetify'
import { VBtn } from 'vuetify/components/VBtn'
import { VCheckboxBtn } from 'vuetify/components/VCheckbox'
import { VTab, VTabs } from 'vuetify/components/VTabs'
import { ApiError } from '../src/apis/APIBase'
import { useOperationsAnalytics } from '../src/composables/useOperationsAnalytics'
import { roomOverlapCells } from '../src/components/operationsAnalytics/reportDisplay'
import OperationsAnalyticsView from '../src/views/OperationsAnalyticsView.vue'
import AnalyticsTable from '../src/components/analytics/AnalyticsTable.vue'
import AnalyticsUserIdentity from '../src/components/analytics/AnalyticsUserIdentity.vue'
import OperationsArchiveCoverage from '../src/components/operationsAnalytics/OperationsArchiveCoverage.vue'
import OperationsAudience from '../src/components/operationsAnalytics/OperationsAudience.vue'
import OperationsDataTable from '../src/components/operationsAnalytics/OperationsDataTable.vue'
import OperationsHistoryList from '../src/components/operationsAnalytics/OperationsHistoryList.vue'
import OperationsHistoryIdentityPicker from '../src/components/operationsAnalytics/OperationsHistoryIdentityPicker.vue'
import OperationsReportProgressDialog from '../src/components/operationsAnalytics/OperationsReportProgressDialog.vue'
import OperationsRoomCombinations from '../src/components/operationsAnalytics/OperationsRoomCombinations.vue'
import OperationsUserRankings from '../src/components/operationsAnalytics/OperationsUserRankings.vue'
import OperationsUserReport from '../src/components/operationsAnalytics/OperationsUserReport.vue'
import OperationsValueFlow from '../src/components/operationsAnalytics/OperationsValueFlow.vue'
import type { OperationsAnalyticsHistoryFilterOptionsPage, OperationsAnalyticsHistoryItem, OperationsAnalyticsHistoryPage, OperationsAnalyticsMetrics, OperationsAnalyticsRankingPage, OperationsAnalyticsReport,
  OperationsAnalyticsReportStatus, OperationsAnalyticsUserDetail, OperationsAnalyticsValueInsights } from '../src/models/operationsAnalytics'
import { defaultOperationsAnalyticsParameters } from '../src/models/operationsAnalyticsParameters'
import { PERMISSIONS } from '../src/models/auth'
import { i18n } from '../src/plugins/i18n'
import { useAuthStore } from '../src/stores/auth'

const api = vi.hoisted(() => ({ rooms: vi.fn(), create: vi.fn(), get: vi.fn(), combinations: vi.fn(), lookup: vi.fn(),
  sessionScope: vi.fn(), sources: vi.fn(),
  history: vi.fn(), historyFilterOptions: vi.fn(), remove: vi.fn(), rankings: vi.fn(), presets: vi.fn(), savePreset: vi.fn(), removePreset: vi.fn() }))
vi.mock('../src/apis/OperationsAnalyticsAPI', () => ({ OperationsAnalyticsAPI: api }))

const mounted: VueWrapper[] = []
const scope = { roomIds: ['1', '2'], startDate: '2026-11-24', endDate: '2026-11-30' }
const coverage = { selectedSessions: 2, indexedSessions: 1, pendingSessions: 0, missingSessions: 1, failedSessions: 0, sourceCount: 1, missingSourceCount: 0, coverageGaps: 0 }
const dateInput = defineComponent({
  props: ['modelValue', 'label'],
  emits: ['update:modelValue'],
  setup: (props, { emit }) => () => h('input', { value: props.modelValue instanceof Date ?
    [props.modelValue.getFullYear(), String(props.modelValue.getMonth() + 1).padStart(2, '0'),
      String(props.modelValue.getDate()).padStart(2, '0')].join('-') : '',
    'data-calendar-input': '', 'aria-label': props.label,
    onInput: (event: Event) => emit('update:modelValue', new Date((event.target as HTMLInputElement).value + 'T00:00:00')) }),
})
const rooms = defineComponent({
  props: ['modelValue', 'items', 'label', 'multiple', 'itemValue', 'itemTitle'],
  emits: ['update:modelValue', 'update:menu', 'update:search'],
  setup: (props, { emit, slots }) => () => h('div', [slots['prepend-item']?.(), h('select', {
    multiple: props.multiple !== undefined, 'aria-label': props.label, onChange: (event: Event) =>
    {
      const field = event.target as HTMLSelectElement
      emit('update:modelValue', props.multiple !== undefined ? [...field.selectedOptions].map(option => option.value) : field.value)
    },
  }, props.items.map((item: Record<string, string>) =>
  {
    const value = item[props.itemValue ?? 'value']
    const selected = Array.isArray(props.modelValue) ? props.modelValue.includes(value) : props.modelValue === value
    return h('option', { value, selected }, item[props.itemTitle ?? 'title'])
  })), slots['menu-footer']?.()]),
})
const textInput = defineComponent({
  props: ['modelValue', 'label', 'type'], emits: ['update:modelValue'],
  setup: (props, { emit }) => () => h('input', {
    value: props.modelValue, 'aria-label': props.label, type: props.type,
    onInput: (event: Event) => emit('update:modelValue', (event.target as HTMLInputElement).value),
  }),
})
const container = defineComponent({ setup: (_, { slots }) => () => h('div', slots.default?.()) })
const button = defineComponent({
  props: ['disabled', 'loading', 'type'],
  setup: (props, { slots }) => () => h('button', { type: props.type ?? 'button', disabled: props.disabled || props.loading }, slots.default?.()),
})
const roomAction = defineComponent({ props: ['title'], setup: props => () => h('button', { type: 'button' }, props.title) })
const noHistory = { items: [], page: 1, pageSize: 20, total: 0 }
const historyItem: OperationsAnalyticsHistoryItem = {
  id: 'previous', title: '2026/11/24 运营分析', query: scope, rooms: [
    { id: '1', name: '月光电台', avatarUrl: '/api/streamers/moon/avatar', streamerId: '10' },
  ], timeZone: 'Asia/Shanghai', createdAtUtc: '2026-11-30T01:00:00Z', status: 'Completed', canDelete: true,
}
const preferencesDialog = defineComponent({
  props: { modelValue: Boolean },
  emits: ['update:modelValue', 'after-leave'],
  setup: (props, { emit, slots }) =>
  {
    watch(() => props.modelValue, (opened, wasOpen) =>
    {
      if (wasOpen && !opened) { emit('after-leave') }
    }, { flush: 'post' })
    return () => [
      slots.activator?.({ props: { 'aria-haspopup': 'dialog', onClick: () => emit('update:modelValue', true) } }),
      props.modelValue ? h('div', { role: 'dialog' }, slots.default?.()) : null,
    ]
  },
})
const viewStubs = {
  VAutocomplete: rooms, VSelect: rooms, VTextField: textInput, VDialog: preferencesDialog, VCardText: container,
  VDateInput: dateInput, VListItem: roomAction, VBtn: button, VCard: container, VAlert: container,
  VSkeletonLoader: true, VProgressLinear: true, VProgressCircular: true, VIcon: true, VDivider: true, VChip: container,
  VCheckboxBtn: true, VFooter: true, VTabs: container, VTab: button,
  UserAvatar: true, ConfirmDialog: true, OperationsMedalInsights: true, OperationsGuardInsights: true,
  OperationsReportSources: true,
}
const stageStubs = { ...viewStubs, VProgressCircular: true, VTooltip: { template: '<slot name="activator" :props="{}" />' } }

function report(id: string, roomIds = scope.roomIds): OperationsAnalyticsReport
{
  const metrics = (interactionUsers: number) => ({ interactionUsers } as OperationsAnalyticsMetrics)
  return {
    schemaVersion: 1, reportId: id, fingerprint: id, timeZone: 'Asia/Shanghai', query: { ...scope, roomIds }, coverage,
    totals: metrics(15), exclusiveUsers: 12,
    rooms: roomIds.map((roomId, index) => ({ roomId, exclusiveUsers: 0, metrics: metrics(index ? 8 : 10) })),
    overlaps: roomIds.length > 1 ? [{ roomId: '1', otherRoomId: '2', users: 3 }] : [],
    roomDistribution: [], streamerDistribution: [], days: [], revenueFlows: [], firstFlows: [], combinationCount: 2, interactionsByHour: {},
  }
}

function status(id: string, state: OperationsAnalyticsReportStatus['status']): OperationsAnalyticsReportStatus
{
  return { id, status: state, progress: .6, coverage, report: state === 'Completed' ? report(id) : null }
}

function useMounted<T>(hook: () => T, permissions: string[] = [PERMISSIONS.viewRecordings, PERMISSIONS.viewOperationsAnalytics])
{
  const pinia = createPinia()
  setActivePinia(pinia)
  const auth = useAuthStore()
  auth.user = { id: 'report-owner', email: 'owner@example.test', displayName: '运营', role: 'User', status: 'Active', permissions }
  let state!: T
  mounted.push(mount(defineComponent({ setup() { state = hook(); return () => h('div') } }),
    { global: { plugins: [pinia, i18n] } }))
  return { state, auth }
}

function deferred<T>()
{
  let resolve!: (response: T) => void
  const promise = new Promise<T>(accept => { resolve = accept })
  return { promise, resolve }
}

beforeEach(() =>
{
  vi.resetAllMocks()
  setActivePinia(createPinia())
  useAuthStore().user = { id: 'report-owner', email: '', displayName: '运营', role: 'User', status: 'Active', permissions: [
    PERMISSIONS.viewRecordings, PERMISSIONS.viewLiveArchives, PERMISSIONS.viewAnalytics, PERMISSIONS.viewOperationsAnalytics,
  ] }
  i18n.global.locale.value = 'zh-CN'
  api.history.mockResolvedValue(noHistory)
  api.historyFilterOptions.mockResolvedValue({ items: [], page: 1, hasMore: false })
  api.presets.mockResolvedValue({ items: [] })
})

afterEach(() =>
{
  mounted.splice(0).forEach(wrapper => wrapper.unmount())
  vi.useRealTimers()
  vi.unstubAllGlobals()
})

describe('运营分析报表', () =>
{
  it('从单场复盘进入时读取服务端运营日期范围并预填生成弹窗', async () =>
  {
    const initialQuery = { roomIds: ['2'], startDate: '2026-11-28', endDate: '2026-11-29' }
    api.sessionScope.mockResolvedValue(initialQuery)
    api.rooms.mockResolvedValue({ rooms: [{ id: '2', name: '主播', avatarUrl: '', streamerId: 'streamer' }], timeZone: 'Asia/Shanghai',
      defaultStartDate: '2026-11-01', defaultEndDate: '2026-11-30' })
    const router = createRouter({ history: createMemoryHistory(), routes: [{ path: '/operations-analytics', component: container }] })
    await router.push('/operations-analytics?sessionId=ended-session')
    const wrapper = mount(OperationsAnalyticsView, { global: { plugins: [i18n, router], stubs: { ...viewStubs, OperationsHistoryList: true } } })
    mounted.push(wrapper)
    await flushPromises()
    expect(api.sessionScope).toHaveBeenCalledWith('ended-session', expect.any(AbortSignal))
    expect(wrapper.getComponent({ name: 'OperationsGenerationDialog' }).props()).toMatchObject({ modelValue: true, initialQuery, reportType: 'room' })
    expect(wrapper.text()).toContain('运营报表包含该范围内所有已结束场次')
    expect(api.create).not.toHaveBeenCalled()
  })

  it('在进度弹窗展示节点和耗时，已完成的归档覆盖卡只展示结果', async () =>
  {
    const running = status('running', 'Running')
    const stageIds = ['Preparing', 'Downloading', 'Aggregating', 'Uploading', 'Reporting']
    const wrapper = mount(OperationsReportProgressDialog, {
      props: { modelValue: true, status: { ...running, stages: [
        { id: 'Preparing', state: 'Completed', progress: 100, elapsedMs: 2000 },
        { id: 'Downloading', state: 'Running', progress: 40 },
        { id: 'Aggregating', state: 'Pending' },
        { id: 'Uploading', state: 'Pending' },
        { id: 'Reporting', state: 'Pending' },
      ] } },
      global: { plugins: [i18n], stubs: stageStubs },
    })
    mounted.push(wrapper)
    const stages = wrapper.get('ol.task-stages')
    expect(stages.findAll('button[data-stage-id]').map(stage => stage.attributes('data-stage-id'))).toEqual(stageIds)
    expect(stages.get('[data-stage-id="Downloading"]').attributes('aria-label')).toContain('下载 · 运行中 · 40%')
    expect(stages.get('[data-stage-id="Downloading"]').attributes('aria-pressed')).toBe('true')

    await wrapper.setProps({ status: { ...running, stages: [
      { id: 'Preparing', state: 'Completed', progress: 100, elapsedMs: 2000 },
      { id: 'Downloading', state: 'Completed', progress: 100 },
      { id: 'Aggregating', state: 'Running', progress: 63 },
      { id: 'Uploading', state: 'Pending' },
      { id: 'Reporting', state: 'Pending' },
    ] } })
    expect(stages.findAll('button[data-stage-id]').map(stage => stage.attributes('data-stage-id'))).toEqual(stageIds)
    expect(wrapper.get('[data-stage-id="Aggregating"]').attributes('aria-label')).toContain('读取与汇总 · 运行中 · 63%')
    expect(wrapper.text()).toContain('校验并发布')

    await wrapper.get('button[data-stage-id="Preparing"]').trigger('click')
    expect(wrapper.get('[data-stage-id="Preparing"]').attributes('aria-pressed')).toBe('true')
    expect(wrapper.text()).toContain('00:00:02')

    await wrapper.setProps({ status: running })
    expect(wrapper.find('[data-stage-id]').exists()).toBe(false)
    expect(wrapper.get('v-progress-linear-stub').attributes('model-value')).toBe('60')

    const completed = mount(OperationsArchiveCoverage, { props: {
      status: { ...status('completed', 'Completed'), stages: [{ id: 'Reporting', state: 'Completed', progress: 100 }] },
      scope, roomIdentity: id => ({ name: id }),
    }, global: { plugins: [i18n], stubs: stageStubs } })
    mounted.push(completed)
    expect(completed.text()).toContain('已索引场次')
    expect(completed.find('[data-stage-id]').exists()).toBe(false)
    expect(completed.find('v-progress-linear-stub').exists()).toBe(false)
  })

  it('打开生成弹窗后使用站点默认值，支持全选、清空并提交报表', async () =>
  {
    const catalog = Array.from({ length: 7 }, (_, index) => ({ id: String(index + 1), name: '主播 ' + index, streamerId: '10' }))
    const parameters = { ...defaultOperationsAnalyticsParameters(270), crossRoomWindowMinutes: 8 }
    api.rooms.mockResolvedValue({
      rooms: catalog, archivedRoomIds: [],
      timeZone: 'Asia/Shanghai', defaultStartDate: scope.startDate, defaultEndDate: scope.endDate,
      defaults: { recentDays: 7, parameters },
    })
    api.create.mockResolvedValue(status('new-report', 'WaitingForWorker'))
    api.get.mockResolvedValueOnce(status('new-report', 'Empty'))
    vi.useFakeTimers()
    const router = createRouter({ history: createMemoryHistory(), routes: [{ path: '/operations-analytics', component: container }] })
    await router.push('/operations-analytics')
    const wrapper = mount(OperationsAnalyticsView, { global: { plugins: [i18n, router], stubs: viewStubs } })
    mounted.push(wrapper)
    await flushPromises()
    expect(wrapper.find('[role="dialog"]').exists()).toBe(false)
    const header = wrapper.get('header')
    expect(header.get('h1').text()).toBe('运营报表')
    const panelId = wrapper.get('[role="tabpanel"]').attributes('id')
    expect(header.findAll(`[aria-controls="${panelId}"]`).map(tab => tab.text())).toEqual(['直播间分析', '单用户分析'])
    await header.get('button[aria-label="生成报表"]').trigger('click')
    await flushPromises()
    const dialog = wrapper.get('[role="dialog"]')
    expect(dialog.findAll('input[data-calendar-input]').map(field => (field.element as HTMLInputElement).value)).toEqual([scope.startDate, scope.endDate])
    expect(dialog.get('button[type="submit"]').attributes()).toHaveProperty('disabled')
    expect(dialog.get('button[type="submit"]').attributes('form')).toBe(dialog.get('form').attributes('id'))
    const buttonsByText = (text: string) => dialog.findAll('button').find(element => element.text() === text)!
    await buttonsByText('全选直播间').trigger('click')
    expect((dialog.get('select[multiple]').element as HTMLSelectElement).selectedOptions).toHaveLength(7)
    await buttonsByText('清空选择').trigger('click')
    expect((dialog.get('select[multiple]').element as HTMLSelectElement).selectedOptions).toHaveLength(0)
    await buttonsByText('全选直播间').trigger('click')
    await dialog.get('form').trigger('submit')
    await flushPromises()
    expect(api.create).toHaveBeenCalledWith({ ...scope, roomIds: catalog.map(room => room.id), parameters }, expect.any(AbortSignal))
    expect(router.currentRoute.value.query.report).toBe('new-report')
    expect(wrapper.get('.operations-report-progress [data-report-state]').text()).toBe('等待分析 Worker')
    expect(wrapper.findAll('[role="dialog"]')).toHaveLength(1)
    await wrapper.get('[role="dialog"]').findAll('button').find(item => item.text() === '关闭')!.trigger('click')
    expect(wrapper.find('[role="dialog"]').exists()).toBe(false)
    expect(wrapper.find('v-progress-linear-stub').exists()).toBe(false)
    const progress = wrapper.get('button[aria-label="查看生成进度"]')
    expect(progress.find('v-progress-circular-stub').exists()).toBe(true)
    await progress.trigger('click')
    expect(wrapper.find('.operations-report-progress').exists()).toBe(true)

    await vi.advanceTimersByTimeAsync(1800)
    await flushPromises()
    expect(wrapper.find('[role="dialog"]').exists()).toBe(false)
    expect(wrapper.find('button[aria-label="查看生成进度"]').exists()).toBe(false)
    expect(wrapper.get('[data-report-state]').text()).toBe('所选范围内没有可用归档')
    expect(wrapper.findAll('dt').find(term => term.text() === '缺少归档')!.element.nextElementSibling?.textContent).toBe('1')
  })

  it('从历史列表打开之前的快照，恢复筛选并展开所有报告章节', async () =>
  {
    api.history.mockResolvedValue({ ...noHistory, items: [historyItem], total: 1 })
    api.rooms.mockResolvedValue({ rooms: historyItem.rooms, timeZone: 'Asia/Shanghai',
      defaultStartDate: '2026-11-20', defaultEndDate: '2026-11-20' })
    api.get.mockResolvedValue({ ...status('previous', 'Completed'), status: 'Stale', rooms: historyItem.rooms, query: scope })
    const router = createRouter({ history: createMemoryHistory(), routes: [{ path: '/operations-analytics', component: container }] })
    await router.push('/operations-analytics')
    const wrapper = mount(OperationsAnalyticsView, { global: { plugins: [i18n, router], stubs: {
      ...viewStubs, AnalyticsContents: true, OperationsReportOverview: true, OperationsAudience: true,
      OperationsValueFlow: true, OperationsUserRankings: true, OperationsUserLookup: true,
    } } })
    mounted.push(wrapper)
    await flushPromises()
    expect(wrapper.get('.history-entry').text()).toContain('月光电台')
    expect(wrapper.get('.history-entry').text()).not.toContain('月光电台 · 1')
    await wrapper.get('.history-entry-open').trigger('click')
    await flushPromises()
    expect(router.currentRoute.value.query.report).toBe('previous')
    expect(wrapper.findAll('.operations-section').map(item => item.attributes('id'))).toEqual([
      'operations-overview', 'operations-audience', 'operations-medals', 'operations-guards', 'operations-value-flow', 'operations-users', 'operations-sources',
    ])
    expect(wrapper.get('[data-report-state]').text()).toContain('重新生成')
    await wrapper.findAll('.page-actions button').find(item => item.text() === '重新生成报表')!.trigger('click')
    await flushPromises()
    expect(wrapper.findAll('input[data-calendar-input]').map(field => (field.element as HTMLInputElement).value)).toEqual([scope.startDate, scope.endDate])
    expect((wrapper.get('input[aria-label="运营日起点"]').element as HTMLInputElement).value).toBe('00:00')
  })

  it('单用户页签使用独立历史和归档房间默认值，提交精确 UID 与缩小后的范围', async () =>
  {
    const uid = '9223372036854775807'
    api.rooms.mockResolvedValue({ rooms: [...historyItem.rooms, { id: '2', name: '星河电台' }, { id: '3', name: '监控中' }],
      archivedRoomIds: ['1', '2'], timeZone: 'Asia/Shanghai', defaultStartDate: scope.startDate, defaultEndDate: scope.endDate })
    api.create.mockResolvedValue({ ...status('new-user', 'WaitingForIndex'), query: { ...scope, roomIds: ['2'], uid } })
    const router = createRouter({ history: createMemoryHistory(), routes: [{ path: '/operations-analytics', component: container }] })
    await router.push('/operations-analytics?type=user')
    const wrapper = mount(OperationsAnalyticsView, { global: { plugins: [i18n, router], stubs: viewStubs } })
    mounted.push(wrapper)
    await flushPromises()

    expect(api.history).toHaveBeenCalledExactlyOnceWith(1, 'user', expect.any(AbortSignal), {})
    await wrapper.get('header button[aria-label="生成单用户分析"]').trigger('click')
    await flushPromises()
    const dialog = wrapper.get('[role="dialog"]')
    const roomField = dialog.get<HTMLSelectElement>('select[multiple]')
    expect([...roomField.element.selectedOptions].map(option => option.value)).toEqual(['1', '2'])
    expect(dialog.find('select[aria-label="个人预设"]').exists()).toBe(false)
    const uidField = dialog.get('input[aria-label="B 站 UID"]')
    await uidField.setValue('9223372036854775808')
    await dialog.get('form').trigger('submit')
    expect(api.create).not.toHaveBeenCalled()
    await uidField.setValue(uid)
    await roomField.setValue(['2'])
    await dialog.get('form').trigger('submit')
    await flushPromises()
    expect(api.create).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({ ...scope, roomIds: ['2'], uid }), expect.any(AbortSignal))
    expect(router.currentRoute.value.query).toMatchObject({ report: 'new-user', type: 'user' })
    expect(wrapper.get('.operations-report-progress [data-report-state]').text()).toBe('正在准备场次索引')
  })

  it('历史待处理报表的失败状态收起进度弹窗并保留失败信息', async () =>
  {
    vi.useFakeTimers()
    api.rooms.mockResolvedValue({ rooms: [], archivedRoomIds: [], timeZone: 'Asia/Shanghai',
      defaultStartDate: scope.startDate, defaultEndDate: scope.endDate })
    api.get.mockResolvedValueOnce({ ...status('failed-report', 'Running'), query: scope })
      .mockResolvedValueOnce({ ...status('failed-report', 'Failed'), query: scope })
    const router = createRouter({ history: createMemoryHistory(), routes: [{ path: '/operations-analytics', component: container }] })
    await router.push('/operations-analytics?report=failed-report')
    const wrapper = mount(OperationsAnalyticsView, { global: { plugins: [i18n, router], stubs: viewStubs } })
    mounted.push(wrapper)
    await flushPromises()
    await wrapper.get('button[aria-label="查看生成进度"]').trigger('click')
    expect(wrapper.find('.operations-report-progress').exists()).toBe(true)

    await vi.advanceTimersByTimeAsync(1800)
    await flushPromises()
    expect(wrapper.find('[role="dialog"]').exists()).toBe(false)
    expect(wrapper.find('button[aria-label="查看生成进度"]').exists()).toBe(false)
    expect(wrapper.get('[data-report-state]').text()).toBe('报表生成失败')
  })

  it('任务深链接使用个人报表的 UID，并在切换时丢弃旧个人明细', async () =>
  {
    const firstLookup = deferred<OperationsAnalyticsUserDetail>()
    const personal = (id: string, uid: string) => ({ ...report(id), query: { ...scope, uid } })
    const current = personal('current-user', '9007199254740995')
    const detail: OperationsAnalyticsUserDetail = { uid: current.query.uid, userName: '星河听众',
      metrics: current.totals, rooms: [], interactionsByHour: {} }
    api.get.mockResolvedValueOnce({ ...status('old-user', 'Completed'), report: personal('old-user', '42') })
      .mockResolvedValueOnce({ ...status('current-user', 'Completed'), report: current })
      .mockResolvedValueOnce({ ...status('missing-user', 'Completed'), report: personal('missing-user', '43') })
    api.lookup.mockReturnValueOnce(firstLookup.promise).mockResolvedValueOnce(detail).mockResolvedValueOnce(undefined)
    const router = createRouter({ history: createMemoryHistory(), routes: [{ path: '/operations-analytics', component: container }] })
    await router.push('/operations-analytics?report=old-user')
    const navigate = vi.fn()
    const contents = defineComponent({ setup: (_, { expose }) => { expose({ navigate }); return () => h('div') } })
    const wrapper = mount(OperationsAnalyticsView, { global: { plugins: [i18n, router], stubs: { ...viewStubs,
      AnalyticsContents: contents, OperationsUserReport: true } } })
    mounted.push(wrapper)
    await flushPromises()

    const oldRequest = api.lookup.mock.calls[0]!
    expect(oldRequest.slice(0, 2)).toEqual(['old-user', '42'])
    await router.push('/operations-analytics?report=current-user&aiJob=from-task')
    await flushPromises()
    expect(oldRequest[2].aborted).toBe(true)
    firstLookup.resolve({ ...detail, uid: '42' })
    await flushPromises()
    expect(wrapper.getComponent(OperationsUserReport).props('detail')).toEqual(detail)
    expect(navigate).not.toHaveBeenCalled()
    expect(wrapper.find('#operations-users').exists()).toBe(false)
    expect(wrapper.find('.operations-lookup-toggle').exists()).toBe(false)

    await router.push('/operations-analytics?report=missing-user')
    await flushPromises()
    expect(wrapper.text()).toContain('当前报表范围内未找到该 UID')
    expect(wrapper.find('#operations-preferences').exists()).toBe(false)
  })

  it('保存和套用个人预设时保留日期，套用上次恢复已提交日期和参数', async () =>
  {
    const preset = { id: 'evening', name: '晚间', roomIds: ['1'], parameters: defaultOperationsAnalyticsParameters(450) }
    const lastUsed = { roomIds: ['2'], startDate: '2026-11-10', endDate: '2026-11-12',
      parameters: { ...defaultOperationsAnalyticsParameters(180), crossRoomWindowMinutes: 15 } }
    api.presets.mockResolvedValue({ items: [preset], lastUsed })
    api.rooms.mockResolvedValue({ rooms: historyItem.rooms.concat({ id: '2', name: '第二房间', streamerId: '11' }),
      timeZone: 'Asia/Shanghai', defaultStartDate: scope.startDate, defaultEndDate: scope.endDate })
    api.savePreset.mockImplementation(async value => ({ id: 'saved', ...value }))
    api.create.mockRejectedValue(new Error('生成失败，请重试'))
    const router = createRouter({ history: createMemoryHistory(), routes: [{ path: '/operations-analytics', component: container }] })
    await router.push('/operations-analytics')
    const wrapper = mount(OperationsAnalyticsView, { global: { plugins: [i18n, router], stubs: viewStubs } })
    mounted.push(wrapper)
    await flushPromises()
    await wrapper.get('.page-actions button').trigger('click')
    await flushPromises()
    const dialog = wrapper.get('[role="dialog"]')
    const fieldValue = (label: string) => (dialog.get('input[aria-label="' + label + '"]').element as HTMLInputElement).value
    const click = (label: string) => dialog.findAll('button').find(item => item.text() === label)!.trigger('click')
    await dialog.get('input[aria-label="开始日期"]').setValue('2026-11-26')
    await dialog.get('select[aria-label="个人预设"]').setValue(preset.id)
    expect(fieldValue('开始日期')).toBe('2026-11-26')
    expect(fieldValue('运营日起点')).toBe('07:30')
    await click('套用上次')
    expect(fieldValue('开始日期')).toBe(lastUsed.startDate)
    expect(fieldValue('结束日期')).toBe(lastUsed.endDate)
    expect(fieldValue('运营日起点')).toBe('03:00')
    expect(fieldValue('短时跨房窗口（分钟）')).toBe('15')
    await click('保存新预设')
    const presetDialog = wrapper.findAll('[role="dialog"]').find(item => item.find('input[aria-label="预设名称"]').exists())!
    await presetDialog.get('input[aria-label="预设名称"]').setValue('夜班')
    await presetDialog.get('form').trigger('submit')
    await flushPromises()
    expect(api.savePreset).toHaveBeenCalledExactlyOnceWith({
      name: '夜班', roomIds: ['2'], parameters: lastUsed.parameters,
    }, undefined, expect.any(AbortSignal))
    await dialog.get('form').trigger('submit')
    await flushPromises()
    expect(api.create).toHaveBeenCalledExactlyOnceWith(lastUsed, expect.any(AbortSignal))
    expect(wrapper.text()).toContain('生成失败，请重试')
    expect(fieldValue('运营日起点')).toBe('03:00')
  })

  it('用同一次历史排行请求加载报表价值统计，排行筛选与撤权分别更新视图', async () =>
  {
    const rankingRequest = deferred<OperationsAnalyticsRankingPage>()
    const insights: OperationsAnalyticsValueInsights = {
      interactionToPayingRooms: [{ interactionRooms: 2, payingRooms: 1, users: 3 }, { interactionRooms: 1, payingRooms: 0, users: 12 }],
      paymentMethods: [{ methods: ['SuperChat'], users: 3 }],
    }
    const rankingsPage: OperationsAnalyticsRankingPage = { items: [], page: 1, pageSize: 50, total: 0, percentiles: [], valueInsights: insights }
    api.rankings.mockReturnValueOnce(rankingRequest.promise)
    api.rooms.mockResolvedValue({ rooms: historyItem.rooms, timeZone: 'Asia/Shanghai',
      defaultStartDate: scope.startDate, defaultEndDate: scope.endDate })
    api.get.mockResolvedValueOnce({ ...status('previous', 'Completed'), status: 'Stale', rooms: historyItem.rooms, query: scope })
    const router = createRouter({ history: createMemoryHistory(), routes: [{ path: '/operations-analytics', component: container }] })
    await router.push('/operations-analytics?report=previous')
    const textField = defineComponent({ props: ['modelValue'], emits: ['update:modelValue'],
      setup: (props, { emit }) => () => h('input', { value: props.modelValue,
        onInput: (event: Event) => emit('update:modelValue', (event.target as HTMLInputElement).value) }) })
    const wrapper = mount(OperationsAnalyticsView, { global: { plugins: [i18n, router], stubs: {
      ...viewStubs, AnalyticsContents: true, OperationsReportOverview: true, OperationsAudience: true, OperationsValueFlow: true,
      VAutocomplete: true, VSelect: true, VTextField: textField, VCardText: container,
      VFooter: true, VPagination: true,
    } } })
    mounted.push(wrapper)
    await flushPromises()

    const valueFlow = wrapper.getComponent(OperationsValueFlow)
    expect(valueFlow.props('valueInsightsLoading')).toBe(true)
    expect(api.rankings).toHaveBeenCalledExactlyOnceWith('previous', { rankBy: 'Revenue', page: 1 }, expect.any(AbortSignal))

    rankingRequest.resolve(rankingsPage)
    await flushPromises()
    expect(valueFlow.props('valueInsightsLoading')).toBe(false)
    expect(valueFlow.props('valueInsights')).toBe(insights)

    api.rankings.mockResolvedValueOnce({ ...rankingsPage, valueInsights: structuredClone(insights) })
    const rankingForm = wrapper.get('#operations-users form')
    await rankingForm.get('input[min="1"]').setValue('1')
    await rankingForm.trigger('submit')
    await flushPromises()
    expect(api.rankings).toHaveBeenLastCalledWith('previous', expect.objectContaining({ maxRank: 1 }), expect.any(AbortSignal))
    expect(valueFlow.props('valueInsights')).toBe(insights)

    const denied = new ApiError(403, '查看权限已撤销')
    api.rankings.mockRejectedValueOnce(denied)
    api.get.mockRejectedValueOnce(denied)
    await rankingForm.trigger('submit')
    await flushPromises()
    expect(api.get).toHaveBeenCalledTimes(2)
    expect(wrapper.find('#operations-value-flow').exists()).toBe(false)
    expect(wrapper.text()).toContain('查看权限已撤销')
  })

  it('目录和排行共用 UID 速查，个人建报使用当前房间与日期', async () =>
  {
    const uid = '9223372036854775807'
    const loaded = report('lookup-dock')
    api.get.mockResolvedValue({ ...status(loaded.reportId, 'Completed'), report: loaded })
    api.rooms.mockResolvedValue({ rooms: [...historyItem.rooms, { id: '2', name: '星河电台' }], archivedRoomIds: ['1', '2'], timeZone: 'Asia/Shanghai',
      defaultStartDate: scope.startDate, defaultEndDate: scope.endDate })
    const paidMetrics = { ...loaded.totals, observedAmount: 42, payingUsers: 1 }
    api.lookup.mockResolvedValue({ uid, userName: '月光听众', rooms: [{ roomId: '1', metrics: paidMetrics },
      { roomId: '2', metrics: { ...paidMetrics, observedAmount: 0, payingUsers: 0 } }], interactionsByHour: {},
      metrics: paidMetrics, firstInteractionAtUtc: '2026-11-24T03:00:00Z' })
    const footer = defineComponent({ props: { app: Boolean }, setup: (props, { slots }) => () => h('div', {
      'data-layout-footer': props.app,
    }, slots.default?.()) })
    const textField = defineComponent({ props: ['modelValue', 'label'], emits: ['update:modelValue'],
      setup: (props, { emit }) => () => h('input', { 'aria-label': props.label, value: props.modelValue,
        onInput: (event: Event) => emit('update:modelValue', (event.target as HTMLInputElement).value) }) })
    const rankings = defineComponent({ emits: ['user'], setup: (_, { emit }) => () => h('button', {
      'data-ranked-user': '', onClick: () => emit('user', uid),
    }) })
    const router = createRouter({ history: createMemoryHistory(), routes: [{ path: '/operations-analytics', component: container }] })
    await router.push(`/operations-analytics?report=${loaded.reportId}`)
    const testUser = useAuthStore().user
    const pinia = createPinia()
    useAuthStore(pinia).user = testUser
    const wrapper = mount(OperationsAnalyticsView, { attachTo: document.body, global: {
      plugins: [i18n, router, createVuetify({ components: { VBtn, VCheckboxBtn, VTab, VTabs } }), pinia],
      stubs: { ...viewStubs, VBtn: false, VFooter: footer,
        VTextField: textField, VCardText: container,
        OperationsReportOverview: true, OperationsAudience: true, OperationsValueFlow: true, OperationsUserRankings: rankings,
        OperationsDataTable: true, OperationsChartCard: true, OperationsMetricsBreakdown: true,
      },
    } })
    mounted.push(wrapper)
    await flushPromises()
    const toggle = wrapper.get('.contents-actions .operations-lookup-toggle')
    expect(toggle.text()).toBe('用户查询')
    expect(toggle.attributes('aria-expanded')).toBe('false')
    expect(wrapper.find('.operations-lookup-panel').exists()).toBe(false)

    await toggle.trigger('click')
    const panel = wrapper.get('[data-layout-footer="true"] .operations-lookup-panel')
    expect(toggle.attributes('aria-controls')).toBe(panel.attributes('id'))
    const uidField = panel.get('input')
    expect(document.activeElement).toBe(uidField.element)
    await uidField.setValue(uid)
    await panel.get('form').trigger('submit')
    await flushPromises()
    expect(api.lookup).toHaveBeenCalledWith(loaded.reportId, uid, expect.any(AbortSignal))
    expect(panel.findAll('.summary-grid .card-content').map(card => card.text())).toEqual([
      '房间数2', '付费房间数1', '单房最高流水¥42.00', '观测流水¥42.00',
    ])
    expect(panel.getComponent(OperationsDataTable).props('rows').map(row => row[2])).toEqual(['100%', '0%'])
    expect(panel.getComponent(AnalyticsUserIdentity).props('userId')).toBe(uid)

    await uidField.trigger('keydown', { key: 'Escape' })
    expect(wrapper.find('.operations-lookup-panel').exists()).toBe(false)
    expect(document.activeElement).toBe(toggle.element)
    await toggle.trigger('click')
    expect(wrapper.get<HTMLInputElement>('.operations-lookup-panel input').element.value).toBe(uid)
    expect(wrapper.get('.operations-lookup-result').text()).toContain('月光听众')
    await wrapper.get('.operations-lookup-panel [aria-label="关闭"]').trigger('click')
    expect(wrapper.find('.operations-lookup-panel').exists()).toBe(false)

    await toggle.trigger('click')
    await wrapper.get('.operations-lookup-panel [aria-label="关闭"]').trigger('click')
    expect(document.activeElement).toBe(toggle.element)
    await wrapper.get('[data-ranked-user]').trigger('click')
    await flushPromises()
    expect(wrapper.find('.operations-lookup-panel').exists()).toBe(true)
    await wrapper.get('[data-ranked-user]').trigger('click')
    await flushPromises()
    expect(api.lookup).toHaveBeenCalledTimes(3)
    await wrapper.get('.operations-lookup-result').findAll('button').find(item => item.text() === '生成单用户分析')!.trigger('click')
    await flushPromises()
    expect(wrapper.getComponent({ name: 'OperationsUserLookup' }).emitted('generate')).toBeTruthy()
    expect(wrapper.getComponent({ name: 'OperationsGenerationDialog' }).props('modelValue')).toBe(true)
    const form = wrapper.get('[role="dialog"]')
    expect(form.get<HTMLInputElement>('input[aria-label="B 站 UID"]').element.value).toBe(uid)
    expect(form.findAll('input[data-calendar-input]').map(field => (field.element as HTMLInputElement).value)).toEqual([scope.startDate, scope.endDate])
    expect([...form.get<HTMLSelectElement>('select[multiple]').element.selectedOptions].map(option => option.value)).toEqual(scope.roomIds)
  })

  it('运营历史首屏按历史条目占位，已确认空列表在刷新期间保留', async () =>
  {
    const first = deferred<OperationsAnalyticsHistoryPage>()
    const reload = deferred<OperationsAnalyticsHistoryPage>()
    api.history.mockReturnValueOnce(first.promise).mockReturnValueOnce(reload.promise)
    const wrapper = mount(OperationsHistoryList, { props: { roomIdentity: (id, room) => ({ name: room?.name ?? id }) },
      global: { plugins: [i18n], stubs: viewStubs } })
    mounted.push(wrapper)
    await flushPromises()
    const skeleton = wrapper.get('[role="status"] .history-list')
    expect(skeleton.findAll('.history-entry')).toHaveLength(3)
    expect(skeleton.find('.history-entry-range').exists()).toBe(true)
    expect(skeleton.find('.operations-room-badge').exists()).toBe(true)
    expect(skeleton.find('.history-entry-meta').exists()).toBe(true)
    expect(skeleton.find('button').exists()).toBe(false)
    first.resolve(noHistory)
    await flushPromises()
    const empty = i18n.global.t('operationsAnalytics.history.empty')
    expect(wrapper.text()).toContain(empty)
    await wrapper.get(`button[aria-label="${i18n.global.t('replay.refresh')}"]`).trigger('click')
    expect(wrapper.text()).toContain(empty)
    expect(wrapper.find('.content-loading').exists()).toBe(false)
    reload.resolve({ ...noHistory, items: [historyItem], total: 1 })
    await flushPromises()
    expect(wrapper.get('.history-entry-open').text()).toContain('月光电台')
  })

  it('用报告期昵称和头像打开个人报告，头像不可用时显示昵称首字', async () =>
  {
    const uid = '9223372036854775807'
    const item = { ...historyItem, query: { ...scope, uid }, userName: '星河听众' }
    api.history.mockResolvedValue({ ...noHistory, total: 2, items: [
      item, { ...item, id: 'unknown', query: { ...scope, uid: '42' }, userName: null },
    ] })
    const wrapper = mount(OperationsHistoryList, { props: { reportType: 'user', roomIdentity: id => ({ name: id }) },
      global: { plugins: [i18n], stubs: viewStubs } })
    mounted.push(wrapper)
    await flushPromises()
    const [named, unknown] = wrapper.findAll('.history-entry-open')
    expect(named!.text()).toContain('星河听众')
    expect(named!.text()).not.toContain(uid)
    expect(named!.find('a, button').exists()).toBe(false)
    const avatar = named!.get('.event-avatar img')
    expect(avatar.attributes('src')).toContain('/api/audience/' + uid + '/avatar')
    await avatar.trigger('error')
    expect(named!.get('.event-avatar').text()).toBe('星')
    expect(unknown!.text()).toContain('昵称未知')
    await named!.trigger('click')
    await unknown!.trigger('click')
    expect(wrapper.emitted('open')).toEqual([[item.id], ['unknown']])
  })

  it('按标签页恢复已应用的条件和页码，从历史详情返回后可以清空', async () =>
  {
    const pagination = defineComponent({ props: ['modelValue'], emits: ['update:modelValue'],
      setup: (props, { emit }) => () => h('button', { onClick: () => emit('update:modelValue', props.modelValue + 1) }, '下一页') })
    api.history.mockImplementation(async (page, type) => type === 'room'
      ? { items: [historyItem], total: 25, pageSize: 24, page } : noHistory)
    api.rooms.mockResolvedValue({ rooms: historyItem.rooms, archivedRoomIds: [], timeZone: 'Asia/Shanghai' })
    api.get.mockResolvedValue({ ...status(historyItem.id, 'Empty'), query: scope })
    const router = createRouter({ history: createMemoryHistory(), routes: [{ path: '/operations-analytics', component: container }] })
    await router.push('/operations-analytics')
    const wrapper = mount(OperationsAnalyticsView, { global: { plugins: [i18n, router], stubs: { ...viewStubs, VPagination: pagination } } })
    mounted.push(wrapper)
    await flushPromises()
    const form = () => wrapper.get('form.history-filters')
    const filters = { startDate: scope.startDate, status: 'Partial' }
    await form().get('input[aria-label="分析开始日期"]').setValue(scope.startDate)
    await form().get('select[aria-label="报表状态"]').setValue('Partial')
    await form().trigger('submit')
    await flushPromises()
    expect(api.history).toHaveBeenLastCalledWith(1, 'room', expect.any(AbortSignal), filters)
    await wrapper.getComponent(pagination).get('button').trigger('click')
    await flushPromises()
    expect(api.history).toHaveBeenLastCalledWith(2, 'room', expect.any(AbortSignal), filters)

    await router.push('/operations-analytics?type=user')
    await flushPromises()
    expect(api.history).toHaveBeenLastCalledWith(1, 'user', expect.any(AbortSignal), {})
    expect(form().get<HTMLInputElement>('input[aria-label="分析开始日期"]').element.value).toBe('')
    await router.push('/operations-analytics')
    await flushPromises()
    await wrapper.get('.history-entry-open').trigger('click')
    await flushPromises()
    expect(router.currentRoute.value.query.report).toBe(historyItem.id)
    await wrapper.findAll('.page-actions button').find(item => item.text() === '历史分析')!.trigger('click')
    await flushPromises()
    expect(api.history).toHaveBeenLastCalledWith(2, 'room', expect.any(AbortSignal), filters)
    expect(form().get<HTMLInputElement>('input[aria-label="分析开始日期"]').element.value).toBe(scope.startDate)
    await form().findAll('button').find(item => item.text() === '清空筛选')!.trigger('click')
    await flushPromises()
    expect(api.history).toHaveBeenLastCalledWith(1, 'room', expect.any(AbortSignal), {})
  })

  it('忽略迟到的昵称搜索并加载下一页，以 UID 区分同名用户和提交筛选', async () =>
  {
    vi.useFakeTimers()
    const stale = deferred<OperationsAnalyticsHistoryFilterOptionsPage>()
    const uids = ['9223372036854775807', '42']
    api.historyFilterOptions.mockImplementation(async (_type, term, page) => {
      if (term === '旧名') { return stale.promise }
      return { items: term ? [{ id: uids[page - 1], name: '星河' }] : [], page, hasMore: Boolean(term) && page === 1 }
    })
    const wrapper = mount(OperationsHistoryList, { props: { reportType: 'user', roomIdentity: id => ({ name: id }) },
      global: { plugins: [i18n], stubs: viewStubs } })
    mounted.push(wrapper)
    const picker = wrapper.getComponent(OperationsHistoryIdentityPicker).getComponent(rooms)
    picker.vm.$emit('update:menu', true)
    await flushPromises()
    expect(api.historyFilterOptions).toHaveBeenLastCalledWith('user', '', 1, expect.any(AbortSignal))
    picker.vm.$emit('update:search', '旧名')
    await vi.advanceTimersByTimeAsync(250)
    const staleSignal = api.historyFilterOptions.mock.lastCall![3] as AbortSignal
    picker.vm.$emit('update:search', '星河')
    await vi.advanceTimersByTimeAsync(250)
    await flushPromises()
    expect(staleSignal.aborted).toBe(true)
    expect(api.historyFilterOptions).toHaveBeenLastCalledWith('user', '星河', 1, expect.any(AbortSignal))
    await picker.findAll('button').find(item => item.text() === '加载更多')!.trigger('click')
    await flushPromises()
    expect(api.historyFilterOptions).toHaveBeenLastCalledWith('user', '星河', 2, expect.any(AbortSignal))
    stale.resolve({ items: [{ id: '7', name: '旧名' }], page: 1, hasMore: false })
    await flushPromises()
    expect(picker.findAll('option').map(item => item.element.value)).toEqual(uids)
    await picker.get('select').setValue(uids)
    await wrapper.get('form.history-filters').trigger('submit')
    await flushPromises()
    expect(api.history).toHaveBeenLastCalledWith(1, 'user', expect.any(AbortSignal), { uids })
    expect(wrapper.text()).toContain('没有符合筛选条件的历史分析')
  })

  it('历史请求将多选 ID 分别编码为查询参数', async () =>
  {
    const { OperationsAnalyticsAPI } = await vi.importActual<typeof import('../src/apis/OperationsAnalyticsAPI')>('../src/apis/OperationsAnalyticsAPI')
    const fetch = vi.fn().mockImplementation(async () => Response.json(noHistory))
    vi.stubGlobal('fetch', fetch)
    const uids = ['9223372036854775807', '42']
    await OperationsAnalyticsAPI.history(2, 'user', undefined, { uids, endDate: scope.endDate, status: 'InProgress' })
    const url = new URL(fetch.mock.lastCall![0])
    expect(url.searchParams.getAll('uids')).toEqual(uids)
    expect(Object.fromEntries(url.searchParams)).toMatchObject({ page: '2', type: 'user', endDate: scope.endDate, status: 'InProgress' })
    await OperationsAnalyticsAPI.historyFilterOptions('user', '月 + 星', 1)
    const options = new URL(fetch.mock.lastCall![0])
    expect(options.pathname).toBe('/api/operations-analytics/reports/filter-options')
    expect(options.searchParams.get('q')).toBe('月 + 星')
  })

  it('确认删除筛选结果最后一页的快照后，沿用原条件回到有效页', async () =>
  {
    const filters = { status: 'Partial' } as const
    const partial = { ...historyItem, status: 'Partial' }
    api.history.mockResolvedValueOnce({ page: 2, pageSize: 24, items: [partial], total: 25 })
      .mockResolvedValueOnce({ page: 2, pageSize: 24, items: [], total: 24 })
      .mockResolvedValueOnce({ page: 1, pageSize: 24, items: [{ ...partial, id: 'remaining' }], total: 24 })
    api.remove.mockResolvedValue(undefined)
    const confirmation = defineComponent({ props: ['modelValue'], emits: ['confirm'],
      setup: (props, { emit }) => () => props.modelValue ? h('button', { onClick: () => emit('confirm') }, '确认删除') : null })
    const wrapper = mount(OperationsHistoryList, { props: { roomIdentity: (id, saved) => ({ name: saved?.name ?? id }),
      initialState: { filters, page: 2, identities: [] } },
      global: { plugins: [i18n], stubs: { ...viewStubs, ConfirmDialog: confirmation, VPagination: true } } })
    mounted.push(wrapper)
    await flushPromises()
    await wrapper.get('button[aria-label^="删除"]').trigger('click')
    expect(api.remove).not.toHaveBeenCalled()
    await wrapper.findAll('button').find(element => element.text() === '确认删除')!.trigger('click')
    await flushPromises()
    expect(api.remove).toHaveBeenCalledWith('previous', expect.any(AbortSignal))
    expect(api.history.mock.calls.map(([page, , , applied]) => [page, applied])).toEqual([[2, filters], [2, filters], [1, filters]])
    await wrapper.get('.history-entry-open').trigger('click')
    expect(wrapper.emitted('open')).toEqual([['remaining']])
  })

  it('替换报表时中止旧报表轮询并忽略迟到响应', async () =>
  {
    vi.useFakeTimers()
    const firstPoll = deferred<OperationsAnalyticsReportStatus>()
    api.create.mockResolvedValueOnce(status('old', 'Running')).mockResolvedValueOnce(status('new', 'Completed'))
    api.get.mockReturnValue(firstPoll.promise)
    const { state } = useMounted(useOperationsAnalytics)
    await state.create(scope)
    await vi.advanceTimersByTimeAsync(1800)
    const call = api.get.mock.calls[0]
    expect(call?.[0]).toBe('old')
    await state.create({ ...scope, roomIds: ['2'] })
    expect(call?.[1].aborted).toBe(true)
    firstPoll.resolve(status('old', 'Completed'))
    await flushPromises()
    expect(state.report.value?.reportId).toBe('new')
  })

  it('重叠百分比使用行房间分母且保留空房间无法计算状态', () =>
  {
    const data = report('overlap', ['1', '2', '3'])
    data.rooms[2]!.metrics.interactionUsers = 0
    const cells = roomOverlapCells(data)
    expect(cells.find(cell => cell.row === 0 && cell.column === 1)?.ratio).toBe(.3)
    expect(cells.find(cell => cell.row === 1 && cell.column === 0)?.ratio).toBe(.375)
    expect(cells.find(cell => cell.row === 2 && cell.column === 0)?.ratio).toBeUndefined()
    expect(cells.find(cell => cell.row === 0 && cell.column === 2)?.users).toBe(0)
  })

  it('完整房间组合用房间 ID 解析头像与昵称', async () =>
  {
    api.combinations.mockResolvedValue({ page: 1, pageSize: 20, total: 1,
      items: [{ roomIds: ['1', '2'], users: 2, observedAmount: 10 }] })
    const roomIdentity = vi.fn((id: string) => ({ name: '主播 ' + id }))
    const wrapper = mount(OperationsRoomCombinations, { props: { report: report('combination'), roomIdentity },
      global: { plugins: [i18n], stubs: { ...viewStubs, VCardText: container, VTable: container } } })
    mounted.push(wrapper)
    await flushPromises()
    expect(roomIdentity.mock.calls).toEqual([['1'], ['2']])
    expect(wrapper.text()).toContain('主播 1')
    expect(wrapper.text()).toContain('主播 2')
  })

  it('用户排行复用直播分析表格和身份控件，复制 UID 与查询入口独立', async () =>
  {
    const uid = '9223372036854775807'
    const writeText = vi.fn().mockResolvedValue(undefined)
    vi.stubGlobal('navigator', { clipboard: { writeText } })
    api.rankings.mockResolvedValue({ page: 1, pageSize: 50, total: 1, percentiles: [], items: [{
      rank: 1, uid, userName: '月光听众', observedAmount: 10, revenueShare: 1, interactionCount: 2, roomCount: 1,
      superChatAmount: 10, giftAmount: 0, guardAmount: 0, rooms: [],
    }] })
    const wrapper = mount(OperationsUserRankings, { props: { report: report('identity', ['1']), roomIdentity: () => ({ name: '月光电台' }) },
      global: { plugins: [i18n], stubs: { ...viewStubs, VSelect: true, VTextField: true, VTable: container, EventAvatar: true } } })
    mounted.push(wrapper)
    await flushPromises()
    expect(wrapper.emitted('value-insights')).toEqual([[undefined], [null]])
    expect(wrapper.getComponent(AnalyticsTable).props()).toMatchObject({ density: 'comfortable', fixedHeader: true })
    const identity = wrapper.getComponent(AnalyticsUserIdentity)
    expect(identity.props()).toMatchObject({ userId: uid, userName: '月光听众', showUid: false })
    expect(identity.get('event-avatar-stub').attributes('sources')).toContain(`/api/audience/${uid}/avatar`)
    expect(identity.get('.analytics-user-action').attributes('aria-label')).toContain(uid)
    await identity.get(`button[aria-label="复制 UID ${uid}"]`).trigger('click')
    await flushPromises()
    expect(writeText).toHaveBeenCalledExactlyOnceWith(uid)
    expect(identity.get('[role="status"]').text()).toBe('已复制 UID')
    expect(wrapper.emitted('user')).toBeUndefined()
    await identity.get('button.analytics-user-action').trigger('click')
    expect(wrapper.emitted('user')).toEqual([[uid]])
  })

  it('剪贴板拒绝访问时显示可选中的完整 UID，关闭后回到复制按钮', async () =>
  {
    const uid = '9007199254740995'
    vi.stubGlobal('navigator', { clipboard: { writeText: vi.fn().mockRejectedValue(new Error('denied')) } })
    const textField = defineComponent({ props: { modelValue: String, readonly: Boolean },
      setup: props => () => h('input', { value: props.modelValue, readonly: props.readonly }) })
    const wrapper = mount(AnalyticsUserIdentity, { props: { userId: uid, userName: '月光听众' }, attachTo: document.body,
      global: { plugins: [i18n], stubs: { ...viewStubs, EventAvatar: true, VDialog: container, VCardText: container, VTextField: textField } } })
    mounted.push(wrapper)
    const copyButton = wrapper.get('button.analytics-user-copy')
    await copyButton.trigger('click')
    await flushPromises()
    const input = wrapper.get('input').element
    expect(input.value).toBe(uid)
    expect(input.readOnly).toBe(true)
    expect(wrapper.text()).toContain('手动复制')
    await wrapper.get('button:not(.analytics-user-copy)').trigger('click')
    expect(wrapper.find('input').exists()).toBe(false)
    expect(document.activeElement).toBe(copyButton.element)
  })

  it('单推人数主值显示分子和分母，零人数没有单推率', async () =>
  {
    const wrapper = mount(OperationsAudience, { props: { report: report('audience'), roomIdentity: id => ({ name: id }) },
      global: { plugins: [i18n, createVuetify()], stubs: { ...viewStubs, VCardText: container, VTable: container,
        OperationsChartCard: true, OperationsRoomCombinations: true } } })
    mounted.push(wrapper)
    const [rate, count] = wrapper.findAll('.summary-grid .card-content')
    expect(rate!.text()).toBe('单推率80%')
    expect(count!.get('.stat-value').text()).toBe('12 / 15')
    const empty = report('empty')
    empty.totals.interactionUsers = 0
    empty.exclusiveUsers = 0
    await wrapper.setProps({ report: empty })
    expect(rate!.get('.stat-value').text()).toBe('—')
    expect(count!.get('.stat-value').text()).toBe('0 / 0')
  })
})
