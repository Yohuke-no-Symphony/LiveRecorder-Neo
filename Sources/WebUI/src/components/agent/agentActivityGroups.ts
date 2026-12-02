import type {AgentActivity, AgentUserInput} from '@/models/agentChat'
import type {ReportItem} from './agentReports'
import type {TimelineItem} from './agentTimeline'

type ActivitySummary = Pick<AgentActivity, 'name' | 'state' | 'userInput'>
export type ActivityEntry<A = ActivitySummary> = Extract<TimelineItem<A>, {kind:'activity'}>
type ActivityGroup<A> = {kind:'activityGroup'; key:string; items:ActivityEntry<A>[]}
type GroupedItem<A, F> = Exclude<ReportItem<A, F>, {kind:'activity'}> | ActivityGroup<A>
  | {kind:'userInput'; key:string; input:AgentUserInput; state:string}

export function groupAgentActivities<A extends ActivitySummary, F>(timeline: readonly ReportItem<A, F>[]): GroupedItem<A, F>[]
{
  const result: GroupedItem<A, F>[] = []
  let adjacent: ActivityEntry<A>[] | undefined
  for (const item of timeline)
  {
    if (item.kind !== 'activity')
    {
      result.push(item)
      adjacent = undefined
      continue
    }
    if (item.activity.name === 'request_user_input' && item.activity.userInput)
    {
      result.push({kind:'userInput', key:item.key, input:item.activity.userInput, state:item.activity.state})
      adjacent = undefined
      continue
    }
    const needsApproval = item.activity.state === 'AwaitingApproval'
    if (adjacent && !needsApproval)
    {
      adjacent.push(item)
    }
    else
    {
      const items = [item]
      result.push({kind:'activityGroup', key:item.key, items})
      adjacent = needsApproval ? undefined : items
    }
  }
  return result
}

export function agentActivityCategory(name: string)
{
  switch (name)
  {
    case 'list_files':
    case 'read_file': return 'readFiles'
    case 'write_file': return 'writeFiles'
    case 'publish_file': return 'publishFiles'
    case 'run_python': return 'runScripts'
  }
  if (name.startsWith('create_')) { return 'create' }
  return /^(list|read|get|search)_/u.test(name) ? 'readData' : 'other'
}

export function agentToolIcon(name: string): string
{
  if (name === 'run_python') { return 'mdi-console' }
  if (name === 'write_file' || name.startsWith('create_')) { return 'mdi-pencil-outline' }
  if (name === 'publish_file') { return 'mdi-file-export-outline' }
  if (name === 'search_audience') { return 'mdi-account-search-outline' }
  return name.startsWith('list_') ? 'mdi-folder-outline' : 'mdi-book-open-page-variant-outline'
}
