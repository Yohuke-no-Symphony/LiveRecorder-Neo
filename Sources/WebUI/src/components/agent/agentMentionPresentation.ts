import type {AgentMention} from '@/models/agentChat'

export const mentionIcons = {
  report: 'mdi-file-chart-outline',
  session: 'mdi-video-outline',
  user: 'mdi-account-outline',
  room: 'mdi-microphone-outline',
} as const satisfies Record<AgentMention['kind'], string>
