import { computed, readonly, ref, watch } from 'vue'
import { defineStore } from 'pinia'
import { AuthAPI } from '@/apis/AuthAPI'
import { setCsrfToken } from '@/apis/APIBase'
import { PERMISSIONS, type PermissionDefinition, type UserProfile } from '@/models/auth'
import type { AppLanguage } from '@/localization/types'
import { DEFAULT_PLAYBACK_EVENT_RETENTION_COUNT } from '@/models/playbackPreferences'
import { usePreferencesStore } from './preferences'

export const useAuthStore = defineStore('auth', () =>
{
  const user = ref<UserProfile | null>(null)
  const preferences = usePreferencesStore()
  watch(user, value => preferences.setSession(value), { immediate: true, flush: 'sync' })
  const installed = ref(true)
  const requiresToken = ref(true)
  const dataDirectory = ref('')
  const recordsDirectory = ref('')
  const ready = ref(false)
  const providers = ref<{ id: string; name: string }[]>([])
  const oauthDraft = ref<{ email: string; displayName: string } | null>(null)
  const isAdmin = computed(() => user.value?.role === 'Admin' && user.value.status === 'Active')
  const hasAccess = computed(() => user.value?.status === 'Active')
  const permissionDefinitions = ref<PermissionDefinition[]>([])
  let permissionLoad: Promise<PermissionDefinition[]> | undefined
  const sessionGeneration = ref(0)
  let sessionLoad: Promise<void> | undefined
  let profileRevision = 0
  const analyticsPreferenceSaving = ref(false)
  let analyticsPreferenceRevision = 0
  const playbackPreferenceSaving = ref(false)
  let playbackPreferenceRevision = 0
  function hasPermission(permission: string): boolean
  {
    return hasAccess.value && (isAdmin.value || user.value?.permissions?.includes(permission) === true)
  }
  const canViewRecordings = computed(() => hasPermission(PERMISSIONS.viewRecordings))
  const canDownloadRecordings = computed(() => canViewRecordings.value && hasPermission(PERMISSIONS.downloadRecordings))
  const canCreateClips = computed(() => canViewRecordings.value && hasPermission(PERMISSIONS.createClips))
  const canManageClips = computed(() => hasPermission(PERMISSIONS.manageClips))
  const canUploadLiveMarkers = computed(() => canViewRecordings.value && hasPermission(PERMISSIONS.uploadLiveMarkers))
  const canGenerateLiveMarkers = computed(() => canViewRecordings.value && hasPermission(PERMISSIONS.generateLiveMarkers))
  const canManageLiveMarkers = computed(() => canViewRecordings.value && hasPermission(PERMISSIONS.manageLiveMarkers))
  const canManageRecordings = computed(() => hasPermission(PERMISSIONS.manageRecordings))
  const canConfigureRecordings = computed(() => canViewRecordings.value && hasPermission(PERMISSIONS.configureRecordings))
  const canViewLiveArchives = computed(() => hasPermission(PERMISSIONS.viewLiveArchives))
  const canViewArchiveSnapshots = computed(() => hasPermission(PERMISSIONS.viewArchiveSnapshots))
  const canViewArchives = computed(() => canViewLiveArchives.value || canViewArchiveSnapshots.value)
  const canDownloadLiveArchives = computed(() => canViewLiveArchives.value && hasPermission(PERMISSIONS.downloadLiveArchives))
  const canPurgeLiveArchives = computed(() => canViewLiveArchives.value && hasPermission(PERMISSIONS.purgeLiveArchives))
  const canViewAnalytics = computed(() => canViewLiveArchives.value && hasPermission(PERMISSIONS.viewAnalytics))
  const canUseAgent = computed(() => hasPermission(PERMISSIONS.useAgent))
  const canViewOperationsAnalytics = computed(() => (canViewLiveArchives.value || canViewRecordings.value) && hasPermission(PERMISSIONS.viewOperationsAnalytics))
  const canPurgeRecordings = computed(() => hasPermission(PERMISSIONS.purgeRecordings))
  const homePath = computed(() => canViewRecordings.value ? '/' : canViewArchives.value ? '/archives'
    : hasPermission(PERMISSIONS.manageArchiveCollection) ? '/admin/targets' : '/account')
  let initialLoad: Promise<void> | undefined
  let siteMetadataLoaded = false

  async function refresh(): Promise<void>
  {
    const operation = sessionGeneration.value
    sessionLoad ??= loadSession(operation).finally(() =>
    {
      if (operation === sessionGeneration.value) { sessionLoad = undefined }
    })
    await sessionLoad
  }

  async function loadSession(operation: number): Promise<void>
  {
    const preferenceRevision = analyticsPreferenceRevision
    const playbackRevision = playbackPreferenceRevision
    const identityRevision = profileRevision
    const session = await AuthAPI.me()
    if (operation !== sessionGeneration.value) { return }
    user.value = preserveSessionFields(session.user, preferenceRevision, playbackRevision, identityRevision)
    setCsrfToken(session.csrfToken)
    if (hasAccess.value)
    {
      permissionLoad ??= AuthAPI.permissions().catch(error =>
      {
        if (operation === sessionGeneration.value) { permissionLoad = undefined }
        throw error
      })
      const definitions = await permissionLoad
      if (operation === sessionGeneration.value) { permissionDefinitions.value = definitions }
    }
    else
    {
      permissionDefinitions.value = []
      permissionLoad = undefined
    }
  }

  async function bootstrap(): Promise<void>
  {
    initialLoad ??= (async () =>
    {
      try
      {
        if (!siteMetadataLoaded)
        {
          const status = await AuthAPI.setupStatus()
          installed.value = status.installed
          requiresToken.value = status.requiresToken
          dataDirectory.value = status.installed ? '' : status.dataDirectory ?? ''
          recordsDirectory.value = status.installed ? '' : status.recordsDirectory ?? ''
          await preferences.refreshDefaults()
        }
        await refresh()
        if (!siteMetadataLoaded && installed.value)
        {
          providers.value = await AuthAPI.providers()
        }
        siteMetadataLoaded = true
        ready.value = true
      }
      catch (error)
      {
        initialLoad = undefined
        throw error
      }
    })()
    await initialLoad
  }

  async function login(email: string, password: string): Promise<void>
  {
    const operation = beginSession()
    const session = await AuthAPI.login(email, password)
    if (operation !== sessionGeneration.value) { return }
    if (sessionLoad) { beginSession() }
    user.value = session.user
    setCsrfToken(session.csrfToken)
  }

  async function setLanguage(language: AppLanguage | null): Promise<void>
  {
    const operation = sessionGeneration.value
    const preferenceRevision = analyticsPreferenceRevision
    const playbackRevision = playbackPreferenceRevision
    const identityRevision = profileRevision
    const updated = await AuthAPI.setLanguage(language)
    if (operation === sessionGeneration.value && user.value?.id === updated.id)
    {
      user.value = preserveSessionFields(updated, preferenceRevision, playbackRevision, identityRevision)
    }
  }

  async function setDisplayName(displayName: string): Promise<string>
  {
    const operation = sessionGeneration.value
    const updated = await AuthAPI.setDisplayName(displayName)
    if (operation === sessionGeneration.value && user.value?.id === updated.id)
    {
      profileRevision++
      user.value = { ...user.value, displayName: updated.displayName }
    }
    return updated.displayName
  }

  async function changeAvatar(image: Blob | null): Promise<void>
  {
    const operation = sessionGeneration.value
    const updated = image ? await AuthAPI.uploadAvatar(image) : await AuthAPI.clearAvatar()
    if (operation === sessionGeneration.value && user.value?.id === updated.id)
    {
      profileRevision++
      user.value = { ...user.value, avatarUrl: updated.avatarUrl }
    }
  }

  function preserveSessionFields(profile: UserProfile | null, analyticsRevision: number, playbackRevision: number, identityRevision: number): UserProfile | null
  {
    if (!profile || profile.id !== user.value?.id) { return profile }
    const preserved = { ...profile }
    if (identityRevision !== profileRevision)
    {
      preserved.displayName = user.value.displayName
      preserved.avatarUrl = user.value.avatarUrl
    }
    if (analyticsPreferenceSaving.value || analyticsRevision !== analyticsPreferenceRevision)
    {
      preserved.analyticsRangePinned = user.value.analyticsRangePinned ?? true
    }
    if (playbackPreferenceSaving.value || playbackRevision !== playbackPreferenceRevision)
    {
      preserved.playbackEventRetentionCount = user.value.playbackEventRetentionCount ?? DEFAULT_PLAYBACK_EVENT_RETENTION_COUNT
    }
    return preserved
  }

  async function setAnalyticsRangePinned(rangePinned: boolean): Promise<void>
  {
    if (!user.value || analyticsPreferenceSaving.value) { return }
    const operation = sessionGeneration.value
    const userId = user.value.id
    const previous = user.value.analyticsRangePinned ?? true
    analyticsPreferenceRevision++
    analyticsPreferenceSaving.value = true
    user.value = { ...user.value, analyticsRangePinned: rangePinned }
    try
    {
      const updated = await AuthAPI.setAnalyticsRangePinned(rangePinned)
      if (operation === sessionGeneration.value && user.value?.id === userId)
      {
        user.value = { ...user.value, analyticsRangePinned: updated.analyticsRangePinned ?? true }
      }
    }
    catch (error)
    {
      if (operation === sessionGeneration.value && user.value?.id === userId)
      {
        user.value = { ...user.value, analyticsRangePinned: previous }
      }
      throw error
    }
    finally
    {
      if (operation === sessionGeneration.value)
      {
        analyticsPreferenceRevision++
        analyticsPreferenceSaving.value = false
      }
    }
  }

  async function logout(): Promise<void>
  {
    await AuthAPI.logout()
    clearSession()
    await refresh()
  }

  async function setPlaybackEventRetentionCount(eventRetentionCount: number): Promise<void>
  {
    if (!user.value || playbackPreferenceSaving.value) { return }
    const operation = sessionGeneration.value
    const userId = user.value.id
    playbackPreferenceRevision++
    playbackPreferenceSaving.value = true
    try
    {
      const updated = await AuthAPI.setPlaybackEventRetentionCount(eventRetentionCount)
      if (operation === sessionGeneration.value && user.value?.id === userId)
      {
        user.value = { ...user.value, playbackEventRetentionCount: updated.playbackEventRetentionCount ?? DEFAULT_PLAYBACK_EVENT_RETENTION_COUNT }
      }
    }
    finally
    {
      if (operation === sessionGeneration.value)
      {
        playbackPreferenceRevision++
        playbackPreferenceSaving.value = false
      }
    }
  }

  function beginSession(): number
  {
    sessionGeneration.value++
    sessionLoad = undefined
    permissionLoad = undefined
    permissionDefinitions.value = []
    analyticsPreferenceSaving.value = false
    playbackPreferenceSaving.value = false
    return sessionGeneration.value
  }

  function clearSession(): void
  {
    beginSession()
    user.value = null
    oauthDraft.value = null
    setCsrfToken('')
  }

  function expireSession(): void
  {
    clearSession()
    ready.value = false
    initialLoad = undefined
  }

  return { user, sessionGeneration: readonly(sessionGeneration), installed, requiresToken, dataDirectory, recordsDirectory, ready, providers, oauthDraft, isAdmin, hasAccess, canManageRecordings, canConfigureRecordings, canViewAnalytics, canUseAgent, canViewOperationsAnalytics, canPurgeRecordings, canViewRecordings, canDownloadRecordings, canCreateClips, canManageClips, canUploadLiveMarkers, canGenerateLiveMarkers, canManageLiveMarkers, canViewLiveArchives, canViewArchiveSnapshots, canViewArchives, canDownloadLiveArchives, canPurgeLiveArchives, permissionDefinitions, hasPermission, homePath, bootstrap, refresh, login, logout, clearSession, expireSession, setLanguage, setDisplayName, changeAvatar, analyticsPreferenceSaving, setAnalyticsRangePinned, playbackPreferenceSaving, setPlaybackEventRetentionCount }
})
