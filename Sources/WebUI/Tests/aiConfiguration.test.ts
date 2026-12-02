// @vitest-environment jsdom
import {afterEach, expect, it, vi} from 'vitest'
import {flushPromises, mount, shallowMount} from '@vue/test-utils'
import {createPinia} from 'pinia'
import {AiSettingsAPI} from '../src/apis/AiSettingsAPI'
import {MediaAPI} from '../src/apis/MediaAPI'
import {i18n} from '../src/plugins/i18n'
import {defaultAiSettings, type ServerSettings} from '../src/models/settings'
import type {AiConfiguration} from '../src/models/aiProviders'
import AiProviderAssignments from '../src/components/common/AiProviderAssignments.vue'
import AiSettingsPanel from '../src/components/common/AiSettingsPanel.vue'
import SettingsView from '../src/views/SettingsView.vue'

function configuration(): AiConfiguration {
  const provider = {id:'p',name:'例',preset:'DeepSeek',apiKey:'',hasApiKey:true,clearApiKey:false,
    baseUrl:'https://api.deepseek.com',defaultModel:'model',models:[{id:'model',reasoningEfforts:['Low','Max']}]}
  return {analytics:defaultAiSettings(),agent:defaultAiSettings(),catalog:{revision:3,providers:[provider],
    analyticsProviderId:'p',analyticsModel:'model',analyticsReasoningEffort:'Low',agentProviderIds:['p'],
    agentDefaultProviderId:'p',agentDefaultModel:'model',agentDefaultReasoningEffort:'Max'}}
}

afterEach(() => {
  history.replaceState({}, '', '/')
  vi.restoreAllMocks()
})

it.each(['ai','providers','agent'])('旧设置链接 %s 在同一 AI 设置页保留两类运行参数，一次保存', async tab => {
  const draft = configuration()
  vi.spyOn(MediaAPI, 'settings').mockResolvedValue({oauthProviders:[],smtp:{}} as unknown as ServerSettings)
  vi.spyOn(MediaAPI, 'settingsPaths').mockResolvedValue({} as Awaited<ReturnType<typeof MediaAPI.settingsPaths>>)
  vi.spyOn(AiSettingsAPI, 'configuration').mockResolvedValue(draft)
  const submit = vi.spyOn(AiSettingsAPI, 'saveConfiguration').mockResolvedValue(draft)
  history.replaceState({}, '', '/admin/settings?tab=' + tab)
  const slots = {template:'<div><slot/></div>'}
  const wrapper = shallowMount(SettingsView, {global:{plugins:[createPinia(),i18n],stubs:{
    VTabs:slots,VTab:slots,VBtn:{template:'<button><slot/></button>'},PageHeader:slots,VSnackbar:true,
  }}})
  try {
    await flushPromises()
    expect(wrapper.text().match(/AI 设置/g)).toHaveLength(1)
    const panels = wrapper.findAllComponents(AiSettingsPanel)
    expect(panels.map(p => p.props('agent'))).toEqual([false,true])
    expect(wrapper.findAllComponents(AiProviderAssignments)).toHaveLength(2)
    panels[1]!.vm.$emit('update:modelValue', {...draft.agent,maxModelRequests:15})
    await wrapper.get('button').trigger('click')
    await flushPromises()
    expect(submit).toHaveBeenCalledTimes(1)
    expect(submit.mock.calls[0]![0]).toMatchObject({agent:{maxModelRequests:15},catalog:{revision:3},analytics:{maxModelRequests:0}})
  } finally { wrapper.unmount() }
})

it('Agent 强度控件仅列出当前模型允许项并保存选中值', async () => {
  const catalog = configuration().catalog
  const wrapper = mount(AiProviderAssignments, {props:{modelValue:catalog,agent:true},global:{plugins:[i18n],stubs:{
    ContentCard:{template:'<div><slot/></div>'},VSelect:{name:'VSelect',props:['label','modelValue','items'],emits:['update:modelValue'],template:'<div/>'},
  }}})
  try {
    const effort = wrapper.findAllComponents({name:'VSelect'}).at(-1)!
    expect(effort.props('modelValue')).toBe('Max')
    expect(effort.props('items')).toEqual([{value:'Low',title:'低'},{value:'Max',title:'最大'}])
    effort.vm.$emit('update:modelValue','Low')
    expect(catalog.agentDefaultReasoningEffort).toBe('Low')
  } finally { wrapper.unmount() }
})
