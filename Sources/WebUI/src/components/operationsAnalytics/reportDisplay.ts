import { useTheme } from 'vuetify'
import { computed } from 'vue'
import type { GridComponentOption, ScrollableLegendComponentOption } from 'echarts'
import { getServerUrl } from '@/apis/ServerURL'
import { i18n } from '@/plugins/i18n'
import { formatNumber } from '@/utilities/format'
import type { OperationsAnalyticsMetrics, OperationsAnalyticsOverlap, OperationsAnalyticsReport } from '@/models/operationsAnalytics'

export interface OperationsRoomIdentity
{
  name: string
  avatarUrl?: string | null
}

export type DataRow = readonly (string | readonly OperationsRoomIdentity[])[]

export function chartRoomTooltipTitle(room: OperationsRoomIdentity)
{
  return { text: room.name, avatarUrl: room.avatarUrl, badge: true }
}

export function chartRoomBadges(rooms: Iterable<readonly [string, OperationsRoomIdentity]>, color: string, background: string)
{
  const rich: Record<string, object> = {
    roomName: { color, backgroundColor: background, borderRadius: 4, padding: [2, 5], lineHeight: 17 },
    roomInitial: { color, backgroundColor: background, borderRadius: 7, align: 'center', width: 14, height: 14, fontSize: 9 },
  }
  const entries = new Map<string, { name: string; avatar: string }>()
  for (const [id, room] of rooms)
  {
    const name = room.name.replace(/[{}\r\n]/g, ' ')
    const url = room.avatarUrl?.startsWith('/api/') ? getServerUrl(room.avatarUrl) : room.avatarUrl
    const icon = 'roomAvatar' + entries.size
    if (url)
    {
      rich[icon] = { backgroundColor: { image: url }, borderRadius: 7, width: 14, height: 14 }
    }
    entries.set(id, { name, avatar: url ? '{' + icon + '| }' : '{roomInitial|' + (Array.from(name)[0] || '·') + '}' })
  }
  return {
    rich,
    format(id: string, limit = 8): string | undefined
    {
      const entry = entries.get(id)
      if (!entry) { return undefined }
      const chars = Array.from(entry.name)
      const name = chars.length > limit ? chars.slice(0, limit).join('') + '…' : entry.name
      return entry.avatar + '{roomName|' + name + '}'
    },
  }
}

export function medalFailureLabel(reason: string): string
{
  const key = 'audienceMedals.failureReasons.' + reason
  return i18n.global.te(key) ? i18n.global.t(key) : i18n.global.t('audienceMedals.failureReasons.Other')
}

export function share(numerator: number, denominator: number): number | undefined
{
  return denominator > 0 ? numerator / denominator : undefined
}

export function formatShare(numerator: number, denominator: number): string
{
  const ratio = share(numerator, denominator)
  return ratio === undefined ? '—' : percent(ratio)
}

export function percent(ratio: number): string
{
  return formatNumber(ratio, { style: 'percent', maximumFractionDigits: 1 })
}

export function reportingDate(value: string, locale: string, short = false): string
{
  const date = new Date(value + 'T00:00:00Z')
  return Number.isNaN(date.getTime()) ? value : new Intl.DateTimeFormat(locale, {
    timeZone: 'UTC', year: short ? undefined : 'numeric', month: '2-digit', day: '2-digit',
  }).format(date)
}

const DAY_MS = 24 * 60 * 60 * 1000

export function reportingDayScale(days: readonly string[], locale: string)
{
  const timestamps = days.map(day => Date.parse(day + 'T00:00:00Z'))
  const singleDate = timestamps.length === 1 ? timestamps[0] : undefined
  const short = days[0]?.slice(0, 4) === days.at(-1)?.slice(0, 4)
  return {
    timestamps,
    axis: {
      type: 'time' as const,
      minInterval: DAY_MS,
      axisLabel: {
        hideOverlap: true, showMinLabel: timestamps.length > 1, showMaxLabel: timestamps.length > 1,
        formatter: (value: number) => value % DAY_MS === 0 && (singleDate === undefined || singleDate === value)
          ? reportingDate(new Date(value).toISOString().slice(0, 10), locale, short) : '',
      },
    },
  }
}

export function reportingTime(value: string | null | undefined, locale: string, timeZone: string): string
{
  if (!value)
  {
    return '—'
  }
  const date = new Date(value)
  if (Number.isNaN(date.getTime()))
  {
    return '—'
  }
  try
  {
    return new Intl.DateTimeFormat(locale, {
      timeZone, year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', hourCycle: 'h23',
    }).format(date)
  }
  catch (error)
  {
    if (error instanceof RangeError)
    {
      return date.toISOString()
    }
    throw error
  }
}

export function hourLabel(hour: number): string
{
  return String(hour).padStart(2, '0') + ':00'
}

export function interactionCount(metrics: OperationsAnalyticsMetrics): number
{
  return metrics.danmuCount + metrics.giftCount + metrics.superChatCount + metrics.guardCount + metrics.redPocketCount
}

export interface OverlapCell
{
  row: number
  column: number
  roomId: string
  otherRoomId: string
  users: number
  rowUsers: number
  ratio?: number
}

export function roomOverlapCells(report: OperationsAnalyticsReport): OverlapCell[]
{
  return overlapCells(report.rooms.map(room => ({ roomId: room.roomId, users: room.metrics.interactionUsers })), report.overlaps)
}

export function overlapCells(rooms: readonly { roomId: string; users: number }[], pairs: readonly OperationsAnalyticsOverlap[],
  includeDiagonal = true): OverlapCell[]
{
  const overlaps = new Map<string, number>()
  for (const pair of pairs)
  {
    overlaps.set(pair.roomId + '/' + pair.otherRoomId, pair.users)
    overlaps.set(pair.otherRoomId + '/' + pair.roomId, pair.users)
  }
  return rooms.flatMap((room, row) => rooms.flatMap(({ roomId: otherRoomId }, column) =>
  {
    if (row === column && !includeDiagonal) { return [] }
    const rowUsers = room.users
    const users = row === column ? rowUsers : overlaps.get(room.roomId + '/' + otherRoomId) ?? 0
    return { row, column, roomId: room.roomId, otherRoomId, users, rowUsers, ratio: share(users, rowUsers) }
  }))
}

export function reportChartGrid(bottom = 12): GridComponentOption
{
  return { left: 12, right: 12, top: 38, bottom, outerBoundsMode: 'same', outerBoundsContain: 'axisLabel' }
}

export function useReportChartStyle()
{
  const theme = useTheme()
  const colors = computed(() => Object.fromEntries(Object.entries(theme.global.current.value.colors)
    .filter((entry): entry is [string, string] => typeof entry[1] === 'string')))
  const palette = computed(() => ['primary', 'info', 'secondary', 'warning', 'success'].map(color => colors.value[color] ?? '#8a91a1'))
  const axes = computed(() => ({
    axisLabel: { color: colors.value['on-surface'] },
    axisLine: { lineStyle: { color: colors.value['surface-variant'] } },
    splitLine: { lineStyle: { color: colors.value['surface-variant'] } },
  }))
  const legend = computed<ScrollableLegendComponentOption>(() => ({
    type: 'scroll', left: 12, right: 12, top: 3, padding: 0, itemGap: 14, itemWidth: 12, itemHeight: 8,
    textStyle: { color: colors.value['on-surface'], fontSize: 12 },
    pageIconColor: colors.value['on-surface'], pageIconInactiveColor: colors.value.secondary,
    pageTextStyle: { color: colors.value['on-surface'] },
  }))
  return { colors, palette, axes, legend }
}
