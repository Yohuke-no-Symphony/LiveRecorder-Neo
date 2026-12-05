// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { defineComponent, h, watch } from 'vue'
import { createPinia, setActivePinia } from 'pinia'
import { createVuetify } from 'vuetify'
import { VDataTableServer } from 'vuetify/components/VDataTable'
import { createMemoryHistory, createRouter } from 'vue-router'
import ArchiveSnapshotHistory from '../src/components/archives/ArchiveSnapshotHistory.vue'
import ArchiveSnapshotAudience from '../src/components/archives/ArchiveSnapshotAudience.vue'
import ArchiveVideoSnapshots from '../src/components/archives/ArchiveVideoSnapshots.vue'
import ArchiveCollectionPanel from '../src/components/archives/ArchiveCollectionPanel.vue'
import OperationsReportSources from '../src/components/operationsAnalytics/OperationsReportSources.vue'
import { defaultDataCollectionSettings, validDataCollectionSettings } from '../src/models/dataCollection'
import type { ArchiveSnapshot } from '../src/models/archiveSnapshots'
import type { OperationsAnalyticsReport } from '../src/models/operationsAnalytics'
import { PERMISSIONS } from '../src/models/auth'
import { useAuthStore } from '../src/stores/auth'
import { formatDate } from '../src/utilities/format'
import { i18n } from '../src/plugins/i18n'

const api = vi.hoisted(() => ({ snapshots: vi.fn(), compare: vi.fn(), audience: vi.fn(), videos: vi.fn(), video: vi.fn(), comments: vi.fn(),
  collection: vi.fn(), setCollection: vi.fn(), refresh: vi.fn() }))
const operationsApi = vi.hoisted(() => ({ sources: vi.fn() }))
vi.mock('../src/apis/ArchiveSnapshotsAPI', () => ({ ArchiveSnapshotsAPI: api }))
vi.mock('../src/apis/OperationsAnalyticsAPI', () => ({ OperationsAnalyticsAPI: operationsApi }))
const mounted: VueWrapper[] = []
const container = { template: '<div><slot /></div>' }
const field = {
  props: ['modelValue', 'label'], emits: ['update:modelValue'],
  template: '<label>{{ label }}<input :value="modelValue" :aria-label="label" @input="$emit(\'update:modelValue\', $event.target.value)" /></label>',
}
const select = {
  props: ['modelValue', 'items', 'label'], emits: ['update:modelValue'],
  template: '<label>{{ label }}<select :value="modelValue" :aria-label="label" @change="$emit(\'update:modelValue\', $event.target.value)"><option v-for="item in items" :value="item.value">{{ item.title }}</option></select></label>',
}
const dialog = defineComponent({
  props: { modelValue: Boolean },
  emits: ['update:modelValue', 'after-leave'],
  setup(props, { emit, slots }) {
    watch(() => props.modelValue, (opened, wasOpen) => {
      if (!opened && wasOpen) { emit('after-leave') }
    }, { flush: 'post' })
    return () => props.modelValue ? h('div', {
      role: 'dialog',
      onKeydown: (event: KeyboardEvent) => {
        if (event.key === 'Escape') { emit('update:modelValue', false) }
      },
    }, slots.default?.()) : null
  },
})
const stubs = {
  VCard: container, VCardText: container, VDialog: dialog, VTable: container, VAlert: { template: '<div><slot /><slot name="append" /></div>' },
  EChartSurface: true, VProgressLinear: true,
  VMenu: { template: '<div><slot name="activator" :props="{}" /><slot /></div>' }, VList: container,
  VListItem: { props: ['title', 'disabled'], template: '<button :disabled="disabled">{{ title }}</button>' },
  UserAvatar: true, VIcon: true, EventAvatar: true, VTextField: field, VDateInput: {
    props: ['modelValue', 'label'], emits: ['update:modelValue'],
    template: '<input :aria-label="label" @input="$emit(\'update:modelValue\', new Date($event.target.value + \'T00:00:00\'))" />',
  }, VSelect: select, VTabs: container,
  VTab: { props: ['to'], template: '<a :href="to"><slot /></a>' },
  VBtn: { props: ['disabled', 'type'], template: '<button :disabled="disabled" :type="type || \'button\'"><slot /></button>' },
  VSwitch: { props: ['modelValue', 'label', 'disabled'], emits: ['update:modelValue'],
    template: '<label>{{ label }}<input type="checkbox" :aria-label="label" :checked="modelValue" :disabled="disabled" @change="$emit(\'update:modelValue\', $event.target.checked)" /></label>' },
}
const observations: ArchiveSnapshot[] = [
  { id: 'older', observedAtUtc: '2026-12-01T00:00:00Z', status: 'Complete', metrics: { followers: 0, likes: null }, coverage: 0 },
  { id: 'newer', observedAtUtc: '2026-12-02T00:00:00Z', status: 'Partial', metrics: { followers: 2, likes: 0 }, coverage: .5 },
]
function authorize(permissions: string[])
{
  const auth = useAuthStore()
  auth.user = { id: 'operator', email: '', displayName: '', role: 'User', status: 'Active', permissions }
  return auth
}
function mountAudience(kind: 'guards' | 'medals')
{
  vi.stubGlobal('matchMedia', () => ({ matches: false, addEventListener() {}, removeEventListener() {} }))
  vi.stubGlobal('ResizeObserver', class { observe() {} unobserve() {} disconnect() {} })
  const wrapper = mount(ArchiveSnapshotAudience, { props: { streamerId: 'streamer', snapshotId: 'snap', kind },
    global: { plugins: [i18n, createVuetify({ components: { VDataTableServer } })], stubs: { ...stubs, VTable: false, EventAvatar: false } } })
  mounted.push(wrapper)
  return wrapper
}
beforeEach(() =>
{
  vi.resetAllMocks()
  setActivePinia(createPinia())
  i18n.global.locale.value = 'zh-CN'
  authorize([PERMISSIONS.viewLiveArchives, PERMISSIONS.manageArchiveCollection])
  api.snapshots.mockResolvedValue({ items: observations, page: 1, pageSize: 20, total: 2, nextPage: null })
  api.audience.mockResolvedValue({ items: [], page: 1, pageSize: 20, total: 0 })
  api.collection.mockResolvedValue({ enabled: false, jobs: [] })
  api.videos.mockResolvedValue({ items: [], page: 1, pageSize: 20, total: 0, status: 'Complete' })
  api.video.mockResolvedValue(undefined)
})
afterEach(() => { mounted.splice(0).forEach(wrapper => wrapper.unmount()); vi.unstubAllGlobals(); i18n.global.locale.value = 'zh-CN' })

describe('主播历史快照', () =>
{
  it('时序保留零值、缺失值和覆盖率，图表不跨缺失观测连线', async () =>
  {
    const wrapper = mount(ArchiveSnapshotHistory, { props: { streamerId: 'streamer', kind: 'followers' }, global: { plugins: [i18n], stubs } })
    mounted.push(wrapper)
    await flushPromises()
    expect(api.snapshots).toHaveBeenCalledWith('streamer', { kind: 'followers', bvid: undefined, page: 1 }, expect.any(AbortSignal))
    expect(wrapper.findAll('tbody tr')[0]!.findAll('th,td').map(cell => cell.text())).toEqual([formatDate(observations[0]!.observedAtUtc), '完整', '0', '—', '0%'])
    expect(wrapper.text()).toContain('50%')
    const chart = wrapper.getComponent({ name: 'EChartSurface' }).props('option')
    expect(chart.series[0].connectNulls).toBe(false)
    expect(chart.series[0].data).toEqual([[Date.parse(observations[0]!.observedAtUtc), 0], [Date.parse(observations[1]!.observedAtUtc), 2]])
    await wrapper.get('select[aria-label="指标"]').setValue('likes')
    expect(wrapper.getComponent({ name: 'EChartSurface' }).props('option').series[0].data[0][1]).toBeNull()
  })
  it('投稿的每个指标同时显示独立图表，日期筛选更新所有图表', async () =>
  {
    const newer = { ...observations[1]!, metrics: { views: 1625, likes: 423, coins: 60, favorites: 49, replies: 12 } }
    const older = { ...observations[0]!, metrics: { views: 1500, likes: 0, coins: null, favorites: 40, replies: 10 } }
    api.snapshots
      .mockResolvedValueOnce({ items: [newer, older], page: 1, pageSize: 20, total: 2 })
      .mockResolvedValueOnce({ items: [newer], page: 1, pageSize: 20, total: 1 })
    const wrapper = mount(ArchiveSnapshotHistory, { props: { streamerId: 'streamer', kind: 'videos', bvid: 'BV1Kpkqz3EZi', embedded: true },
      global: { plugins: [i18n], stubs } })
    mounted.push(wrapper)
    await flushPromises()

    expect(wrapper.find('select[aria-label="指标"]').exists()).toBe(false)
    const grid = wrapper.get('.video-metric-charts')
    expect(grid.findAll('h3').map(heading => heading.text())).toEqual(['播放量', '点赞', '投币', '收藏', '评论'])
    const olderTime = Date.parse(older.observedAtUtc)
    const newerTime = Date.parse(newer.observedAtUtc)
    const series = () => wrapper.findAllComponents({ name: 'EChartSurface' }).map(chart => chart.props('option').series[0])
    expect(series().map(item => item.data)).toEqual([
      [[olderTime, 1500], [newerTime, 1625]], [[olderTime, 0], [newerTime, 423]], [[olderTime, null], [newerTime, 60]],
      [[olderTime, 40], [newerTime, 49]], [[olderTime, 10], [newerTime, 12]],
    ])
    expect(series().every(item => item.connectNulls === false)).toBe(true)

    await wrapper.get('input[aria-label="起始日期"]').setValue('2026-12-02')
    await wrapper.get('form').trigger('submit')
    await flushPromises()

    expect(api.snapshots).toHaveBeenLastCalledWith('streamer', {
      kind: 'videos', bvid: 'BV1Kpkqz3EZi', fromUtc: new Date(2026, 11, 2).toISOString(), toUtc: undefined, page: 1,
    }, expect.any(AbortSignal))
    expect(series().map(item => item.data)).toEqual([1625, 423, 60, 49, 12].map(value => [[newerTime, value]]))
  })
  it('大航海默认显示在舰总人数，筛选后保留手选指标', async () =>
  {
    const item = { ...observations[0], metrics: { governor: 1, captain: 5, memberCount: 7 } }
    api.snapshots.mockResolvedValue({ items: [item], page: 1, pageSize: 30, total: 1 })
    const wrapper = mount(ArchiveSnapshotHistory, { props: { streamerId: 'streamer', kind: 'guards' }, global: { plugins: [i18n], stubs } })
    mounted.push(wrapper)
    await flushPromises()
    const selectMetric = wrapper.get<HTMLSelectElement>('select[aria-label="指标"]')
    expect(selectMetric.element.selectedOptions[0]?.text).toBe('在舰总人数')
    expect(wrapper.getComponent({ name: 'EChartSurface' }).props('option').series[0].data[0][1]).toBe(7)
    await selectMetric.setValue('captain')
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(selectMetric.element.value).toBe('captain')
    await wrapper.setProps({ streamerId: 'another' })
    await flushPromises()
    expect(wrapper.get<HTMLSelectElement>('select[aria-label="指标"]').element.value).toBe('memberCount')
  })
  it('粉丝牌统计表只显示汇总人数，图表仍可选择各等级人数', async () =>
  {
    const item = { ...observations[0], metrics: { audience: 12, covered: 10, medalHolders: 7, level32: 2, level24: 5 } }
    api.snapshots.mockResolvedValue({ items: [item], page: 1, pageSize: 30, total: 1 })
    const wrapper = mount(ArchiveSnapshotHistory, { props: { streamerId: 'streamer', kind: 'medals' }, global: { plugins: [i18n], stubs } })
    mounted.push(wrapper)
    await flushPromises()
    expect(wrapper.findAll('thead th').map(cell => cell.text())).toEqual(['观测时间', '状态', '观众数', '已覆盖观众', '粉丝牌持有人数', '覆盖率', '观众明细'])
    expect(wrapper.get('tbody tr').findAll('td').map(cell => cell.text())).toEqual(['完整', '12', '10', '7', '0%', '观众明细'])
    await wrapper.get('select[aria-label="指标"]').setValue('level32')
    expect(wrapper.getComponent({ name: 'EChartSurface' }).props('option').series[0].data[0][1]).toBe(2)
  })
  it('两时点比较由服务端返回差值，日期范围按本地日历的半开区间提交', async () =>
  {
    api.compare.mockResolvedValue({ before: observations[0], after: observations[1], delta: { followers: 2, likes: null } })
    const wrapper = mount(ArchiveSnapshotHistory, { props: { streamerId: 'streamer', kind: 'followers' }, global: { plugins: [i18n], stubs } })
    mounted.push(wrapper)
    await flushPromises()
    await wrapper.get('select[aria-label="较早观测"]').setValue('older')
    await wrapper.get('select[aria-label="较晚观测"]').setValue('newer')
    await wrapper.findAll('form')[1]!.trigger('submit')
    await flushPromises()
    expect(api.compare).toHaveBeenCalledWith('streamer', 'followers', 'older', 'newer', undefined, expect.any(AbortSignal))
    await wrapper.get('input[aria-label="起始日期"]').setValue('2026-12-01')
    await wrapper.get('input[aria-label="结束日期"]').setValue('2026-12-02')
    await wrapper.findAll('form')[0]!.trigger('submit')
    await flushPromises()
    expect(api.snapshots).toHaveBeenLastCalledWith('streamer', expect.objectContaining({ fromUtc: new Date(2026, 11, 1).toISOString(), toUtc: new Date(2026, 11, 3).toISOString() }), expect.any(AbortSignal))
  })
  it('没有观众权限时不展示入口也不发明细请求，撤销权限后停止读取', async () =>
  {
    const auth = authorize([])
    const wrapper = mount(ArchiveSnapshotHistory, { props: { streamerId: 'streamer', kind: 'guards' }, global: { plugins: [i18n], stubs } })
    const audience = mountAudience('guards')
    mounted.push(wrapper)
    await flushPromises()
    expect(wrapper.text()).not.toContain('观众明细')
    expect(api.audience).not.toHaveBeenCalled()
    auth.user!.permissions.push(PERMISSIONS.viewLiveArchives)
    await flushPromises()
    expect(api.audience).toHaveBeenCalledTimes(1)
    const signal = api.audience.mock.calls[0]![3] as AbortSignal
    auth.user!.permissions = []
    await flushPromises()
    expect(signal.aborted).toBe(true)
    expect(audience.text()).toBe('')
  })
  it.each(['guards', 'medals'] as const)('%s 使用观众昵称和头像，历史头像可按完整 UID 补取', async kind =>
  {
    const uid = '9007199254740993'
    const avatar = 'https://i0.hdslb.com/bfs/face/guard.jpg'
    api.audience.mockResolvedValue({ items: [
      { uid, userName: '舰长甲', avatarUrl: avatar, guardLevel: 3, accompanyDays: 0, medalLevel: 32 },
      { uid: '42', userName: '提督乙', guardLevel: 2 },
    ], total: 2, page: 1, pageSize: 30 })
    const wrapper = mountAudience(kind)
    expect(wrapper.findAll('[aria-busy="true"] tbody tr[aria-hidden="true"]')).toHaveLength(5)
    await flushPromises()
    expect(wrapper.get('thead th').text()).toBe('观众')
    expect(wrapper.text()).not.toContain('UID')
    expect(wrapper.text()).not.toContain(uid)
    expect(wrapper.find('.analytics-user-copy').exists()).toBe(false)
    const [captain, admiral] = wrapper.findAll('tbody tr')
    if (kind === 'medals') {
      expect(captain!.get('td').text()).toBe('32')
      expect(admiral!.get('td').text()).toBe('—')
    }
    expect(captain!.get('a').text()).toBe('舰长甲')
    expect(captain!.get('a').attributes('href')).toBe(`https://space.bilibili.com/${uid}`)
    expect(captain!.get('img').attributes('src')).toBe(avatar)
    await captain!.get('img').trigger('error')
    expect(captain!.get('img').attributes('src')).toMatch(new RegExp(`/api/audience/${uid}/avatar$`))
    expect(admiral!.get('img').attributes('src')).toMatch(/\/api\/audience\/42\/avatar$/)
    await admiral!.get('img').trigger('error')
    expect(admiral!.get('.avatar-initial').text()).toBe('提')
  })
  it.each([
    ['guards', ['userName', 'guardLevel', 'accompanyDays']],
    ['medals', ['userName', 'medalLevel']],
  ] as const)('%s 观众明细翻页保留排序，切换表头从第一页查询', async (kind, keys) =>
  {
    api.audience.mockImplementation(async (_id, _snapshot, { page, pageSize }) => ({
      items: [{ uid: '42', userName: '观众甲', guardLevel: 3, medalLevel: 8, accompanyDays: 2 }],
      page, total: 75, pageSize, nextPage: pageSize > 0 && page * pageSize < 75 ? page + 1 : null,
    }))
    const wrapper = mountAudience(kind)
    await flushPromises()
    const columns = wrapper.findAll('thead th')
    expect(columns).toHaveLength(keys.length)
    const sizeSelect = wrapper.get('.v-data-table-footer select')
    expect(sizeSelect.findAll('option').map(option => option.element.value)).toEqual(['10', '25', '50', '100', '-1'])
    expect(api.audience.mock.lastCall?.[2]).toMatchObject({ page: 1, pageSize: 10 })
    for (const [index, key] of keys.entries()) {
      await columns[index]!.trigger('click')
      await flushPromises()
      expect(api.audience.mock.lastCall?.[2]).toMatchObject({ kind, page: 1, sortBy: key, sortOrder: 'asc' })
      expect(columns[index]!.attributes('aria-sort')).toBe('ascending')
      await wrapper.get('.v-pagination__next button').trigger('click')
      await flushPromises()
      expect(api.audience.mock.lastCall?.[2]).toMatchObject({ page: 2, sortBy: key, sortOrder: 'asc' })
      await columns[index]!.trigger('keydown', { key: 'Enter' })
      await flushPromises()
      expect(api.audience.mock.lastCall?.[2]).toMatchObject({ page: 1, sortBy: key, sortOrder: 'desc' })
      expect(columns[index]!.attributes('aria-sort')).toBe('descending')
    }
    await wrapper.get('.v-pagination__next button').trigger('click')
    await flushPromises()
    for (const size of [25, -1]) {
      await sizeSelect.setValue(String(size))
      await flushPromises()
      expect(api.audience.mock.lastCall?.[2]).toMatchObject({ page: 1, pageSize: size, sortBy: keys.at(-1), sortOrder: 'desc' })
    }
    expect(wrapper.get('.v-pagination__next button').attributes('disabled')).toBeDefined()
  })
  it('投稿详情按需加载楼中楼，撤权后立即隐藏正文并取消明细请求', async () =>
  {
    const auth = useAuthStore()
    const bvid = 'BV1xx411c7mD'
    const base = { uid: '9000000000000001', name: '评论用户', publishedAtUtc: observations[0]!.observedAtUtc, likes: 0 }
    const normal = { text: '[打call]', url: 'https://i0.hdslb.com/bfs/emote/call.png' }
    const exclusive = { text: '[UP_623441612_打call]', url: 'https://i0.hdslb.com/bfs/emote/up-call.png' }
    const invalid = { text: '[缺图]', url: 'https://outside.example/image.png' }
    let finishLoad!: () => void
    api.comments.mockImplementation(async (_streamer: string, _bvid: string, page: number, root?: string) => {
      await new Promise<void>(resolve => { finishLoad = resolve })
      return {
        coverage: 'Complete', archivedCount: 2, archivedReplies: root ? {} : { '100': 1 }, page, pageSize: 1,
        total: root ? 1 : 2, nextPage: !root && page === 1 ? 2 : null,
        items: root ? [{ ...base, name: '', rpid: '101', text: '楼内发言[打call]', replyCount: 0 }] : [{
          ...base, rpid: '100', text: '主楼发言' + normal.text + normal.text + exclusive.text + invalid.text,
          replyCount: 1, emoticons: [normal, exclusive, invalid],
        }],
      }
    })
    const wrapper = mount(ArchiveVideoSnapshots, { props: { streamerId: 'streamer' }, global: {
      plugins: [i18n], stubs: { ...stubs, VSkeletonLoader: true, VTabs: { name: 'VTabs', emits: ['update:modelValue'], template: '<div><slot/></div>' }, ArchiveSnapshotHistory: true },
    } })
    mounted.push(wrapper)
    await wrapper.get('input[aria-label="搜索标题或输入 BV 号"]').setValue(bvid)
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(api.comments).not.toHaveBeenCalled()
    wrapper.getComponent({ name: 'VTabs' }).vm.$emit('update:modelValue', 'comments')
    await flushPromises()
    expect(wrapper.find('.video-comments[aria-busy="true"] .skeleton-block').exists()).toBe(true)
    finishLoad()
    await flushPromises()
    expect(wrapper.find('.video-comments .skeleton-block').exists()).toBe(false)
    expect(wrapper.get('.video-detail-header').findAll('a').map(link => link.text())).toEqual(['指标', '评论'])
    expect(wrapper.text()).toContain('已归档 2 条')
    expect(wrapper.text()).toContain('主楼发言')
    expect(wrapper.get('.video-comments .analytics-user-action').text()).toBe(base.name)
    expect(wrapper.find('.video-comments .analytics-user-copy').exists()).toBe(false)
    const message = wrapper.get('.comment-text')
    const images = message.findAll('img')
    expect(images.map(img => [img.attributes('alt'), img.attributes('src')]))
      .toEqual([normal, normal, exclusive].map(emoticon => [emoticon.text, emoticon.url]))
    expect(message.text()).toContain(invalid.text)
    await images[2]!.trigger('error')
    expect(message.text()).toContain(exclusive.text)
    await wrapper.get('button[aria-expanded="false"]').trigger('click')
    await flushPromises()
    expect(wrapper.find('.thread-replies[aria-busy="true"] .skeleton-block').exists()).toBe(true)
    expect(wrapper.text()).toContain('主楼发言')
    finishLoad()
    await flushPromises()
    expect(api.comments).toHaveBeenLastCalledWith('streamer', bvid, 1, '100', expect.any(AbortSignal))
    expect(wrapper.get('.thread-replies .comment-text').text()).toBe('楼内发言[打call]')
    expect(wrapper.get('.thread-replies .analytics-user-action').text()).toBe('访客')
    expect(wrapper.find('.thread-replies .analytics-user-copy').exists()).toBe(false)
    await wrapper.get('.comment-pagination button:last-child').trigger('click')
    expect(wrapper.get('.video-comments').attributes('aria-busy')).toBe('true')
    expect(wrapper.find('.video-comments .skeleton-block').exists()).toBe(false)
    expect(wrapper.text()).toContain('主楼发言')
    const signal = api.comments.mock.lastCall![4] as AbortSignal
    auth.user!.permissions = []
    await flushPromises()
    expect(signal.aborted).toBe(true)
    finishLoad()
    await flushPromises()
    expect(wrapper.text()).not.toContain('楼内发言')
    expect(wrapper.text()).not.toContain('主楼发言')
    expect(wrapper.findComponent({ name: 'VTabs' }).exists()).toBe(false)
    expect(wrapper.findComponent({ name: 'ArchiveSnapshotHistory' }).exists()).toBe(false)
  })
  it('按 BV 号打开当前页以外的视频并补齐标题', async () =>
  {
    const bvid = 'BV1xx411c7mD'
    api.video.mockResolvedValue({ bvid, title: '当前页以外的视频' })
    const wrapper = mount(ArchiveVideoSnapshots, { props: { streamerId: 'streamer' }, global: { plugins: [i18n], stubs: { ...stubs, ArchiveSnapshotHistory: true } } })
    mounted.push(wrapper)
    await flushPromises()
    await wrapper.get('input[aria-label="搜索标题或输入 BV 号"]').setValue(bvid)
    await wrapper.get('form').trigger('submit')
    expect(wrapper.getComponent({ name: 'ArchiveSnapshotHistory' }).props()).toMatchObject({ bvid, kind: 'videos', streamerId: 'streamer' })
    expect(api.video).toHaveBeenCalledWith('streamer', bvid, expect.any(AbortSignal))
    await flushPromises()
    expect(wrapper.get('[role="dialog"] h2').text()).toBe('当前页以外的视频')
    expect(wrapper.get('.video-detail-header').text()).toContain(bvid)
  })
  it('投稿卡片区分零值和缺失，保留翻页并把选择传给趋势', async () =>
  {
    const recorded = {
      bvid: 'BV1xx411c7mD', title: '已经发布的稿件', publishedAtUtc: '2026-12-01T20:45:00Z',
      coverUrl: 'https://i0.hdslb.com/example.jpg', durationSeconds: 125, latestViews: 0,
    }
    const missing = { bvid: 'BV1xx411c7mE', title: '元数据尚未采集', publishedAtUtc: '2026-12-01T20:30:00Z' }
    api.videos.mockResolvedValueOnce({ items: [recorded, missing], page: 1, pageSize: 2, total: 3, nextPage: 2, status: 'Completed',
      observedAtUtc: '2026-12-03T07:21:00Z', fromUtc: '2026-09-04T07:20:00Z', directoryComplete: true })
      .mockResolvedValueOnce({ items: [{ ...recorded, bvid: 'BV1xx411c7mF', title: '下一页的稿件', durationSeconds: 0 }], page: 2,
        pageSize: 2, total: 3, nextPage: null, status: 'Completed' })
    const wrapper = mount(ArchiveVideoSnapshots, { props: { streamerId: 'streamer' }, attachTo: document.body,
      global: { plugins: [i18n], stubs: { ...stubs, ArchiveSnapshotHistory: true } } })
    mounted.push(wrapper)
    await flushPromises()
    const [first, second] = wrapper.findAll('button[aria-pressed]')
    expect(wrapper.get('.card-header').findAll('time').map(element => element.attributes('datetime')))
      .toEqual(['2026-12-03T07:21:00Z', '2026-09-04T07:20:00Z'])
    expect(wrapper.text()).not.toContain('已完成')
    expect(first!.attributes('type')).toBe('button')
    expect(first!.get('[id="' + first!.attributes('aria-labelledby') + '"]').text()).toBe(recorded.title)
    expect(first!.get('img').attributes()).toMatchObject({ src: recorded.coverUrl, width: '320', height: '180', alt: '' })
    expect(first!.get('time').attributes('datetime')).toBe(recorded.publishedAtUtc)
    expect(first!.get('time').text()).toContain(formatDate(recorded.publishedAtUtc))
    expect(first!.get('.archive-video-duration').text()).toBe('02:05')
    const views = first!.get('.archive-video-cover .archive-video-views')
    expect(views.text()).toBe('0')
    expect(views.find('[icon="mdi-play"]').exists()).toBe(true)
    expect(first!.text()).not.toContain(recorded.bvid)
    const descriptions = first!.attributes('aria-describedby')!.split(' ').map(id => first!.get(`[id="${id}"]`).text())
    expect(descriptions).toContain('累计播放 0')
    expect(second!.find('img').exists()).toBe(false)
    expect(second!.get('.archive-video-duration').text()).toBe('—')
    expect(second!.get('.archive-video-cover .archive-video-views').text()).toBe('—')
    await first!.get('img').trigger('error')
    expect(first!.find('img').exists()).toBe(false)
    await first!.trigger('click')
    expect(first!.attributes('aria-pressed')).toBe('true')
    expect(wrapper.getComponent({ name: 'ArchiveSnapshotHistory' }).props()).toMatchObject({ bvid: recorded.bvid, kind: 'videos' })
    const detail = wrapper.get('[role="dialog"]')
    const labels = detail.attributes('aria-labelledby')!.split(' ').map(id => detail.get(`[id="${id}"]`).text())
    expect(labels).toEqual([recorded.title, recorded.bvid])
    expect(api.video).not.toHaveBeenCalled()
    await wrapper.get('button[aria-label="关闭"]').trigger('click')
    expect(wrapper.find('[role="dialog"]').exists()).toBe(false)
    expect(document.activeElement).toBe(first!.element)
    expect(first!.attributes('aria-pressed')).toBe('false')
    await second!.trigger('click')
    expect(wrapper.getComponent({ name: 'ArchiveSnapshotHistory' }).props('bvid')).toBe(missing.bvid)
    await wrapper.get('[role="dialog"]').trigger('keydown', { key: 'Escape' })
    expect(wrapper.find('[role="dialog"]').exists()).toBe(false)
    expect(document.activeElement).toBe(second!.element)
    await wrapper.get('button[aria-label="' + i18n.global.t('operationsAnalytics.nextPage') + '"]').trigger('click')
    await flushPromises()
    expect(api.videos).toHaveBeenLastCalledWith('streamer', 2, '', expect.any(AbortSignal))
    expect(wrapper.get('button[aria-pressed]').text()).toContain('下一页的稿件')
    expect(wrapper.get('.archive-video-duration').text()).toBe('00:00')
    i18n.global.locale.value = 'en-US'
    await flushPromises()
    expect(wrapper.text()).toContain('Total views 0')
    i18n.global.locale.value = 'ja-JP'
    await flushPromises()
    expect(wrapper.text()).toContain('累計再生数 0')
  })
  it('投稿标题查询从首页开始，翻页保留筛选，清空和切换主播会丢弃旧结果', async () =>
  {
    const initial = { items: [], page: 1, pageSize: 20, total: 0, status: 'Completed' }
    api.videos.mockResolvedValue(initial)
    const wrapper = mount(ArchiveVideoSnapshots, { props: { streamerId: 'first' },
      global: { plugins: [i18n], stubs: { ...stubs, ArchiveSnapshotHistory: true } } })
    mounted.push(wrapper)
    await flushPromises()
    const field = wrapper.get('input[aria-label="搜索标题或输入 BV 号"]')
    api.videos.mockResolvedValueOnce({ ...initial, total: 25, nextPage: 2 })
    await field.setValue('  直播剪辑  ')
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(api.videos).toHaveBeenLastCalledWith('first', 1, '直播剪辑', expect.any(AbortSignal))
    await wrapper.get('button[aria-label="' + i18n.global.t('operationsAnalytics.nextPage') + '"]').trigger('click')
    expect(api.videos).toHaveBeenLastCalledWith('first', 2, '直播剪辑', expect.any(AbortSignal))
    await field.setValue('')
    expect(api.videos).toHaveBeenLastCalledWith('first', 1, '', expect.any(AbortSignal))
    let finish!: (page: typeof initial) => void
    api.videos.mockReturnValueOnce(new Promise(resolve => { finish = resolve }))
    await field.setValue('另一标题')
    await wrapper.get('form').trigger('submit')
    const previous = api.videos.mock.lastCall![3] as AbortSignal
    await wrapper.setProps({ streamerId: 'second' })
    expect(previous.aborted).toBe(true)
    expect((field.element as HTMLInputElement).value).toBe('')
    expect(api.videos).toHaveBeenLastCalledWith('second', 1, '', expect.any(AbortSignal))
    finish({ ...initial, status: 'Partial' })
    await flushPromises()
    expect(wrapper.text()).not.toContain(i18n.global.t('archiveData.states.Partial'))
    await field.setValue('不存在的投稿')
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(wrapper.text()).toContain('没有匹配的投稿')
  })
  it('采集任务弹窗从菜单提交可用类型并刷新状态', async () =>
  {
    api.collection.mockResolvedValue({ enabled: true, jobs: [{ kind: 'VideoDirectory', status: 'Queued' }] })
    const wrapper = mount(ArchiveCollectionPanel, { props: { streamerId: 'streamer', title: '采集任务', titleId: 'task-title' }, global: { plugins: [i18n], stubs } })
    mounted.push(wrapper)
    await flushPromises()
    const buttonByText = (label: string) => wrapper.findAll('button').find(button => button.text() === label)!
    expect(buttonByText('立即采集').attributes('disabled')).toBeUndefined()
    const disabled = buttonByText('粉丝牌')
    expect(disabled.attributes('disabled')).toBeDefined()
    await disabled.trigger('click')
    expect(api.refresh).not.toHaveBeenCalled()
    await buttonByText('投稿视频').trigger('click')
    await flushPromises()
    expect(api.refresh).toHaveBeenCalledWith('streamer', 'videos', expect.any(AbortSignal))
    expect(api.collection).toHaveBeenCalledTimes(2)
    expect(wrapper.get('[role="status"]').text()).toBe('已提交投稿视频采集任务')
    expect(wrapper.findAll('tbody tr')).toHaveLength(1)
    const row = wrapper.get('tr[data-collection-kind="VideoDirectory"]')
    expect(row.get('th').text()).toBe('投稿视频')
    expect(row.text()).toContain('已排队')
    expect(wrapper.findAll('button').map(button => button.text())).not.toContain('投稿视频指标')
  })
  it('全局数据采集校验支持全量视频并拒绝无效间隔', () =>
  {
    const settings = defaultDataCollectionSettings()
    expect(validDataCollectionSettings(settings)).toBe(true)
    expect(validDataCollectionSettings({ ...settings, videoLookbackDays: null })).toBe(true)
    expect(validDataCollectionSettings({ ...settings, guardRecordingIntervalMinutes: 14 })).toBe(false)
    expect(validDataCollectionSettings({ ...settings, videoLookbackDays: 0 })).toBe(false)
    expect(validDataCollectionSettings({ ...settings, requestIntervalSeconds: .1 })).toBe(true)
  })
  it('报表来源链接指向场次档案并保留选区和来源报表', async () =>
  {
    authorize([PERMISSIONS.viewLiveArchives, PERMISSIONS.viewAnalytics, PERMISSIONS.viewOperationsAnalytics])
    const router = createRouter({ history: createMemoryHistory(), routes: [
      { path: '/archives/live/:id', name: 'archive-live-session', component: container }, { path: '/operations-analytics', component: container },
    ] })
    const reportId = 'a'.repeat(32)
    operationsApi.sources.mockResolvedValue({ items: [{ sessionId: 'session', roomId: '1', startedAtUtc: '2026-12-01T00:00:00Z', fromMs: 1000, toMs: 2000 }], total: 1, page: 1, pageSize: 20 })
    await router.push('/operations-analytics?report=' + reportId)
    const wrapper = mount(OperationsReportSources, { props: { report: { reportId, timeZone: 'UTC' } as OperationsAnalyticsReport,
      roomIdentity: () => ({ name: '主播' }) }, global: { plugins: [i18n, router], stubs } })
    mounted.push(wrapper)
    await flushPromises()
    const url = new URL(wrapper.get('a').attributes('href')!, 'https://recorder.test')
    expect(wrapper.get('a').text()).toBe('查看档案')
    expect(url.pathname).toBe('/archives/live/session')
    expect(Object.fromEntries(url.searchParams)).toEqual({ fromMs: '1000', toMs: '2000', sourceReport: reportId })
  })
})
