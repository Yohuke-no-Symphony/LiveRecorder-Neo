import type {AgentConversation} from '@/models/agentChat'
import type {AgentGlobalPrompt, AgentPresetCatalog} from '@/models/agentPrompts'
import {post, put, remove, request} from './APIBase'

const globalPath = 'settings/agent-prompt'
const presetsPath = 'agent/presets'

export const AgentPromptAPI = {
  global: () => request<AgentGlobalPrompt>(globalPath),
  saveGlobal: (text: string) => put<AgentGlobalPrompt>(globalPath, {text}),
  resetGlobal: () => post<AgentGlobalPrompt>(globalPath + '/reset'),
  template: (signal: AbortSignal) => request<{text:string}>(presetsPath + '/template', {signal}),
  presets: () => request<AgentPresetCatalog>(presetsPath),
  create: (name: string, text: string) => post<AgentPresetCatalog>(presetsPath, {name,text}),
  update: (id: string, name: string, text: string) => put<AgentPresetCatalog>(presetsPath + '/' + encodeURIComponent(id), {name,text}),
  delete: (id: string) => remove<AgentPresetCatalog>(presetsPath + '/' + encodeURIComponent(id)),
  selectAccount: (presetId: string | null) => put<AgentPresetCatalog>(presetsPath + '/selection', {presetId}),
  selectConversation: (id: string, presetId: string | null) =>
    put<AgentConversation>('agent/conversations/' + encodeURIComponent(id) + '/preset', {presetId}),
}
