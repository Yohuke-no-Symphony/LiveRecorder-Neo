export interface AgentPromptPreset {
  id: string
  name: string
  text: string
}

export interface AgentPresetCatalog {
  items: AgentPromptPreset[]
  lastPresetId: string | null
}

export interface AgentGlobalPrompt {
  text: string
  defaultText: string
}

export const AGENT_PROMPT_LIMIT = 32000
export const PRESET_NAME_LIMIT = 80
export const PRESET_COUNT_LIMIT = 50
