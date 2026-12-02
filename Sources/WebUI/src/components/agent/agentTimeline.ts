import type {AgentMention} from '@/models/agentChat'

interface PositionedActivity { id?: string; draftOffset?: number }
interface TimelineTurn<A extends PositionedActivity>
{
  draft: string
  guidance: readonly string[]
  guidanceOffsets?: readonly number[]
  guidanceActivityCounts?: readonly number[]
  guidanceMentions?: readonly AgentMention[][]
  activities: readonly A[]
}

type Event<A> = {kind:'activity'; key:string; activity:A} | {kind:'guidance'; key:string; text:string; mentions?:AgentMention[]}
export type TimelineItem<A> = Event<A> | {kind:'text'; key:string; text:string}

export function agentTimeline<A extends PositionedActivity>(turn: TimelineTurn<A>): TimelineItem<A>[]
{
  const draft = turn.draft ?? ''
  const offset = (value: number) => Math.min(draft.length, Math.max(0, value))
  const events: {offset:number; order:number; item:Event<A>}[] = []
  turn.activities.forEach((activity, index) => {
    // Even positions are gaps for guidance. Each activity follows its own gap.
    events.push({offset:offset(activity.draftOffset ?? 0), order:index * 2 + 1,
      item:{kind:'activity',key:'activity-' + (activity.id ?? index),activity}})
  })
  let knownCount = 0
  let knownOffset = 0
  turn.guidance.forEach((text, index) => {
    const count = turn.guidanceActivityCounts?.[index]
    if (count !== undefined && Number.isInteger(count) && count >= 0 && count <= turn.activities.length)
    {
      knownCount = Math.max(knownCount, count)
    }
    // Older turns did not timestamp individual guidance. Keep its earliest evidenced position stable as new events arrive.
    knownOffset = offset(turn.guidanceOffsets?.[index] ?? Math.max(knownOffset, turn.activities[knownCount - 1]?.draftOffset ?? 0))
    events.push({offset:knownOffset, order:knownCount * 2,
      item:{kind:'guidance',key:'guidance-' + index,text,mentions:turn.guidanceMentions?.[index]}})
  })
  events.sort((left, right) => left.offset - right.offset || left.order - right.order)
  const result: TimelineItem<A>[] = []
  let from = 0
  for (const event of events)
  {
    if (event.offset > from) { result.push({kind:'text',key:'text-' + from,text:draft.slice(from,event.offset)}) }
    result.push(event.item)
    from = event.offset
  }
  if (from < draft.length) { result.push({kind:'text',key:'text-' + from,text:draft.slice(from)}) }
  return result
}
