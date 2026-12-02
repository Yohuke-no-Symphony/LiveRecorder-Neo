import { post, put, request } from './APIBase'
import type { AiSettings } from '@/models/settings'

import type { AiConfiguration, AiProviderCatalog, AiProviderInstance } from '@/models/aiProviders'

export const AiSettingsAPI = {
  configuration: () => request<AiConfiguration>('settings/ai-configuration'),
  saveConfiguration: (value: AiConfiguration) => put<AiConfiguration>('settings/ai-configuration', value),
  testConfiguration: (role: 'analytics' | 'agent', value: AiConfiguration) =>
    post<{success: boolean; promptTokens: number | null; completionTokens: number | null}>(`settings/ai-configuration/test/${role}`, value),
  providers: () => request<AiProviderCatalog>('settings/model-providers'),
  saveProviders: (catalog: AiProviderCatalog) => put<AiProviderCatalog>('settings/model-providers', catalog),
  discoverModels: (provider: AiProviderInstance) => post<{models: string[]}>('settings/model-providers/models', provider),
  agent: () => request<AiSettings>('settings/agent'),
  saveAgent: (settings: AiSettings) => put<void>('settings/agent', settings),
  testAgent: (settings: AiSettings) => post<{ success: boolean; promptTokens: number | null; completionTokens: number | null }>('settings/agent/test', settings),
  test: (settings: AiSettings) => post<{ success: boolean; promptTokens: number | null; completionTokens: number | null }>('settings/ai/test', settings),
}
