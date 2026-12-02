<template>
  <PageHeader :title="t('shell.account.title')"/>
  <v-alert v-if="error || saveError" type="error" class="mb-6">{{ error || saveError }}</v-alert>
  <div class="account-settings">
    <AccountProfileCard/>
    <AgentPresetControls v-if="auth.canUseAgent" :key="auth.user?.id"/>
    <ContentCard :title="t('shell.account.security')">
      <ContentLoadError v-if="settingsError" :message="settingsError" @retry="loadSettings"/>
      <ContentLoading v-else-if="!settings" :label="t('shell.account.security')">
        <div class="form-stack">
          <div class="security-row">
            <div>
              <h3 class="text-body-2 font-weight-medium">{{ t('views.common.email') }}</h3>
              <div class="text-body-2 muted">{{ auth.user?.email }}</div>
            </div>
            <SkeletonBlock width="6rem" height="36px" rounded="8px"/>
          </div>
          <div class="security-row">
            <h3 class="text-body-2 font-weight-medium">{{ t('views.common.password') }}</h3>
            <SkeletonBlock width="6rem" height="36px" rounded="8px"/>
          </div>
        </div>
      </ContentLoading>
      <div v-if="settings" class="form-stack">
        <div class="security-row">
          <div>
            <h3 class="text-body-2 font-weight-medium">{{ t('views.common.email') }}</h3>
            <div class="text-body-2 muted">{{ auth.user?.email }}</div>
          </div>
          <v-btn variant="tonal" :disabled="!settings.canChangeEmail || (!settings.hasLocalPassword && !settings.pendingEmailChange && !loginMethods)" @click="emailOpen = true">
            {{ t('shell.account.changeEmail') }}
          </v-btn>
        </div>
        <p v-if="!settings.canChangeEmail" class="text-body-2 muted">{{ t('shell.account.smtpUnavailable') }}</p>
        <div class="security-row">
          <h3 class="text-body-2 font-weight-medium">{{ t('views.common.password') }}</h3>
          <v-btn v-if="settings.hasLocalPassword" variant="tonal" @click="passwordOpen = true">
            {{ t('shell.account.changePassword') }}
          </v-btn>
          <v-btn v-else variant="tonal" to="/forgot-password">{{ t('shell.account.setPassword') }}</v-btn>
        </div>
      </div>
    </ContentCard>
    <ContentCard :title="t('shell.account.language')">
      <LanguageSelect :model-value="auth.user?.language ?? null" allow-default :disabled="saving" :loading="saving"
                      @update:model-value="saveLanguage"/>
    </ContentCard>
    <ContentCard :title="t('shell.account.loginMethods')">
      <ContentLoadError v-if="methodsError" :message="methodsError" @retry="loadMethods"/>
      <ContentLoading v-else-if="!loginMethods" :label="t('shell.account.loginMethods')">
        <div class="py-2">
          <div v-for="row in Math.max(1, auth.providers.length)" :key="row" class="method-placeholder">
            <v-icon icon="mdi-account-key-outline" aria-hidden="true"/>
            <SkeletonBlock width="min(8rem, 90%)"/>
            <SkeletonBlock width="5rem" height="36px" rounded="8px"/>
          </div>
        </div>
      </ContentLoading>
      <v-list v-if="loginMethods?.providers.length" bg-color="transparent">
        <v-list-item v-for="provider in loginMethods.providers" :key="provider.id" :title="provider.name"
                     prepend-icon="mdi-account-key-outline">
          <template #append>
            <v-btn :variant="loginMethods.boundIds.includes(provider.id) ? 'text' : 'tonal'"
                   :color="loginMethods.boundIds.includes(provider.id) ? 'success' : 'primary'"
                   :disabled="loginMethods.boundIds.includes(provider.id) || !!bindingId" :loading="bindingId === provider.id"
                   :prepend-icon="loginMethods.boundIds.includes(provider.id) ? 'mdi-check' : 'mdi-link-variant'"
                   @click="bind(provider.id)">{{ loginMethods.boundIds.includes(provider.id) ? t('shell.account.bound') :
              t('shell.account.bind') }}
            </v-btn>
          </template>
        </v-list-item>
      </v-list>
      <EmptyState v-else-if="loginMethods" :title="t('shell.account.noProviders')" icon="mdi-account-key-outline"/>
    </ContentCard>
  </div>
  <AccountPasswordDialog v-model="passwordOpen" @changed="relogin('password')"/>
  <AccountEmailDialog v-if="settings" v-model="emailOpen" :settings="settings" :providers="boundProviders"
                      @challenge="rememberChallenge" @changed="relogin('email')"/>
  <v-snackbar v-model="saved" color="success">{{ t('shell.account.languageSaved') }}</v-snackbar>
</template>

<script setup lang="ts">
import {computed, onMounted, ref, watch} from 'vue'
import ContentLoading from '@/components/common/ContentLoading.vue'
import SkeletonBlock from '@/components/common/SkeletonBlock.vue'
import ContentLoadError from '@/components/common/ContentLoadError.vue'
import ContentCard from '@/components/common/ContentCard.vue'
import {useI18n} from 'vue-i18n'
import {useRoute, useRouter} from 'vue-router'
import {AuthAPI} from '@/apis/AuthAPI'
import {useAction} from '@/composables/useAction'
import {useContentResource} from '@/composables/useContentResource'
import {useAuthStore} from '@/stores/auth'
import type {AppLanguage} from '@/localization/types'
import type {PendingEmailChange} from '@/models/auth'
import PageHeader from '@/components/common/PageHeader.vue'
import EmptyState from '@/components/common/EmptyState.vue'
import LanguageSelect from '@/components/common/LanguageSelect.vue'
import AgentPresetControls from '@/components/agent/AgentPresetControls.vue'
import AccountProfileCard from '@/components/account/AccountProfileCard.vue'
import AccountPasswordDialog from '@/components/account/AccountPasswordDialog.vue'
import AccountEmailDialog from '@/components/account/AccountEmailDialog.vue'

const {t} = useI18n()
const auth = useAuthStore()
const route = useRoute()
const router = useRouter()
const {data: settings, error: settingsError, load: loadSettings} = useContentResource(AuthAPI.accountSettings)
const {data: loginMethods, error: methodsError, load: loadMethods} = useContentResource(async () => {
  const [providers, boundIds] = await Promise.all([AuthAPI.providers(), AuthAPI.identities()])
  return {providers, boundIds}
})
const boundProviders = computed(() => {
  const methods = loginMethods.value
  return methods?.providers.filter(provider => methods.boundIds.includes(provider.id)) ?? []
})
const passwordOpen = ref(false)
const emailOpen = ref(false)
const bindingId = ref('')
const saved = ref(false)
const {error, run} = useAction()
const {busy: saving, error: saveError, run: runSave} = useAction()
onMounted(() => {
  void loadSettings()
  void loadMethods()
})
watch(settings, value => {
  if (value && route.path === '/account' && route.query.emailChange === 'sent') {
    emailOpen.value = !!value.pendingEmailChange
    void router.replace({path: '/account'})
  }
})

function rememberChallenge(pending: PendingEmailChange): void {
  if (settings.value) {
    settings.value.pendingEmailChange = pending
  }
}

async function relogin(change: 'email' | 'password'): Promise<void> {
  const target = {path: '/login', query: {accountChanged: change}}
  auth.clearSession()
  try {
    await auth.refresh()
    await router.replace(target)
  } catch {
    window.location.assign(router.resolve(target).href)
  }
}

async function saveLanguage(language: AppLanguage | null): Promise<void> {
  await runSave(async () => {
    await auth.setLanguage(language)
    saved.value = true
  })
}

async function bind(id: string): Promise<void> {
  bindingId.value = id
  await run(async () => {
    const result = await AuthAPI.oauthBind(id)
    sessionStorage.setItem('oauth_return_to', '/account')
    window.location.assign(result.authorizationUrl)
  })
  bindingId.value = ''
}
</script>

<style scoped>
.account-settings {
  display: grid;
  gap: var(--ui-layout-gap);
  max-width: 720px;
}

.security-row {
  display: flex;
  align-items: center;
  justify-content: space-between;
  flex-wrap: wrap;
  gap: 12px;
  overflow-wrap: anywhere;
}

.method-placeholder {
  display: grid;
  grid-template-columns: 40px minmax(0, 1fr) auto;
  align-items: center;
  gap: 12px;
  min-height: 48px;
  padding-inline: 16px;
}
</style>
