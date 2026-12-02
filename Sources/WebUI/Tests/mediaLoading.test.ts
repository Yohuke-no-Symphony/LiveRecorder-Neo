// @vitest-environment jsdom
import {afterEach, beforeEach, expect, it, vi} from 'vitest'
import {flushPromises, mount, type VueWrapper} from '@vue/test-utils'
import {createPinia, disposePinia, type Pinia} from 'pinia'
import {MediaAPI} from '../src/apis/MediaAPI'
import {i18n} from '../src/plugins/i18n'
import LibraryView from '../src/views/LibraryView.vue'
import ClipsView from '../src/views/ClipsView.vue'
import SessionGridLoading from '../src/components/library/SessionGridLoading.vue'
import StreamerGridLoading from '../src/components/library/StreamerGridLoading.vue'
import StreamerCard from '../src/components/library/StreamerCard.vue'
import ClipGridLoading from '../src/components/clips/ClipGridLoading.vue'
import ContentLoadError from '../src/components/common/ContentLoadError.vue'
import EmptyState from '../src/components/common/EmptyState.vue'
import type {BroadcastSession, Clip, Streamer} from '../src/models/media'

let view: VueWrapper
let pinia: Pinia
const stubs = {
  VCard: {template: '<article><slot/></article>'}, VSkeletonLoader: true, VTextField: true, VIcon: true,
  VBtn: {template: '<button><slot/></button>'}, VAlert: {template: '<div><slot/><slot name="append"/></div>'},
  SessionLibrary: true, ClipPreviewDialog: true, ClipShareDialog: true, ConfirmDialog: true,
}

function deferred<T>() {
  let resolve!: (value: T) => void
  let reject!: (reason: Error) => void
  const promise = new Promise<T>((accept, fail) => { resolve = accept; reject = fail })
  return {promise, resolve, reject}
}

beforeEach(() => { pinia = createPinia() })
afterEach(() => {
  view.unmount()
  disposePinia(pinia)
  vi.useRealTimers()
  vi.restoreAllMocks()
})

it('主播与录播分别使用对应卡片骨架，录播失败可以单独重试', async () => {
  const directory = deferred<Streamer[]>()
  const recordings = deferred<BroadcastSession[]>()
  const streamers = vi.spyOn(MediaAPI, 'streamers').mockReturnValue(directory.promise)
  const sessions = vi.spyOn(MediaAPI, 'sessions').mockReturnValueOnce(recordings.promise).mockResolvedValueOnce([])
  view = mount(LibraryView, {global: {plugins: [pinia, i18n], stubs}})
  const grid = view.getComponent(StreamerGridLoading)
  expect(grid.classes()).toContain('streamer-grid')
  expect(grid.findAllComponents(StreamerCard)).toHaveLength(4)
  expect(grid.getComponent(StreamerCard).get('h3').classes()).toContain('text-body-1')
  const skeleton = view.getComponent(SessionGridLoading)
  expect(skeleton.classes()).toContain('media-grid')
  expect(skeleton.find('.session-cover').exists()).toBe(true)
  expect(skeleton.find('.session-info').exists()).toBe(true)
  recordings.reject(new Error('录播读取失败'))
  await flushPromises()
  expect(view.findComponent(StreamerGridLoading).exists()).toBe(true)
  expect(view.findComponent(EmptyState).exists()).toBe(false)
  await view.getComponent(ContentLoadError).get('button').trigger('click')
  await flushPromises()
  expect(view.findComponent(EmptyState).exists()).toBe(true)
  expect(view.findComponent(StreamerGridLoading).exists()).toBe(true)
  expect(sessions).toHaveBeenCalledTimes(2)
  expect(streamers).toHaveBeenCalledTimes(1)
  directory.resolve([])
  await flushPromises()
  expect(view.findComponent(StreamerGridLoading).exists()).toBe(false)
})

it('切片首屏等待显示视频封面与操作栏，空列表在后台慢轮询期间保持可见', async () => {
  vi.useFakeTimers()
  const initial = deferred<Clip[]>()
  const refresh = deferred<Clip[]>()
  const clips = vi.spyOn(MediaAPI, 'clips').mockReturnValueOnce(initial.promise).mockReturnValueOnce(refresh.promise)
  view = mount(ClipsView, {global: {plugins: [pinia, i18n], stubs}})
  const skeleton = view.getComponent(ClipGridLoading)
  expect(skeleton.find('.video-card-cover').exists()).toBe(true)
  expect(skeleton.find('.video-card-actions').exists()).toBe(true)
  expect(view.findComponent(EmptyState).exists()).toBe(false)
  initial.resolve([])
  await flushPromises()
  expect(view.findComponent(EmptyState).exists()).toBe(true)
  await vi.advanceTimersByTimeAsync(10000)
  expect(clips).toHaveBeenCalledTimes(2)
  expect(view.findComponent(ClipGridLoading).exists()).toBe(false)
  expect(view.findComponent(EmptyState).exists()).toBe(true)
  refresh.resolve([])
  await flushPromises()
})
