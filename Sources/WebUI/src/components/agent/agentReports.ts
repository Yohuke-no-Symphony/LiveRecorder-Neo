import type {AgentArtifact} from '@/models/agentChat'
import {markdownTokens, parseMarkdown, type MarkdownBlock} from './agentMarkdown'
import type {TimelineItem} from './agentTimeline'

type ReportFile = Pick<AgentArtifact, 'id' | 'name' | 'contentType'>
export type ReportItem<A, F> = Exclude<TimelineItem<A>, {kind:'text'}>
  | {kind:'markdown'; key:string; block:MarkdownBlock} | {kind:'report'; key:string; file:F}

export const isHtmlReport = (file: ReportFile) => file.contentType.split(';', 1)[0]?.trim().toLowerCase() === 'text/html'
export const reportElementId = (turnId: string, fileId: string) => 'agent-report-' + turnId + '-' + fileId

export function focusReport(turnId: string, fileId: string)
{
  const card = document.getElementById(reportElementId(turnId, fileId))
  card?.focus({preventScroll:true})
  card?.scrollIntoView({block:'nearest'})
}

function inlineValues(block: MarkdownBlock): string[]
{
  switch (block.kind)
  {
    case 'code': return []
    case 'table': return [...block.head, ...block.rows.flat()]
    case 'ordered':
    case 'list': return block.items
    default: return [block.value]
  }
}

export function reportTimeline<A, F extends ReportFile>(timeline: TimelineItem<A>[], files: readonly F[], finished: boolean): ReportItem<A,F>[]
{
  const result: ReportItem<A,F>[] = []
  const remaining = new Set(files.filter(isHtmlReport))
  function addReport(file: F)
  {
    if (remaining.delete(file)) { result.push({kind:'report', key:'report-' + file.id, file}) }
  }
  for (const item of timeline)
  {
    if (item.kind !== 'text') { result.push(item); continue }
    for (const [index, block] of parseMarkdown(item.text).entries())
    {
      result.push({kind:'markdown', key:item.key + '-' + index, block})
      if (!remaining.size) { continue }
      for (const line of inlineValues(block))
      {
        for (const token of markdownTokens(line, files)) { if (token.kind === 'file') { addReport(token.file) } }
      }
    }
  }
  if (finished) { remaining.forEach(addReport) }
  return result
}
