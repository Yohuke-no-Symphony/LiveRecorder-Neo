import type { ECElementEvent, EChartsType } from 'echarts/core'

export type SankeyDataType = 'node' | 'edge'

export interface SankeyFocus
{
  nodeIndices: readonly number[]
  edgeIndices: readonly number[]
}

export type SankeyFocusResolver = (dataType: SankeyDataType, dataIndex: number) => SankeyFocus | undefined

export function bindSankeyFocus(chart: EChartsType, getFocus: () => SankeyFocusResolver | undefined): () => void
{
  let active: { seriesIndex: number; dataType: SankeyDataType; dataIndex: number; focus: SankeyFocus } | undefined

  function emphasize(type: 'highlight' | 'downplay', seriesIndex: number, focus: SankeyFocus): void
  {
    chart.dispatchAction({ type, batch: [
      { seriesIndex, dataType: 'node', dataIndex: focus.nodeIndices },
      { seriesIndex, dataType: 'edge', dataIndex: focus.edgeIndices },
    ], notBlur: true, highlightKey: 'sankey-flow' })
  }

  function clear(): void
  {
    if (!active) { return }
    emphasize('downplay', active.seriesIndex, active.focus)
    chart.dispatchAction({ type: 'hideTip' })
    active = undefined
  }

  function focus(event: ECElementEvent): void
  {
    const { dataType, dataIndex, seriesIndex } = event
    if ((dataType !== 'node' && dataType !== 'edge') || seriesIndex === undefined) { return }
    const next = getFocus()?.(dataType, dataIndex)
    if (!next) { return }

    if (active?.seriesIndex !== seriesIndex || active.dataType !== dataType || active.dataIndex !== dataIndex)
    {
      clear()
      active = { seriesIndex, dataType, dataIndex, focus: next }
      emphasize('highlight', seriesIndex, next)
    }

    if (event.event)
    {
      // A coordinate-only showTip also updates the axis pointer, which hides item tooltips on a Sankey chart.
      chart.dispatchAction({
        type: 'showTip', x: event.event.offsetX, y: event.event.offsetY,
        tooltip: { formatterParams: { dataType, dataIndex } },
      })
    }
  }

  function isTouch(event: ECElementEvent): boolean
  {
    const native = event.event?.event
    return !!event.event?.zrByTouch || !!native && 'pointerType' in native && native.pointerType === 'touch'
  }

  chart.on('mouseover', 'series.sankey', event => { if (!isTouch(event)) { focus(event) } })
  chart.on('mouseout', 'series.sankey', event => { if (!isTouch(event)) { clear() } })
  chart.on('click', 'series.sankey', focus)
  chart.on('globalout', clear)
  chart.getZr().on('click', event => { if (!event.target) { clear() } })
  return clear
}
