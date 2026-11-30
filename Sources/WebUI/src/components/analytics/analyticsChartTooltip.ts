import type { TooltipComponentOption } from 'echarts/components'
import { getServerUrl } from '@/apis/ServerURL'
import { safeImageUrl } from '@/utilities/eventPresentation'
import './analyticsChartTooltip.css'

interface TooltipTitlePart
{
  text: string
  avatarUrl?: string | null
  badge?: boolean
}

interface TooltipRow
{
  label: string
  value: string
  share?: string
  color?: string
  emphasized?: boolean
}

export interface AnalyticsChartTooltipContent
{
  title: string | readonly TooltipTitlePart[]
  rows: readonly TooltipRow[]
}

type TooltipOptions = Pick<TooltipComponentOption, 'trigger' | 'axisPointer' | 'triggerOn'>

export function analyticsChartTooltip<T>(formatter: (params: T) => AnalyticsChartTooltipContent | undefined,
                                         options?: TooltipOptions): TooltipComponentOption
{
  return {
    renderMode: 'html', className: 'analytics-chart-tooltip-host', confine: true,
    padding: 0, borderWidth: 0, backgroundColor: 'transparent', shadowBlur: 0, transitionDuration: 0,
    enterable: false, extraCssText: 'font:inherit;',
    ...options,
    formatter: params => {
      const content = formatter(params as T)
      return content ? renderTooltip(content) : ''
    },
  }
}

function renderTooltip(content: AnalyticsChartTooltipContent): HTMLElement
{
  const panel = element('div', 'analytics-chart-tooltip')
  panel.setAttribute('role', 'tooltip')
  const title = element('div', 'analytics-chart-tooltip__title')
  if (typeof content.title === 'string')
  {
    title.textContent = content.title
  }
  else
  {
    for (const part of content.title)
    {
      title.append(part.badge ? roomBadge(part) : element('span', 'analytics-chart-tooltip__title-part', part.text))
    }
  }
  panel.append(title)

  const rows = element('dl', 'analytics-chart-tooltip__rows')
  const shares = content.rows.some(row => row.share !== undefined)
  rows.classList.toggle('has-shares', shares)
  for (const row of content.rows)
  {
    const item = element('div', 'analytics-chart-tooltip__row')
    item.classList.toggle('is-emphasized', row.emphasized === true)
    const label = element('dt', 'analytics-chart-tooltip__label')
    if (row.color)
    {
      const marker = element('span', 'analytics-chart-tooltip__marker')
      marker.style.backgroundColor = row.color
      label.append(marker)
    }
    label.append(element('span', 'analytics-chart-tooltip__name', row.label))
    item.append(label, element('dd', 'analytics-chart-tooltip__value', row.value))
    if (shares)
    {
      item.append(element('dd', 'analytics-chart-tooltip__share', row.share))
    }
    rows.append(item)
  }
  panel.append(rows)
  return panel
}

function roomBadge(part: TooltipTitlePart): HTMLElement
{
  const badge = element('span', 'analytics-chart-tooltip__badge')
  const avatar = element('span', 'analytics-chart-tooltip__avatar', Array.from(part.text.trim())[0] ?? '·')
  avatar.setAttribute('aria-hidden', 'true')
  const url = safeImageUrl(part.avatarUrl)
  if (url)
  {
    const image = document.createElement('img')
    image.alt = ''
    image.addEventListener('error', () => image.remove(), { once: true })
    image.src = url.startsWith('/api/') ? getServerUrl(url) : url
    avatar.append(image)
  }
  badge.append(avatar, element('span', 'analytics-chart-tooltip__title-part', part.text))
  return badge
}

function element(tag: string, className: string, value?: string): HTMLElement
{
  const node = document.createElement(tag)
  node.className = className
  if (value !== undefined) { node.textContent = value }
  return node
}
