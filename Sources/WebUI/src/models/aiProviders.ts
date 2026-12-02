import type {AiSettings} from './settings'

export interface AiProviderModel {
  id: string
  reasoningEfforts: string[]
}

export interface AiProviderInstance {
  id: string
  name: string
  preset: string
  baseUrl: string
  apiKey: string
  hasApiKey: boolean
  clearApiKey: boolean
  defaultModel: string
  models: AiProviderModel[]
}

export interface AiProviderCatalog {
  revision: number
  providers: AiProviderInstance[]
  analyticsProviderId: string
  analyticsModel: string
  analyticsReasoningEffort: string
  agentProviderIds: string[]
  agentDefaultProviderId: string
  agentDefaultModel: string
  agentDefaultReasoningEffort: string
}

export function reasoningEfforts(preset: string): string[] {
  if (preset === 'DeepSeek') return ['Default','None','Low','High','Max']
  const levels = ['Default','None','Minimal','Low','Medium','High','XHigh']
  return preset === 'OpenAI' ? levels : [...levels,'Max']
}

export interface AiConfiguration {
  catalog: AiProviderCatalog
  analytics: AiSettings
  agent: AiSettings
}

export function defaultReasoningEfforts(preset: string, model: string): string[] {
  if (preset === 'DeepSeek') return reasoningEfforts(preset)
  if (preset === 'OpenAI' && ['o1','o3','o3-mini','o4-mini','gpt-5','gpt-5-mini','gpt-5-nano'].includes(model)) {
    return ['Default','Low','Medium','High']
  }
  return ['Default']
}
