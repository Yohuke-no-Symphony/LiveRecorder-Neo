// @vitest-environment jsdom
import {afterEach, describe, expect, it, vi} from 'vitest'
import {flushPromises, mount} from '@vue/test-utils'
import {defineComponent} from 'vue'
import ArchiveLiveSessions from '../src/components/archives/ArchiveLiveSessions.vue'
import type {LiveArchiveSession} from '../src/models/liveArchive'
import {i18n} from '../src/plugins/i18n'

const {sessions} = vi.hoisted(() => ({sessions: vi.fn()}))
vi.mock('../src/apis/LiveArchiveAPI', () => ({LiveArchiveAPI: {sessions}}))

function entry(index: number, mediaState: LiveArchiveSession['mediaState']): LiveArchiveSession {
  return {id: `session-${index}`, streamerId: 's1', title: `场次 ${index}`, roomId: 1234, mediaState,
    archiveState: 'Available', startedAtUtc: '2026-11-01T00:00:00Z', endedAtUtc: '2026-11-01T00:02:00Z',
    durationMs: 120000, analysisDurationMs: 90000, hasDanmu: true}
}

const container = {template: '<div><slot /></div>'}
const input = defineComponent({name: 'VTextField', props: ['label', 'modelValue'], emits: ['update:modelValue'],
  template: '<label>{{ label }} <input :aria-label="label" :value="modelValue" @input="$emit(\'update:modelValue\', $event.target.value)" /></label>'})

afterEach(() => { sessions.mockReset() })

describe('直播档案场次', () => {
  it('一张列表显示仅数据、有录像和已清理的场次，并按场次 ID 继续翻页', async () => {
    sessions.mockResolvedValueOnce(Array.from({length: 50}, (_, index) => entry(index, ['None', 'Available', 'Purged'][index % 3] as LiveArchiveSession['mediaState'])))
    sessions.mockResolvedValueOnce([entry(99, 'InTrash')])
    const wrapper = mount(ArchiveLiveSessions, {props: {streamerId: 's1', selectable: true}, global: {plugins: [i18n],
      stubs: {VCard: container, VTable: {template: '<table><slot /></table>'}, VBtn: {template: '<button><slot /></button>'},
        VTextField: input, VDateInput: true, VCardActions: container, VProgressCircular: true, VSkeletonLoader: true}}})
    try {
      await flushPromises()
      expect(wrapper.text()).toContain('仅录数据')
      expect(wrapper.text()).toContain('可回放')
      expect(wrapper.text()).toContain('录像已清理')
      const more = wrapper.findAll('button').find(button => button.text() === '加载更多')
      expect(more).toBeDefined()
      await more!.trigger('click')
      await flushPromises()
      expect(sessions).toHaveBeenLastCalledWith(expect.objectContaining({streamerId: 's1', before: 'session-49'}), expect.any(AbortSignal))
      expect(wrapper.text()).toContain('录像在回收站')
      const selection = wrapper.findAll('button').find(button => button.text() === '场次 99')
      await selection!.trigger('click')
      expect(wrapper.emitted('select')).toEqual([['session-99']])
    } finally { wrapper.unmount() }
  })
})
