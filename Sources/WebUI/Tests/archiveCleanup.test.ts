// @vitest-environment jsdom
import {expect, it, vi} from 'vitest'
import {flushPromises, mount} from '@vue/test-utils'
import {createPinia, setActivePinia} from 'pinia'
import ArchiveCleanupDialog from '../src/components/archives/ArchiveCleanupDialog.vue'
import {useAuthStore} from '../src/stores/auth'
import {i18n} from '../src/plugins/i18n'

const {cleanup} = vi.hoisted(() => ({cleanup: vi.fn()}))
vi.mock('../src/apis/ArchiveSnapshotsAPI', () => ({ArchiveSnapshotsAPI: {cleanup}}))
const stubs = {
  VBtn: {template: '<button><slot/></button>'},
  VDialog: {props: ['modelValue'], template: '<section v-if="modelValue"><slot/></section>'},
  ContentCard: {template: '<article><slot/><slot name="actions"/></article>'},
  VDateInput: {props: ['modelValue'], emits: ['update:modelValue'], template: '<input/>'},
  VRadioGroup: {props: ['modelValue'], emits: ['update:modelValue'], template: '<div><slot/></div>'},
  VRadio: true, VAlert: {template: '<div role="alert"><slot/></div>'},
}

it('按本地日期预览，确认请求校验命中数，数据变化后回到预览；清空也要再次确认', async () => {
  setActivePinia(createPinia())
  const auth = useAuthStore()
  auth.user = {id: 'viewer', displayName: '', email: '', role: 'User', status: 'Active', permissions: ['archives.live.view']}
  const wrapper = mount(ArchiveCleanupDialog, {props: {streamerId: 's1', streamerName: '主播甲', kind: 'guards'}, global: {plugins: [i18n], stubs}})
  try {
    expect(wrapper.find('button').exists()).toBe(false)
    auth.user!.permissions.push('archives.live.purge')
    await flushPromises()
    await wrapper.get('button').trigger('click')
    expect(wrapper.text()).toContain('主播甲')
    await wrapper.get('form').trigger('submit')
    expect(cleanup).not.toHaveBeenCalled()
    wrapper.getComponent(stubs.VDateInput).vm.$emit('update:modelValue', new Date(2026, 11, 3))
    cleanup.mockResolvedValueOnce({count: 3}).mockRejectedValueOnce(Error('数据已变化，请重新预览'))
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    const scope = {kind: 'guards', all: false, beforeUtc: new Date(2026, 11, 3).toISOString()}
    expect(cleanup).toHaveBeenLastCalledWith('s1', {...scope, expectedCount: undefined}, true)
    expect(wrapper.text()).toContain('3 条')
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(cleanup).toHaveBeenLastCalledWith('s1', {...scope, expectedCount: 3}, false)
    expect(wrapper.text()).toContain('重新预览')
    wrapper.getComponent(stubs.VRadioGroup).vm.$emit('update:modelValue', true)
    cleanup.mockResolvedValue({count: 4})
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(cleanup).toHaveBeenLastCalledWith('s1', {kind: 'guards', all: true, beforeUtc: undefined, expectedCount: undefined}, true)
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(wrapper.emitted('cleaned')).toEqual([[]])
    expect(wrapper.find('form').exists()).toBe(false)
  } finally { wrapper.unmount() }
})
