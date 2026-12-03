// @vitest-environment jsdom
import { flushPromises, mount } from '@vue/test-utils'
import { createVuetify } from 'vuetify'
import { createPinia, setActivePinia } from 'pinia'
import { useAuthStore } from '../src/stores/auth'
import { PERMISSIONS } from '../src/models/auth'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { i18n } from '../src/plugins/i18n'
import { AudienceMedalsAPI } from '../src/apis/AudienceMedalsAPI'
import { CollectionManagementAPI } from '../src/apis/CollectionManagementAPI'
import { defaultAudienceMedalSettings, validAudienceMedalSettings, type AudienceMedalJob, type AudienceMedalSnapshot } from '../src/models/audienceMedals'
import MedalLevelChart from '../src/components/operationsAnalytics/MedalLevelChart.vue'
import MedalDistributionChart from '../src/components/operationsAnalytics/MedalDistributionChart.vue'
import MedalCollectionTaskDialog from '../src/components/operationsAnalytics/MedalCollectionTaskDialog.vue'
import OperationsChartCard from '../src/components/operationsAnalytics/OperationsChartCard.vue'
import OperationsMedalHistory from '../src/components/operationsAnalytics/OperationsMedalHistory.vue'
import OperationsMedalInsights from '../src/components/operationsAnalytics/OperationsMedalInsights.vue'
import MedalChangesTable from '../src/components/operationsAnalytics/MedalChangesTable.vue'
import type { OperationsAnalyticsReport } from '../src/models/operationsAnalytics'

const uid = '9223372036854775807'
const content = { template: '<section><slot name="header-actions"/><slot/><slot name="actions"/></section>' }
const button = { template: '<button><slot/></button>' }
const select = {
  props: ['label','modelValue','items'], emits: ['update:modelValue'],
  template: '<select :aria-label="label" :value="modelValue" @change="$emit(\'update:modelValue\', $event.target.value || null)"><option v-for="item in items" :key="item.value" :value="item.value" :disabled="item.props?.disabled">{{item.title}}</option></select>',
}
const dialog = { props: ['modelValue'], template: '<div v-if="modelValue" role="dialog"><slot/></div>' }
const stubs = { VDialog: dialog, ContentCard: content, VBtn: button, VSelect: select, VTextField: true, VSwitch: true, VDivider: true,
  VAlert: { template: '<div role="alert"><slot/></div>' }, VProgressLinear: true, VPagination: true, OperationsDataTable: true,
  VTooltip: { template: '<slot name="activator" :props="{}"/>' }, VProgressCircular: true, VIcon: true }

function medalJob(values: Partial<AudienceMedalJob> = {}): AudienceMedalJob
{
  return {
    id: 'all', kind: 'All', state: 'Running', accountId: 'valid', workerId: 'offline', total: 15,
    processed: 5, succeeded: 2, hidden: 2, failed: 1, failureReasons: {}, createdAtUtc: '2026-11-01T00:00:00Z',
    stages: [
      { id: 'Preparing', state: 'Completed', progress: 100, metrics: [] },
      { id: 'CollectingMedals', state: 'Running', progress: 33.3, metrics: [{ key: 'processedViewers', unit: 'count', value: 5 }] },
    ],
    ...values,
  }
}

function mockCollectionOptions(): void
{
  vi.spyOn(CollectionManagementAPI, 'accounts').mockResolvedValue([
    { id: 'valid', userName: '有效账号', status: 'Valid' }, { id: 'expired', userName: '旧账号', status: 'Expired' },
  ])
  vi.spyOn(CollectionManagementAPI, 'workers').mockResolvedValue([
    { id: 'offline', name: '夜间采样', isOnline: false, capabilities: { audienceMedalExecutionVersion: 1, guardRosterExecutionVersion: 1, platformCollectionExecutionVersion: 1 } },
    { id: 'online', name: '白天采样', isOnline: true, capabilities: { audienceMedalExecutionVersion: 1, guardRosterExecutionVersion: 1, platformCollectionExecutionVersion: 1 } },
    { id: 'old', name: '旧版分析', isOnline: true, capabilities: { audienceMedalExecutionVersion: 0, guardRosterExecutionVersion: 0, platformCollectionExecutionVersion: 0 } },
  ])
}

beforeEach(() =>
{
  i18n.global.locale.value = 'zh-CN'
  setActivePinia(createPinia())
  useAuthStore().user = { id: 'operator', email: '', displayName: '', role: 'User', status: 'Active', permissions: [
    PERMISSIONS.viewArchiveSnapshots, PERMISSIONS.manageArchiveCollection,
  ] }
})
afterEach(() => vi.restoreAllMocks())

describe('粉丝牌运营分析', () => {
  it('上传后采集默认开启，请求间隔支持 0.1 秒起的小数，观测有效期使用整数', () => {
    const defaults = defaultAudienceMedalSettings()
    expect(defaults.requestIntervalSeconds).toBe(10)
    expect(defaults.collectAfterUpload).toBe(true)
    expect(validAudienceMedalSettings({ ...defaults, collectAfterUpload: false })).toBe(true)
    for (const requestIntervalSeconds of [0.1, 0.25, 0.5, 1, 1.5, 2, 10, 86400]) {
      expect(validAudienceMedalSettings({ ...defaults, requestIntervalSeconds })).toBe(true)
    }
    expect(validAudienceMedalSettings({ ...defaults, refreshAfterDays: 1 })).toBe(true)
    expect(validAudienceMedalSettings({ ...defaults, refreshAfterDays: 365 })).toBe(true)
    for (const invalid of [{ requestIntervalSeconds: 0 }, { requestIntervalSeconds: 0.09 }, { requestIntervalSeconds: 86400.1 },
      { requestIntervalSeconds: NaN }, { requestIntervalSeconds: Infinity },
      { refreshAfterDays: 0 }, { refreshAfterDays: 1.5 }, { refreshAfterDays: 366 }]) {
      expect(validAudienceMedalSettings({ ...defaults, ...invalid })).toBe(false)
    }
  })

  it('等级分组复用报告的样本分母，并保留无牌与未知', () => {
    const sample = { samples: 3, payingSamples: 1, observedAmount: 30, interactions: 9, payingRate: 1 / 3,
      amountPerSample: 10, interactionsPerSample: 3 }
    const view = mount(MedalLevelChart, { props: { groups: [
      { ...sample, kind: 'Level', fromLevel: 11 }, { ...sample, kind: 'NoMedal', fromLevel: null },
      { ...sample, kind: 'Unknown', fromLevel: null }], title: '最高等级', description: '' },
      global: { plugins: [i18n, createVuetify()], stubs: { OperationsChartCard: true } } })
    try {
      const card = view.getComponent(OperationsChartCard)
      expect(card.props('rows')[0]).toEqual(['11–20 级','3','1','33.3%','¥30.00','¥10.00','9','3'])
      expect(card.props('rows').map(row => row[0])).toEqual(['11–20 级', '确认无牌', '未知'])
      expect(card.props('option')!.series).toEqual([expect.objectContaining({ data: [1 / 3, 1 / 3, 1 / 3] })])
    } finally { view.unmount() }
  })

  it('分布图限制显示数量，数据表保留每位主播、完整 UID 与等级人数', () => {
    const streamers = Array.from({ length: 17 }, (_, i) => ({ streamerUid: (BigInt(uid) - BigInt(i)).toString(),
      streamerName: '主播' + i, medalName: '粉丝', scope: 'Unmatched' as const, users: 17 - i, share: (17 - i) / 20,
      levels: [{ fromLevel: 1, users: 17 - i }] }))
    const view = mount(MedalDistributionChart, { props: { streamers }, global: { plugins: [i18n, createVuetify()],
      stubs: { OperationsChartCard: true } } })
    try {
      const card = view.getComponent(OperationsChartCard)
      expect(card.props('rows')).toHaveLength(17)
      expect(card.props('rows')[0]).toEqual(['主播0 · ' + uid, '粉丝', '未匹配到录像', '17', '85%', '1–10 级 17 人'])
      expect((card.props('option')!.series as { data: number[] }[])[0]!.data).toHaveLength(15)
    } finally { view.unmount() }
  })

  it('从 Worker 列表打开指定任务和阶段，并以新账号恢复同一批剩余观众', async () => {
    mockCollectionOptions()
    const paused = medalJob({ id: 'scheduled', kind: 'Scheduled', state: 'Paused', accountId: 'expired',
      error: 'AccountUnavailable', stages: [
        { id: 'Preparing', state: 'Completed', metrics: [] },
        { id: 'CollectingMedals', state: 'Waiting', substate: 'AccountUnavailable', metrics: [] },
      ] })
    const detail = vi.spyOn(AudienceMedalsAPI, 'job').mockResolvedValue({ job: paused, cooldownUntilUtc: null })
    const resumed = { ...paused, state: 'Queued' as const, error: null, accountId: 'valid' }
    const resume = vi.spyOn(AudienceMedalsAPI, 'resume').mockResolvedValue(resumed)
    const view = mount(MedalCollectionTaskDialog, { props: { modelValue: true, jobId: 'scheduled', stageId: 'Preparing' },
      global: { plugins: [i18n], stubs } })
    try {
      await flushPromises()
      expect(detail).toHaveBeenCalledExactlyOnceWith('scheduled', expect.any(AbortSignal))
      expect(view.get('[data-stage-id="Preparing"]').attributes('aria-pressed')).toBe('true')
      expect(view.text()).toContain('旧账号 · ')
      await view.get('[data-stage-id="CollectingMedals"]').trigger('click')
      expect(view.text()).toContain('未记录失败原因（1 人）')
      await view.get('select[aria-label="恢复任务使用的账号"]').setValue('valid')
      await view.findAll('button').find(b => b.text() === '继续剩余观众')!.trigger('click')
      await flushPromises()
      expect(resume).toHaveBeenCalledExactlyOnceWith('scheduled', 'valid')
      expect(view.emitted('changed')).toHaveLength(1)
      expect(view.get('[role="dialog"]').text()).toContain('排队中')
      expect(view.find('select[aria-label="恢复任务使用的账号"]').exists()).toBe(false)
    } finally { view.unmount() }
  })

  it('切换任务会取消旧读取，迟到的回复不会替换当前任务', async () => {
    mockCollectionOptions()
    let respond!: (value: { job: AudienceMedalJob; cooldownUntilUtc: null }) => void
    const detail = vi.spyOn(AudienceMedalsAPI, 'job').mockImplementationOnce(() => new Promise(resolve => { respond = resolve }))
      .mockResolvedValue({ job: medalJob({ id: 'new', kind: 'Report' }), cooldownUntilUtc: null })
    const view = mount(MedalCollectionTaskDialog, { props: { modelValue: true, jobId: 'old' }, global: { plugins: [i18n], stubs } })
    try {
      await view.setProps({ jobId: 'new' })
      await flushPromises()
      expect(detail.mock.calls[0]?.[1]?.aborted).toBe(true)
      respond({ job: medalJob({ id: 'old', kind: 'Scheduled' }), cooldownUntilUtc: null })
      await flushPromises()
      expect(view.get('[role="dialog"]').text()).toContain('报表补采')
      expect(view.text()).not.toContain('定时采集')
    } finally { view.unmount() }
  })

  it('上传后采集详情显示关联场次，未命名时仍可按场次 ID 打开', async () => {
    mockCollectionOptions()
    const job = medalJob({ kind: 'Session', sessionId: 'merged/1', sessionTitle: '晚间直播' })
    vi.spyOn(AudienceMedalsAPI, 'job').mockResolvedValueOnce({ job, cooldownUntilUtc: null })
      .mockResolvedValue({ job: { ...job, id: 'second', sessionId: 'session-2', sessionTitle: null }, cooldownUntilUtc: null })
    const view = mount(MedalCollectionTaskDialog, { props: { modelValue: true, jobId: job.id }, global: { plugins: [i18n], stubs } })
    try {
      await flushPromises()
      expect(view.text()).toContain('上传后自动采集')
      expect(view.get('a[href="/sessions/merged%2F1"]').text()).toContain('晚间直播')
      await view.setProps({ jobId: 'second' })
      await flushPromises()
      expect(view.get('a[href="/sessions/session-2"]').text()).toContain('session-2')
    } finally { view.unmount() }
  })

  it('时间轴默认显示最新记录，拖到两次采集之间时仅显示当时已知的牌子与变化', async () => {
    const snapshots: AudienceMedalSnapshot[] = [1, 2, 5].map((day, index) => ({
      id: 'day-' + day, uid, observedAtUtc: '2026-12-0' + day + 'T00:00:00Z', status: 'Complete',
      medals: [{ targetName: '主播', targetUid: uid, name: '紫桃', level: index + 20, wearing: true }],
      changes: index ? [{ targetUid: uid, kind: 'LevelChanged', previousLevel: index + 19, level: index + 20 }] : [],
    }))
    vi.spyOn(AudienceMedalsAPI, 'timeline').mockResolvedValue(snapshots)
    const read = vi.spyOn(AudienceMedalsAPI, 'observation').mockImplementation(async (_, id) => snapshots.find(s => s.id === id)!)
    const view = mount(OperationsMedalHistory, { props: { uid, timeZone: 'Asia/Shanghai' }, global: { plugins: [i18n], stubs } })
    try {
      await flushPromises()
      expect(view.get('.medal').text()).toBe('紫桃22')
      expect(read).toHaveBeenCalledTimes(1)
      await view.get('[aria-label="收起粉丝牌"]').trigger('click')
      expect(view.get<HTMLElement>('.medal-history').element.style.display).toBe('none')
      await view.get('[aria-label="展开粉丝牌"]').trigger('click')
      expect(view.get<HTMLElement>('.medal-history').element.style.display).not.toBe('none')
      const slider = view.get<HTMLElement>('[role="slider"]')
      slider.element.setPointerCapture = vi.fn()
      vi.spyOn(slider.element, 'getBoundingClientRect').mockReturnValue(new DOMRect(10, 0, 400, 32))
      slider.element.dispatchEvent(new PointerEvent('pointerdown', { pointerId: 1, button: 0, clientX: 410 }))
      slider.element.dispatchEvent(new PointerEvent('pointermove', { pointerId: 1, clientX: 310 }))
      slider.element.dispatchEvent(new PointerEvent('pointerup', { pointerId: 1 }))
      await flushPromises()
      expect(slider.attributes('aria-valuenow')).toBe('2')
      expect(view.get('.timeline-cursor').text()).toContain('12/04')
      expect(view.get('.observation-heading').text()).toContain('12/02')
      expect(view.get('.medal').text()).toBe('紫桃21')
      expect(view.get('.medal-list').text()).toContain('佩戴中')
      expect(view.getComponent(MedalChangesTable).props('changes')).toEqual(snapshots[1]!.changes)
      await slider.trigger('keydown', { key: 'End' })
      await flushPromises()
      expect(view.get('.medal').text()).toBe('紫桃22')
      expect(read).toHaveBeenCalledTimes(2)
    } finally { view.unmount() }
  })

  it('失败时标出上次可用记录的时间，隐藏记录单独展示，同一时间的采集可逐条查看', async () => {
    const old: AudienceMedalSnapshot = { id: 'old', uid, observedAtUtc: '2026-12-01T00:00:00Z', status: 'WornOnly',
      medals: [{ targetUid: uid, targetName: '', name: '小夜', level: 9, wearing: true }], changes: [] }
    const hidden: AudienceMedalSnapshot = { ...old, id: 'hidden', status: 'Hidden', medals: [] }
    const failed: AudienceMedalSnapshot = { ...old, observedAtUtc: '2026-12-06T00:00:00Z', id: 'failed', status: 'Failed', error: 'ApiError', medals: [] }
    vi.spyOn(AudienceMedalsAPI, 'timeline').mockResolvedValue([old, hidden, failed])
    const read = vi.spyOn(AudienceMedalsAPI, 'observation').mockImplementation(async (_, id) => id === failed.id ? failed : old)
    const view = mount(OperationsMedalHistory, { props: { uid, timeZone: 'Asia/Shanghai' }, global: { plugins: [i18n], stubs } })
    try {
      await flushPromises()
      expect(view.text()).toContain('哔哩哔哩接口返回错误')
      expect(view.findAll('.observation-heading').map(row => row.text())).toEqual([
        expect.stringContaining('12/06'), expect.stringContaining('12/01')])
      expect(view.text()).toContain('上次可用记录')
      expect(view.get('.medal').text()).toBe('小夜9')
      const slider = view.get('[role="slider"]')
      await slider.trigger('keydown', { key: 'ArrowLeft' })
      expect(view.text()).toContain('不可见')
      expect(view.find('.medal').exists()).toBe(false)
      await slider.trigger('keydown', { key: 'ArrowLeft' })
      await flushPromises()
      expect(view.get('.medal').text()).toBe('小夜9')
      expect(read).toHaveBeenCalledTimes(2)
    } finally { view.unmount() }
  })

  it('单次观测直接展示，切换观众和快速拖动时丢弃迟到的详情', async () => {
    const base: AudienceMedalSnapshot = { id: 'one', uid, observedAtUtc: '2026-12-01T00:00:00Z', status: 'WornOnly', medals: [], changes: [] }
    const two = { ...base, id: 'two' }
    const three = { ...base, id: 'three' }
    vi.spyOn(AudienceMedalsAPI, 'timeline').mockResolvedValueOnce([base, two, three]).mockResolvedValueOnce([base]).mockResolvedValueOnce([])
    let resolveOld!: (value: AudienceMedalSnapshot) => void
    const read = vi.spyOn(AudienceMedalsAPI, 'observation').mockImplementationOnce(() => new Promise(resolve => { resolveOld = resolve }))
      .mockResolvedValueOnce({ ...two, status: 'Complete' }).mockResolvedValueOnce(base)
    const view = mount(OperationsMedalHistory, { props: { uid, timeZone: 'Asia/Shanghai' }, global: { plugins: [i18n], stubs } })
    try {
      await flushPromises()
      await view.get('[role="slider"]').trigger('keydown', { key: 'ArrowLeft' })
      await flushPromises()
      expect(read.mock.calls[0]![2]!.aborted).toBe(true)
      expect(view.text()).toContain('本次完整牌墙为空')
      await view.setProps({ uid: '123' })
      await flushPromises()
      expect(view.find('[role="slider"]').exists()).toBe(false)
      resolveOld(three)
      await flushPromises()
      expect(view.text()).toContain('未观测到佩戴中的粉丝牌')
      await view.setProps({ uid: '456' })
      await flushPromises()
      expect(view.text()).toContain('尚无该观众的粉丝牌观测')
    } finally { view.unmount() }
  })

  it('报表显示服务器返回的离线等待原因，无需管理员节点权限', async () => {
    vi.spyOn(AudienceMedalsAPI, 'report').mockResolvedValue({ asOfUtc: '2026-11-01T00:00:00Z', totalUsers: 10,
      coveredUsers: 3, staleUsers: 1, streamers: [], streamerLevels: [], highestLevels: [] })
    vi.spyOn(AudienceMedalsAPI, 'reportJob').mockResolvedValue(medalJob({ id: 'r', kind: 'Report', state: 'Queued',
      accountId: undefined, workerId: 'worker-2', waitingForWorker: true, total: 10, processed: 3,
      succeeded: 1, hidden: 0, failed: 2, failureReasons: undefined,
      stages: [{ id: 'Preparing', state: 'Completed', metrics: [] },
        { id: 'CollectingMedals', state: 'Waiting', substate: 'WaitingForWorker', metrics: [] }] }))
    const adminWorkers = vi.spyOn(CollectionManagementAPI, 'workers')
    const adminAccounts = vi.spyOn(CollectionManagementAPI, 'accounts')
    const adminDetails = vi.spyOn(AudienceMedalsAPI, 'job')
    const view = mount(OperationsMedalInsights, { props: {
      report: { reportId: 'report', timeZone: 'Asia/Shanghai' } as OperationsAnalyticsReport,
    }, global: { plugins: [i18n], stubs: { ...stubs, OperationsSummaryCards: true, MedalDistributionChart: true, MedalLevelChart: true } } })
    try {
      await flushPromises()
      expect(view.text()).toContain('指定节点 worker-2')
      expect(view.text()).not.toContain('未记录失败原因')
      expect(view.get('[data-stage-id="CollectingMedals"]').attributes('aria-pressed')).toBe('true')
      expect(view.text()).toContain('等待分析节点上线')
      await view.get('[data-stage-id="Preparing"]').trigger('click')
      expect(view.text()).toContain('指定节点尚不可用')
      expect(view.text()).toContain('补采获取当前牌墙')
      expect(adminWorkers).not.toHaveBeenCalled()
      expect(adminAccounts).not.toHaveBeenCalled()
      expect(adminDetails).not.toHaveBeenCalled()
    } finally { view.unmount() }
  })
})
