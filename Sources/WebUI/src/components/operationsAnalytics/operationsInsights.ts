import type { OperationsAnalyticsCohort, OperationsAnalyticsReport, OperationsAnalyticsReportDay } from '@/models/operationsAnalytics'

interface RoomValueBreakdown
{
  roomId: string
  observedRevenue: number
  revenueByCohort: Record<OperationsAnalyticsCohort, number>
}

export function buildOperationsInsights(report: OperationsAnalyticsReport)
{
  const rooms = new Map(report.rooms.map(room => [room.roomId, {
    roomId: room.roomId,
    observedRevenue: room.metrics.observedAmount,
    revenueByCohort: { SingleRoom: 0, MultiRoom: 0, Unidentified: 0 },
  } satisfies RoomValueBreakdown]))

  let identifiedRevenue = 0
  let multiRoomRevenue = 0
  for (const flow of report.revenueFlows)
  {
    const room = rooms.get(flow.roomId)
    if (!room) { continue }

    room.revenueByCohort[flow.cohort] += flow.amount
    if (flow.cohort !== 'Unidentified') { identifiedRevenue += flow.amount }
    if (flow.cohort === 'MultiRoom') { multiRoomRevenue += flow.amount }
  }

  let peakInteractionDay: OperationsAnalyticsReportDay | undefined
  let peakPayingDay: OperationsAnalyticsReportDay | undefined
  for (const day of report.days)
  {
    if (day.metrics.interactionUsers > (peakInteractionDay?.metrics.interactionUsers ?? 0)) { peakInteractionDay = day }
    if (day.metrics.payingUsers > (peakPayingDay?.metrics.payingUsers ?? 0)) { peakPayingDay = day }
  }

  return { rooms: [...rooms.values()], identifiedRevenue, multiRoomRevenue, peakInteractionDay, peakPayingDay }
}
