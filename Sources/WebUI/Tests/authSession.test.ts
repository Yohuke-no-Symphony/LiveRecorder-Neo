// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { createPinia, disposePinia, setActivePinia, type Pinia } from 'pinia'
import { AuthAPI } from '../src/apis/AuthAPI'
import { useAuthStore } from '../src/stores/auth'
import { usePreferencesStore } from '../src/stores/preferences'
import type { UserProfile, UserSession } from '../src/models/auth'

let pinia: Pinia
const profile: UserProfile = { id: 'viewer', email: 'viewer@example.test', displayName: '观众', status: 'Active', role: 'User', permissions: ['recordings.view'] }

beforeEach(() =>
{
  vi.stubGlobal('localStorage', { getItem: () => null, setItem: vi.fn(), removeItem: vi.fn() })
  pinia = createPinia()
  setActivePinia(pinia)
})
afterEach(() =>
{
  disposePinia(pinia)
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
})

describe('会话清理与旧响应隔离', () =>
{
  it('导航和轮询共同等待一次身份读取，完成后可再次复核', async () =>
  {
    let complete!: (session: UserSession) => void
    const me = vi.spyOn(AuthAPI, 'me')
      .mockImplementationOnce(() => new Promise(resolve => { complete = resolve }))
      .mockResolvedValue({ user: null, csrfToken: 'expired' })
    vi.spyOn(AuthAPI, 'permissions').mockResolvedValue([])
    const auth = useAuthStore()
    const navigation = auth.refresh()
    const polling = auth.refresh()
    expect(me).toHaveBeenCalledTimes(1)
    complete({ user: profile, csrfToken: 'valid' })
    await Promise.all([navigation, polling])
    expect(auth.user?.id).toBe(profile.id)
    await auth.refresh()
    expect(me).toHaveBeenCalledTimes(2)
    expect(auth.user).toBeNull()
  })

  it('退出前的延迟响应不影响新一代仍在进行的身份读取', async () =>
  {
    let finishOld!: (session: UserSession) => void
    let finishCurrent!: (session: UserSession) => void
    const me = vi.spyOn(AuthAPI, 'me')
      .mockImplementationOnce(() => new Promise(resolve => { finishOld = resolve }))
      .mockImplementationOnce(() => new Promise(resolve => { finishCurrent = resolve }))
    const auth = useAuthStore()
    const old = auth.refresh()
    auth.clearSession()
    const current = auth.refresh()
    finishOld({ user: profile, csrfToken: 'obsolete' })
    await old
    expect(auth.user).toBeNull()
    const concurrent = auth.refresh()
    expect(me).toHaveBeenCalledTimes(2)
    finishCurrent({ user: null, csrfToken: 'anonymous' })
    await Promise.all([current, concurrent])
  })

  it('慢网刷新失败保留已知用户，并允许重新读取', async () =>
  {
    vi.spyOn(AuthAPI, 'me').mockRejectedValueOnce(new Error('offline')).mockResolvedValue({ user: null, csrfToken: 'anonymous' })
    const auth = useAuthStore()
    auth.user = profile
    await expect(auth.refresh()).rejects.toThrow('offline')
    expect(auth.user?.id).toBe(profile.id)
    await auth.refresh()
    expect(auth.user).toBeNull()
  })

  it('分享接口确认登录过期后只重新取得匿名会话，不重复读取安装状态和站点配置', async () =>
  {
    const status = vi.spyOn(AuthAPI, 'setupStatus').mockResolvedValue({ installed: true, requiresToken: false })
    const defaults = vi.spyOn(usePreferencesStore(), 'refreshDefaults').mockResolvedValue()
    const providers = vi.spyOn(AuthAPI, 'providers').mockResolvedValue([])
    vi.spyOn(AuthAPI, 'permissions').mockResolvedValue([])
    const me = vi.spyOn(AuthAPI, 'me')
      .mockResolvedValueOnce({ user: profile, csrfToken: 'signed-in' })
      .mockResolvedValue({ user: null, csrfToken: 'anonymous' })
    const auth = useAuthStore()
    await auth.bootstrap()
    auth.expireSession()
    expect(auth.user).toBeNull()
    expect(auth.ready).toBe(false)
    await Promise.all([auth.bootstrap(), auth.bootstrap()])
    expect(auth.ready).toBe(true)
    expect(me).toHaveBeenCalledTimes(2)
    expect(status).toHaveBeenCalledOnce()
    expect(defaults).toHaveBeenCalledOnce()
    expect(providers).toHaveBeenCalledOnce()
  })

  it('改密清理登录后，旧身份刷新响应不能恢复旧用户', async () =>
  {
    let complete!: (session: UserSession) => void
    vi.spyOn(AuthAPI, 'me').mockImplementation(() => new Promise(resolve => { complete = resolve }))
    const auth = useAuthStore()
    auth.user = profile
    const pending = auth.refresh()
    auth.clearSession()
    complete({ user: profile, csrfToken: 'obsolete' })
    await pending
    expect(auth.user).toBeNull()
    expect(auth.canViewRecordings).toBe(false)
  })

  it('退出后的旧语言保存响应也不能恢复身份', async () =>
  {
    let complete!: (user: UserProfile) => void
    vi.spyOn(AuthAPI, 'setLanguage').mockImplementation(() => new Promise(resolve => { complete = resolve }))
    const auth = useAuthStore()
    auth.user = profile
    const pending = auth.setLanguage('en-US')
    auth.clearSession()
    complete({ ...profile, language: 'en-US' })
    await pending
    expect(auth.user).toBeNull()
  })

  it('保存显示名称后，已发出的会话刷新保留新名称', async () =>
  {
    let complete!: (session: UserSession) => void
    vi.spyOn(AuthAPI, 'me').mockImplementation(() => new Promise(resolve => { complete = resolve }))
    vi.spyOn(AuthAPI, 'permissions').mockResolvedValue([])
    vi.spyOn(AuthAPI, 'setDisplayName').mockResolvedValue({ ...profile, displayName: '新名称' })
    const auth = useAuthStore()
    auth.user = profile
    const pending = auth.refresh()

    await auth.setDisplayName('新名称')
    complete({ user: profile, csrfToken: 'current' })
    await pending

    expect(auth.user?.displayName).toBe('新名称')
  })
})
