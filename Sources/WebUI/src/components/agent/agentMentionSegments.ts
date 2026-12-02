import type {AgentMention} from '@/models/agentChat'

export interface AgentMessageSegment
{
  text: string
  mention?: AgentMention
}

export function messageSegments(text: string, mentions: readonly AgentMention[] = []): AgentMessageSegment[]
{
  const segments: AgentMessageSegment[] = []
  let end = 0
  for (const mention of mentions)
  {
    if (!Number.isInteger(mention.start) || !Number.isInteger(mention.length) || mention.start < end ||
        mention.length < 2 || mention.start + mention.length > text.length || text[mention.start] !== '@' ||
        !['user','room'].includes(mention.kind) || !/^\d{1,24}$/u.test(mention.id)) { continue }
    if (mention.start > end) { segments.push({text:text.slice(end, mention.start)}) }
    end = mention.start + mention.length
    segments.push({text:text.slice(mention.start, end), mention})
  }
  if (end < text.length) { segments.push({text:text.slice(end)}) }
  return segments
}
