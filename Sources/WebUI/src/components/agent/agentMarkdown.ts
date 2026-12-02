export type MarkdownBlock = {kind: 'heading' | 'code' | 'paragraph'; value: string} | {kind: 'list' | 'ordered'; items: string[]}
  | {kind: 'table'; head: string[]; rows: string[][]}
const listItem = /^(\s*)([-*]|\d+[.)])\s+(.+)$/u
const heading = /^#{1,6}\s+(.+)$/u
const tableDivider = /^\s*\|?\s*:?-{3,}:?\s*(\|\s*:?-{3,}:?\s*)*\|?\s*$/u
const cells = (line: string) => line.trim().replace(/^\||\|$/gu, '').split('|').map(cell => cell.trim())

export function parseMarkdown(text: string): MarkdownBlock[]
{
  const lines = text.split(/\r?\n/u)
  const result: MarkdownBlock[] = []
  let i = 0
  while (i < lines.length)
  {
    const line = lines[i++]!
    if (!line.trim()) { continue }
    if (line.startsWith('```'))
    {
      const body = []
      while (i < lines.length && !lines[i]!.startsWith('```')) { body.push(lines[i++]!) }
      i++
      result.push({kind:'code', value:body.join('\n')})
      continue
    }
    const title = heading.exec(line)
    if (title) { result.push({kind:'heading', value:title[1]!}); continue }
    if (line.includes('|') && tableDivider.test(lines[i] ?? ''))
    {
      i++
      const rows: string[][] = []
      while (i < lines.length && lines[i]!.includes('|')) { rows.push(cells(lines[i++]!)) }
      result.push({kind:'table', head:cells(line), rows})
      continue
    }
    const item = listItem.exec(line)
    if (item)
    {
      const ordered = /^\d/u.test(item[2]!)
      const items = [item[3]!]
      while (i < lines.length)
      {
        const next = listItem.exec(lines[i]!)
        if (!next || ordered !== /^\d/u.test(next[2]!)) { break }
        items.push(next[3]!)
        i++
      }
      result.push({kind:ordered ? 'ordered' : 'list', items})
      continue
    }
    const previous = result.at(-1)
    if (previous?.kind === 'paragraph' && lines[i - 2]?.trim()) { previous.value += '\n' + line }
    else { result.push({kind:'paragraph', value:line}) }
  }
  return result
}

type FileLink = {id: string; name: string}
type MarkdownToken<F> = ({kind:'text' | 'code'; label:string}
  | {kind:'file'; label:string; file:F} | {kind:'url'; label:string; url:string}) & {strong?:boolean}

export function markdownTokens<F extends FileLink>(value: string, files: readonly F[]): MarkdownToken<F>[]
{
  const pattern = /\*\*([^*]+)\*\*|`([^`]+)`|!?\[([^\]]*)\]\((?:<([^>\n]+)>|([^\s)]+))\)/gu
  const tokens: MarkdownToken<F>[] = []
  let previous = 0
  for (const match of value.matchAll(pattern))
  {
    if (match.index > previous) { tokens.push({kind:'text', label:value.slice(previous, match.index)}) }
    previous = match.index + match[0].length
    if (match[1])
    {
      for (const child of markdownTokens(match[1], files)) { tokens.push({...child, strong:true}) }
      continue
    }
    if (match[2]) { tokens.push({kind:'code', label:match[2]}); continue }
    const target = match[4] ?? match[5]!
    const label = match[3] || target
    if (/^https?:\/\//iu.test(target)) { tokens.push({kind:'url', label, url:target}); continue }
    let path = target
    try { path = decodeURIComponent(target) } catch { /* A literal percent sign is valid in a filename. */ }
    const file = files.find(item => item.id === path || item.name === path || path.endsWith('/' + item.name))
    if (file) { tokens.push({kind:'file', file, label:match[3] || file.name}) }
    else { tokens.push({kind:'text', label}) }
  }
  if (previous < value.length) { tokens.push({kind:'text', label:value.slice(previous)}) }
  return tokens
}
