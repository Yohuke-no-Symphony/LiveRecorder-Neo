// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import CollectionScheduleField from '../src/components/archives/CollectionScheduleField.vue'
import DataCollectionSettingsPanel from '../src/components/archives/DataCollectionSettingsPanel.vue'
import { CollectionManagementAPI } from '../src/apis/CollectionManagementAPI'
import { expressionFromCollectionCron, isCollectionCron, summarizeCollectionCron, visualCollectionCron } from '../src/models/collectionCron'
import { defaultDataCollectionSettings, normalizeDataCollectionSettings, validDataCollectionSettings } from '../src/models/dataCollection'
import { i18n } from '../src/plugins/i18n'

const mounted: VueWrapper[] = []
const stubs = {
  ContentCard: { template: '<section><slot/><slot name="actions"/></section>' },
  VDialog: { props: ['modelValue'], template: '<div v-if="modelValue" role="dialog"><slot/></div>' },
  VTabs: { name: 'VTabs', props: ['modelValue'], template: '<nav><slot/></nav>' },
  VTab: { template: '<span><slot/></span>' },
  VBtn: { props: ['disabled'], template: '<button :disabled="disabled"><slot/></button>' },
  VTextField: { props: ['modelValue', 'label', 'type'], emits: ['update:modelValue'],
    template: '<input :aria-label="label" :value="modelValue" :type="type" @input="$emit(\'update:modelValue\', $event.target.value)"/>' },
  VAlert: { template: '<div role="alert"><slot/></div>' },
  VSwitch: { name: 'VSwitch', props: ['modelValue', 'label'], emits: ['update:modelValue'], template: '<span>{{ label }}</span>' },
  VSelect: { name: 'VSelect', props: ['modelValue', 'label', 'items'], emits: ['update:modelValue'], template: '<span>{{ label }}</span>' },
  VDivider: true, CollectionScheduleVisual: true,
}

function field(cron?: string): VueWrapper
{
  const view = mount(CollectionScheduleField, { props: { label: '粉丝数', unit: 'hours', intervalLabel: '粉丝数采集间隔（小时）',
    interval: 24, minimum: 1, maximum: 720, disabled: false, cron }, global: { plugins: [i18n], stubs } })
  mounted.push(view)
  return view
}

async function open(view: VueWrapper): Promise<void>
{
  await view.get('button[aria-label="编辑粉丝数调度"]').trigger('click')
}

async function tab(view: VueWrapper, next: string): Promise<void>
{
  view.getComponent({ name: 'VTabs' }).vm.$emit('update:modelValue', next)
  await flushPromises()
}

beforeEach(() => { i18n.global.locale.value = 'zh-CN' })
afterEach(() => { mounted.splice(0).forEach(view => view.unmount()); vi.restoreAllMocks() })

describe('采集调度编辑', () =>
{
  it('使用五段数字语法，保留旧间隔并拒绝无效表达式', () =>
  {
    for (const value of ['0 8,20 * * *', '*/30 18-22 * * *', '5/15 8-20/2 1,15 3-8 1-5', '0\t0 1 1 7'])
    {
      expect(isCollectionCron(value)).toBe(true)
    }
    for (const value of ['', '0 8 * *', '0 8 * * 1 2', '*/60 * * * *', '* */24 * * *', '0 20-8 * * *', '*,1 8 * * *',
      '0 8 * * MON', '0 8 * * 8', '000 8 * * *', '0 8\n* * *', `${' '.repeat(128)}0 8 * * *`])
    {
      expect(isCollectionCron(value)).toBe(false)
    }
    const legacy = defaultDataCollectionSettings()
    expect(validDataCollectionSettings(legacy)).toBe(true)
    expect(validDataCollectionSettings({ ...legacy, guardCron: '0 8,20 * * *', followerCron: null })).toBe(true)
    expect(validDataCollectionSettings({ ...legacy, guardRecordingCron: '' })).toBe(false)
    expect(validDataCollectionSettings({ ...legacy, videoCron: '*/60 * * * *' })).toBe(false)
  })

  it('预览三语固定时刻、时间窗口与复杂字段', () =>
  {
    const text = (value: string, locale: 'zh-CN' | 'en-US' | 'ja-JP'): string | undefined =>
    {
      i18n.global.locale.value = locale
      return summarizeCollectionCron(value, locale, (key, args) => args ? i18n.global.t(key, args) : i18n.global.t(key))
    }
    for (const [locale, pattern] of [['zh-CN', '每天'], ['en-US', 'Every day at'], ['ja-JP', '毎日']] as const)
    {
      expect(text('0 8,20 * * *', locale)).toContain(pattern)
      expect(text('0 8,20 * * *', locale)).toContain('20:00')
      expect(text('*/30 18-22 * * *', locale)).toContain('22:30')
    }
    for (const [locale, hourly, span] of [
      ['zh-CN', '每小时整点', '工作日 08:00 至 16:00，每小时'],
      ['en-US', 'Every hour on the hour', 'Weekdays, hourly from 08:00 to 16:00'],
      ['ja-JP', '毎時 00 分', '平日 08:00〜16:00、1 時間ごと'],
    ] as const)
    {
      expect(text('0 * * * *', locale)).toBe(hourly)
      expect(text('0 8-16 * * 1-5', locale)).toBe(span)
    }
    expect(text('15 * * * *', 'zh-CN')).toBe('每小时第 15 分钟')
    const complex = text('5/15 8-20/2 1,15 3-8 1-5', 'zh-CN')
    expect(complex).toContain('分钟 从 5 起每隔 15')
    expect(complex).toContain('月份 3 至 8')
    expect(complex).toContain('星期 周一 至 周五')
    expect(expressionFromCollectionCron(visualCollectionCron('0 * * * *')!)).toBe('0 * * * *')
    expect(expressionFromCollectionCron(visualCollectionCron('0 8-10 * * 1-5')!)).toBe('0 8-10 * * 1,2,3,4,5')
    expect(expressionFromCollectionCron(visualCollectionCron('0 1,2 * * *')!)).toBe('0 1,2 * * *')
    expect(expressionFromCollectionCron(visualCollectionCron('*/30 18-22 * * 1-5')!)).toBe('*/30 18-22 * * 1,2,3,4,5')
  })

  it('旧间隔默认进入表达式编辑，取消保留旧值，应用后只更新所选调度', async () =>
  {
    const view = field()
    expect(view.text()).toContain('每 24 小时')
    await open(view)
    expect(view.getComponent({ name: 'VTabs' }).props('modelValue')).toBe('expression')
    const dialog = view.get('[role="dialog"]')
    const expression = dialog.get('input[aria-label="Cron 表达式"]')
    const apply = dialog.get<HTMLButtonElement>('button[type="submit"]')
    expect(apply.element.disabled).toBe(true)
    expect(dialog.text()).not.toContain('依次填写')
    await expression.setValue('65 8 * * *')
    expect(expression.attributes('error-messages')).toContain('请输入有效的五字段 Cron 表达式')
    expect(apply.element.disabled).toBe(true)
    await expression.setValue('0 8,20 * * *')
    expect(expression.attributes('error-messages')).toBeUndefined()
    expect(apply.element.disabled).toBe(false)
    expect(dialog.find('[role="status"]').exists()).toBe(false)
    await view.findAll('button').find(button => button.text() === '取消')!.trigger('click')
    expect(view.emitted('update:cron')).toBeUndefined()
    await open(view)
    await tab(view, 'interval')
    const interval = view.get<HTMLInputElement>('input[type="number"]')
    expect(interval.element.value).toBe('24')
    await interval.setValue('36')
    await view.get('form').trigger('submit')
    expect(view.emitted('update:interval')).toEqual([[36]])
    expect(view.emitted('update:cron')).toBeUndefined()
  })

  it('可视化和表达式双向预览，复杂规则只在明确应用时替换', async () =>
  {
    const complex = '5/15 8-20/2 1,15 3-8 1-5'
    const view = field(complex)
    await open(view)
    await tab(view, 'visual')
    expect(view.text()).toContain('应用并替换表达式')
    expect(view.emitted('update:cron')).toBeUndefined()
    await tab(view, 'expression')
    const expression = view.get<HTMLInputElement>('input[aria-label="Cron 表达式"]')
    expect(expression.element.value).toBe(complex)

    await expression.setValue('*/30 18-22 * * 1-5')
    await tab(view, 'visual')
    const result = view.get('[role="status"]')
    expect(result.text()).toContain('工作日')
    expect(result.text()).not.toContain('预览')
    expect(result.get('code').text()).toBe('*/30 18-22 * * 1,2,3,4,5')
    const visual = view.getComponent({ name: 'CollectionScheduleVisual' })
    expect(visual.props('modelValue')).toMatchObject({ mode: 'window', fromHour: 18, toHour: 22, step: 30, days: [1, 2, 3, 4, 5] })
    visual.vm.$emit('update:modelValue', { ...visual.props('modelValue'), step: 15 })
    await tab(view, 'expression')
    expect(view.get<HTMLInputElement>('input[aria-label="Cron 表达式"]').element.value).toBe('*/15 18-22 * * 1,2,3,4,5')
    await view.get('form').trigger('submit')
    expect(view.emitted('update:cron')).toEqual([['*/15 18-22 * * 1,2,3,4,5']])
  })

  it('四个启停项复用调度编辑器并从独立接口读取站点调度时区', async () =>
  {
    vi.spyOn(CollectionManagementAPI, 'accounts').mockResolvedValue([])
    vi.spyOn(CollectionManagementAPI, 'workers').mockResolvedValue([])
    const context = vi.spyOn(CollectionManagementAPI, 'scheduleContext').mockResolvedValue({ timeZone: 'Europe/Berlin', defaultLiveDataEnabled: true })
    const view = mount(DataCollectionSettingsPanel, { props: { modelValue: defaultDataCollectionSettings(), disabled: false },
      global: { plugins: [i18n], stubs } })
    mounted.push(view)
    await flushPromises()
    expect(context).toHaveBeenCalledOnce()
    expect(view.text()).toContain('站点调度时区 Europe/Berlin')
    expect(view.findAll('.schedule-row')).toHaveLength(4)
    expect(view.findAllComponents(CollectionScheduleField).map(schedule => schedule.props('unit'))).toEqual(['hours', 'minutes', 'hours', 'hours'])
    await view.get('button[aria-label="编辑大航海调度"]').trigger('click')
    expect(view.get('[role="dialog"]').text()).not.toContain('Europe/Berlin')
  })

  it('旧配置沿用串行和自动等待，并校验账号池与手动分钟数', () =>
  {
    const { parallelCollectionEnabled, collectionAccountIds, rateLimitRetryMinutes, ...legacy } = defaultDataCollectionSettings()
    const defaults = normalizeDataCollectionSettings(legacy)
    expect(defaults).toMatchObject({ parallelCollectionEnabled, collectionAccountIds, rateLimitRetryMinutes })
    for (const minutes of [1, 5, 1440])
    {
      expect(validDataCollectionSettings({ ...defaults, parallelCollectionEnabled: true, collectionAccountIds: ['a', 'b'],
        rateLimitRetryMinutes: minutes })).toBe(true)
    }
    for (const minutes of [0, -1, 2.5, 1441])
    {
      expect(validDataCollectionSettings({ ...defaults, rateLimitRetryMinutes: minutes })).toBe(false)
    }
    expect(validDataCollectionSettings({ ...defaults, collectionAccountIds: ['a', 'a'] })).toBe(false)
    expect(validDataCollectionSettings({ ...defaults, collectionAccountIds: [' '] })).toBe(false)
  })

  it('根据并行与账号选择显示账号池，并按限流等待模式显示分钟数', async () =>
  {
    vi.spyOn(CollectionManagementAPI, 'accounts').mockResolvedValue([
      { id: 'current', userName: '有效', status: 'Valid' }, { id: 'expired', userName: '旧账号', status: 'Expired' },
    ])
    vi.spyOn(CollectionManagementAPI, 'workers').mockResolvedValue([])
    vi.spyOn(CollectionManagementAPI, 'scheduleContext').mockResolvedValue({ timeZone: 'Asia/Shanghai', defaultLiveDataEnabled: true })
    const settings = { ...defaultDataCollectionSettings(), collectionAccountIds: ['expired'] }
    const view = mount(DataCollectionSettingsPanel, { props: { modelValue: settings, disabled: false }, global: { plugins: [i18n], stubs } })
    mounted.push(view)
    await flushPromises()
    const select = (label: string) => view.findAllComponents({ name: 'VSelect' }).find(item => item.props('label') === label)
    const minutes = () => view.find<HTMLInputElement>('input[aria-label="最少等待（分钟）"]')
    expect(view.find('input[aria-label="全站请求间隔（秒）"]').exists()).toBe(true)
    expect(select('采集账号池')).toBeUndefined()
    expect(select('限流等待')?.props('modelValue')).toBe('automatic')
    expect(minutes().exists()).toBe(false)

    select('限流等待')!.vm.$emit('update:modelValue', 'manual')
    await flushPromises()
    expect(minutes().element.value).toBe('5')
    await minutes().setValue('17')
    expect(settings.rateLimitRetryMinutes).toBe(17)
    select('限流等待')!.vm.$emit('update:modelValue', 'automatic')
    await flushPromises()
    expect(settings.rateLimitRetryMinutes).toBeNull()
    expect(minutes().exists()).toBe(false)

    const parallel = view.findAllComponents({ name: 'VSwitch' }).find(item => item.props('label') === '启用多 Worker 并行采集')!
    parallel.vm.$emit('update:modelValue', true)
    await flushPromises()
    expect(view.find('input[aria-label="每个 Worker 的请求间隔（秒）"]').exists()).toBe(true)
    expect(select('采集账号池')?.props('items')).toEqual([
      { title: '有效', value: 'current' }, { title: '旧账号 · 已过期', value: 'expired' },
    ])
    select('采集账号池')!.vm.$emit('update:modelValue', ['current'])
    expect(settings.collectionAccountIds).toEqual(['current'])
    await flushPromises()
    expect(select('采集账号池')?.props('items')).toEqual([{ title: '有效', value: 'current' }])
    select('采集账号')!.vm.$emit('update:modelValue', 'current')
    await flushPromises()
    expect(select('采集账号池')).toBeUndefined()
    expect(settings.collectionAccountIds).toEqual(['current'])
  })
})
