// @vitest-environment jsdom
import {beforeEach, expect, it, vi} from 'vitest'
import {flushPromises, mount} from '@vue/test-utils'
import {createPinia, setActivePinia} from 'pinia'
import {createMemoryHistory, createRouter} from 'vue-router'
import ArchiveLiveSessions from '../src/components/archives/ArchiveLiveSessions.vue'
import ArchiveSessionView from '../src/views/ArchiveSessionView.vue'
import type {LiveArchiveSession} from '../src/models/liveArchive'
import {i18n} from '../src/plugins/i18n'
import {useAuthStore} from '../src/stores/auth'

const {sessions, session, trashSessions} = vi.hoisted(() => ({sessions: vi.fn(), session: vi.fn(), trashSessions: vi.fn()}))
vi.mock('../src/apis/LiveArchiveAPI', () => ({LiveArchiveAPI: {sessions, session, trashSessions}}))
function entry(index: number, mediaState: LiveArchiveSession['mediaState']): LiveArchiveSession {
  return {id: `session-${index}`, streamerId: 's1', title: `场次 ${index}`, roomId: 1234, mediaState,
    archiveState: 'Available', startedAtUtc: '2026-11-01T00:00:00Z', endedAtUtc: '2026-11-01T00:02:00Z',
    durationMs: 120000, analysisDurationMs: 90000, hasDanmu: true}
}
const card = {props: ['session', 'selectionMode', 'canSelect', 'selected', 'openInDialog'], emits: ['open', 'toggle'],
  template: `<button class="session-card" :aria-pressed="selected" :data-analysis="openInDialog"
    @click="selectionMode ? canSelect && $emit('toggle') : $emit('open', $event.currentTarget)">{{ session.title }}</button>`}
const box = {template: '<div><slot/></div>'}
const stubs = {VCard: box, VAlert: true, VBtn: {template: '<button><slot/></button>'}, VTextField: true, VDateInput: true,
  VMenu: true, VSpacer: true, VSkeletonLoader: true, ArchiveDateFilter: true, ContentLoading: true, SessionCard: card,
  ArchiveSessionAnalytics: {name: 'ArchiveSessionAnalytics', props: ['sessionId', 'initialRange'], template: '<div class="analysis">{{ sessionId }}</div>'},
  VDialog: {props: ['modelValue'], template: '<div v-if="modelValue"><slot/></div>'}, VCardText: box,
  ConfirmDialog: {props: ['modelValue', 'error'], emits: ['confirm'], template: '<div v-if="modelValue">{{ error }}<button class="confirm" @click="$emit(\'confirm\')">确认</button></div>'}}
beforeEach(() => {
  vi.resetAllMocks()
  setActivePinia(createPinia())
  useAuthStore().user = {id: 'viewer', role: 'User', displayName: '', email: '', status: 'Active', permissions: ['archives.live.view']}
})
it('不同媒体状态使用统一卡片并按末尾游标加载下一页', async () => {
  sessions.mockResolvedValueOnce(Array.from({length: 50}, (_, i) => entry(i, 'None'))).mockResolvedValueOnce([entry(99, 'InTrash')])
  const wrapper = mount(ArchiveLiveSessions, {props: {streamerId: 's1'}, global: {plugins: [i18n], stubs}})
  try {
    await flushPromises()
    expect(wrapper.findAll('.session-card')).toHaveLength(50)
    await wrapper.findAll('button').find(b => b.text() === '加载更多')!.trigger('click')
    await flushPromises()
    expect(sessions).toHaveBeenLastCalledWith(expect.objectContaining({streamerId: 's1', before: 'session-49'}), expect.any(AbortSignal))
    expect(wrapper.findAll('.session-card').at(-1)!.text()).toBe('场次 99')
  } finally { wrapper.unmount() }
})
it('从来源报表打开档案后，点击直播分析才加载该场次及时间选区', async () => {
  const router = createRouter({history: createMemoryHistory(), routes: [{path: '/archives/live/:id', component: box}]})
  const auth = useAuthStore()
  auth.user!.permissions.push('analytics.view')
  session.mockResolvedValue(entry(1, 'None'))
  await router.push('/archives/live/session-1?fromMs=1000&toMs=2000')
  const wrapper = mount(ArchiveSessionView, {global: {plugins: [router, i18n], stubs: {...stubs, ArchiveEventList: true, ArchiveSessionLoading: true}}})
  try {
    await flushPromises()
    expect(wrapper.find('.analysis').exists()).toBe(false)
    await wrapper.get('button[aria-haspopup="dialog"]').trigger('click')
    await flushPromises()
    expect(wrapper.get('.analysis').text()).toBe('session-1')
    expect(wrapper.getComponent({name: 'ArchiveSessionAnalytics'}).props('initialRange')).toEqual({fromMs: 1000, toMs: 2000})
    await router.push('/archives/live/session-2')
    await flushPromises()
    expect(wrapper.find('.analysis').exists()).toBe(false)
  } finally { wrapper.unmount() }
})
it('授权后打开本场分析，多选跳过直播中场次并只重试失败项', async () => {
  const auth = useAuthStore()
  sessions.mockResolvedValue([entry(1, 'None'), entry(2, 'Purged'), {...entry(3, 'Available'), endedAtUtc: null}])
  const wrapper = mount(ArchiveLiveSessions, {props: {streamerId: 's1'}, global: {plugins: [i18n], stubs}})
  try {
    await flushPromises()
    expect(wrapper.get('.session-card').attributes('data-analysis')).toBe('false')
    auth.user!.permissions.push('analytics.view','archives.live.purge')
    await flushPromises()
    await wrapper.get('.session-card').trigger('click')
    await flushPromises()
    expect(wrapper.get('.analysis').text()).toBe('session-1')
    auth.user!.permissions = ['archives.live.view','archives.live.purge']
    await flushPromises()
    expect(wrapper.find('.analysis').exists()).toBe(false)
    const action = (text: string) => wrapper.findAll('button').find(b => b.text() === text)!
    await action('多选').trigger('click')
    await action('全选已加载').trigger('click')
    expect(wrapper.findAll('.session-card[aria-pressed="true"]')).toHaveLength(2)
    trashSessions.mockResolvedValueOnce([{sessionId:'session-1', success:true},{sessionId:'session-2', success:false,error:'重试'}])
    await action('将所选档案移入回收站').trigger('click')
    await wrapper.get('.confirm').trigger('click')
    await flushPromises()
    expect(trashSessions).toHaveBeenCalledWith(['session-1','session-2'])
    expect(wrapper.text()).toContain('重试')
    trashSessions.mockResolvedValueOnce([{sessionId:'session-2', success:true}])
    await wrapper.get('.confirm').trigger('click')
    await flushPromises()
    expect(trashSessions).toHaveBeenLastCalledWith(['session-2'])
    expect(wrapper.findAll('.session-card')).toHaveLength(1)
  } finally { wrapper.unmount() }
})
