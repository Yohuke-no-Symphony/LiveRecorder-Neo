const routePrefix = '/operations-analytics?report='

export function isOperationsReportId(id: string): boolean
{
  return id.length === 32 && /^[a-f0-9]+$/u.test(id)
}

export function operationsReportPath(id: string): string
{
  return routePrefix + id
}

export function operationsReportId(path: unknown): string | undefined
{
  if (typeof path !== 'string' || !path.startsWith(routePrefix)) { return undefined }
  const id = path.slice(routePrefix.length)
  return isOperationsReportId(id) ? id : undefined
}
