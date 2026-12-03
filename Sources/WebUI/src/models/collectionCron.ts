export interface CollectionCronVisual
{
  days: number[]
  mode: 'fixed' | 'hourly' | 'window'
  hours: number[]
  minute: number
  fromHour: number
  toHour: number
  step: number
}

type Translate = (key: string, values?: Record<string, string | number>) => string
type CronField = 'minute' | 'hour' | 'day' | 'month' | 'weekday'
const fields: { name: CronField; min: number; max: number }[] = [
  { name: 'minute', min: 0, max: 59 }, { name: 'hour', min: 0, max: 23 }, { name: 'day', min: 1, max: 31 },
  { name: 'month', min: 1, max: 12 }, { name: 'weekday', min: 0, max: 7 },
]
const cronTerm = /^(\*|\d{1,2}(?:-\d{1,2})?)(?:\/(\d{1,2}))?$/
const allDays = [0, 1, 2, 3, 4, 5, 6]
const wildcard = (value: string): boolean => value === '*'
const inRange = (value: number, min: number, max: number): boolean => Number.isInteger(value) && value >= min && value <= max

function cronFields(expression: string): string[] | undefined
{
  if (typeof expression !== 'string' || !/^[0-9*,/ \t-]{1,128}$/.test(expression) || /[\r\n]/.test(expression)) { return }
  const values = expression.trim().split(/[ \t]+/)
  if (values.length !== fields.length || !fields.every(({ min, max }, index) => values[index]!.split(',').every(term =>
  {
    const match = cronTerm.exec(term)
    if (!match) { return false }
    const [, range, step] = match
    if (step !== undefined && !inRange(Number(step), 1, max)) { return false }
    if (range === '*') { return !values[index]!.includes(',') }
    const [start, end = start] = range!.split('-').map(Number)
    return inRange(start!, min, max) && inRange(end!, start!, max)
  }))) { return }
  return values
}

export function isCollectionCron(expression: string): boolean
{
  return cronFields(expression) !== undefined
}

export function defaultCollectionCronVisual(): CollectionCronVisual
{
  return { days: [...allDays], mode: 'fixed', hours: [8, 20], minute: 0, fromHour: 18, toHour: 22, step: 30 }
}

export function visualCollectionCron(expression: string): CollectionCronVisual | undefined
{
  const value = cronFields(expression)
  if (!value) { return }
  const [minute, hour, day, month, weekday] = value as [string, string, string, string, string]
  if (![day, month].every(wildcard) || weekday.includes('/')) { return }
  const visual = defaultCollectionCronVisual()
  if (weekday !== '*')
  {
    visual.days = [...new Set(weekday.split(',').flatMap(term =>
    {
      const [start, end = start] = term.split('-').map(Number)
      return Array.from({ length: end! - start! + 1 }, (_, index) => (start! + index) % 7)
    }))].sort((left, right) => left - right)
  }
  if (/^\d+$/.test(minute) && /^\d+(?:,\d+)*$/.test(hour))
  {
    return { ...visual, hours: [...new Set(hour.split(',').map(Number))].sort((left, right) => left - right), minute: Number(minute) }
  }
  if (/^\d+$/.test(minute) && (hour === '*' || /^\d+-\d+$/.test(hour)))
  {
    const [from, to] = hour === '*' ? [0, 23] : hour.split('-').map(Number)
    return { ...visual, mode: 'hourly', fromHour: from!, toHour: to!, minute: Number(minute) }
  }
  if ((minute === '*' || /^\*\/\d+$/.test(minute)) && (hour === '*' || /^\d+(?:-\d+)?$/.test(hour)))
  {
    const [from, to = from] = hour === '*' ? [0, 23] : hour.split('-').map(Number)
    return { ...visual, mode: 'window', fromHour: from!, toHour: to!, step: minute === '*' ? 1 : Number(minute.slice(2)) }
  }
}

export function expressionFromCollectionCron(visual: CollectionCronVisual): string | undefined
{
  if (!visual.days.length) { return }
  const days = visual.days.length === allDays.length ? '*' : [...visual.days].sort((left, right) => left - right).join(',')
  if (visual.mode === 'fixed')
  {
    if (!visual.hours.length || !inRange(visual.minute, 0, 59)) { return }
    return `${visual.minute} ${[...visual.hours].sort((left, right) => left - right).join(',')} * * ${days}`
  }
  if (!inRange(visual.fromHour, 0, 23) || !inRange(visual.toHour, visual.fromHour, 23)) { return }
  const hourRange = visual.fromHour === 0 && visual.toHour === 23 ? '*' : `${visual.fromHour}-${visual.toHour}`
  if (visual.mode === 'hourly')
  {
    return inRange(visual.minute, 0, 59) ? `${visual.minute} ${hourRange} * * ${days}` : undefined
  }
  if (!inRange(visual.step, 1, 59)) { return }
  const hours = visual.fromHour === visual.toHour ? visual.fromHour : hourRange
  return `${visual.step === 1 ? '*' : `*/${visual.step}`} ${hours} * * ${days}`
}

export function collectionCronWeekday(day: number, locale: string): string
{
  return new Intl.DateTimeFormat(locale, { weekday: 'short', timeZone: 'UTC' }).format(Date.UTC(2026, 0, 4 + day % 7))
}

export function summarizeCollectionCron(expression: string, locale: string, t: Translate): string | undefined
{
  const values = cronFields(expression)
  if (!values) { return }
  const list = new Intl.ListFormat(locale, { type: 'conjunction', style: 'short' })
  const visual = visualCollectionCron(expression)
  if (visual)
  {
    const time = (hour: number, minute: number): string => `${String(hour).padStart(2, '0')}:${String(minute).padStart(2, '0')}`
    const daily = visual.days.length === allDays.length
    const weekdays = visual.days.length === 5 && visual.days[0] === 1 && visual.days.at(-1) === 5
    const days = daily ? t('archiveData.schedule.everyDay') : weekdays ? t('archiveData.schedule.weekdays')
      : list.format(visual.days.map(day => collectionCronWeekday(day, locale)))
    if (visual.mode === 'window')
    {
      return t('archiveData.schedule.windowSummary', { days, from: time(visual.fromHour, 0),
        to: time(visual.toHour, Math.floor(59 / visual.step) * visual.step), step: visual.step })
    }
    if (visual.mode === 'hourly')
    {
      if (visual.fromHour === 0 && visual.toHour === 23)
      {
        const hourly = visual.minute === 0 ? t('archiveData.schedule.hourlyOnTheHour')
          : t('archiveData.schedule.hourlyAtMinute', { minute: visual.minute })
        return daily ? hourly : `${hourly} · ${days}`
      }
      return t('archiveData.schedule.hourSpanSummary', { days, from: time(visual.fromHour, visual.minute),
        to: time(visual.toHour, visual.minute) })
    }
    return t('archiveData.schedule.fixedSummary', { days, times: list.format(visual.hours.map(hour => time(hour, visual.minute))) })
  }

  return fields.map(({ name }, index) =>
  {
    const format = (value: string): string => name === 'weekday' ? collectionCronWeekday(Number(value), locale) : String(Number(value))
    const descriptions = values[index]!.split(',').map(term =>
    {
      const [, field, step] = cronTerm.exec(term)!
      if (field === '*') { return step === undefined ? t('archiveData.schedule.any') : t('archiveData.schedule.eachStep', { step }) }
      const [first, last] = field!.split('-')
      const start = format(first!)
      if (last === undefined) { return step === undefined ? start : t('archiveData.schedule.fromStep', { from: start, step }) }
      const end = format(last)
      return step === undefined ? t('archiveData.schedule.range', { from: start, to: end })
        : t('archiveData.schedule.rangeStep', { from: start, to: end, step })
    })
    return t('archiveData.schedule.field', { name: t('archiveData.schedule.fields.' + name), value: list.format(descriptions) })
  }).join(' · ')
}
