import type { SankeyDataType, SankeyFocus } from '@/components/analytics/sankeyFocus'

export interface SankeyContribution
{
  nodes: readonly string[]
  value: number
}

export interface SankeyBranch
{
  node: string
  value: number
  direction: 'incoming' | 'outgoing'
}

export interface SankeyInspection
{
  value: number
  titleNodes: readonly string[]
  sourceValue?: number
  focus: SankeyFocus
  branches: readonly SankeyBranch[]
}

interface IndexedPath
{
  nodeIndices: number[]
  edgeIndices: number[]
  value: number
}

interface PathOccurrence
{
  path: IndexedPath
  position: number
}

export function buildSankeyPathIndex(contributions: readonly SankeyContribution[])
{
  const nodes: { key: string; value: number; paths: PathOccurrence[] }[] = []
  const links: { source: string; target: string; sourceIndex: number; value: number; paths: PathOccurrence[] }[] = []
  const nodeIndices = new Map<string, number>()
  const edgeIndices = new Map<string, number>()

  for (const contribution of contributions)
  {
    if (!Number.isFinite(contribution.value) || contribution.value <= 0 || contribution.nodes.length < 2)
    {
      continue
    }

    const path: IndexedPath = { nodeIndices: [], edgeIndices: [], value: contribution.value }
    for (const [position, key] of contribution.nodes.entries())
    {
      let index = nodeIndices.get(key)
      if (index === undefined)
      {
        index = nodes.length
        nodeIndices.set(key, index)
        nodes.push({ key, value: 0, paths: [] })
      }
      path.nodeIndices.push(index)
      const node = nodes[index]!
      node.value += contribution.value
      node.paths.push({ path, position })

      const target = contribution.nodes[position + 1]
      if (target === undefined) { continue }
      const edgeKey = JSON.stringify([key, target])
      let edgeIndex = edgeIndices.get(edgeKey)
      if (edgeIndex === undefined)
      {
        edgeIndex = links.length
        edgeIndices.set(edgeKey, edgeIndex)
        links.push({ source: key, target, sourceIndex: index, value: 0, paths: [] })
      }
      path.edgeIndices.push(edgeIndex)
      const link = links[edgeIndex]!
      link.value += contribution.value
      link.paths.push({ path, position })
    }
  }

  function inspect(dataType: SankeyDataType, index: number): SankeyInspection | undefined
  {
    const node = dataType === 'node' ? nodes[index] : undefined
    const link = dataType === 'edge' ? links[index] : undefined
    const item = node ?? link
    if (!item) { return undefined }

    const selectedNodes = new Set<number>()
    const selectedEdges = new Set<number>()
    const incoming = new Map<number, number>()
    const outgoing = new Map<number, number>()
    for (const { path, position } of item.paths)
    {
      path.nodeIndices.forEach(nodeIndex => selectedNodes.add(nodeIndex))
      path.edgeIndices.forEach(edgeIndex => selectedEdges.add(edgeIndex))
      const upstream = path.nodeIndices[position - 1]
      const downstream = path.nodeIndices[position + (link ? 2 : 1)]
      if (upstream !== undefined) { incoming.set(upstream, (incoming.get(upstream) ?? 0) + path.value) }
      if (downstream !== undefined) { outgoing.set(downstream, (outgoing.get(downstream) ?? 0) + path.value) }
    }

    return {
      value: item.value,
      titleNodes: link ? [link.source, link.target] : [node!.key],
      sourceValue: link ? nodes[link.sourceIndex]!.value : undefined,
      focus: { nodeIndices: [...selectedNodes], edgeIndices: [...selectedEdges] },
      branches: [
        ...[...incoming].map(([index, value]) => ({ node: nodes[index]!.key, value, direction: 'incoming' as const })),
        ...[...outgoing].map(([index, value]) => ({ node: nodes[index]!.key, value, direction: 'outgoing' as const })),
      ],
    }
  }

  return {
    nodes: nodes.map(({ key }) => key),
    links: links.map(({ source, target, value }) => ({ source, target, value })),
    nodeValue: (key: string) => nodes[nodeIndices.get(key) ?? -1]?.value ?? 0,
    inspect,
  }
}
