export function archiveDateRange(start: string | null, end: string | null): {fromUtc?: string; toUtc?: string}
{
  return {fromUtc: localDayBoundary(start, 0), toUtc: localDayBoundary(end, 1)}
}

function localDayBoundary(value: string | null, offset: number): string | undefined
{
  if (!value || !/^\d{4}-\d{2}-\d{2}$/.test(value)) {
    return undefined
  }
  const parsed = new Date(`${value}T00:00:00`)
  if (!Number.isFinite(parsed.getTime())) {
    return undefined
  }
  parsed.setDate(parsed.getDate() + offset)
  return parsed.toISOString()
}
