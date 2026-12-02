<template>
  <PageHeader :title="t('shell.nav.sharedClip')"/>
  <ContentLoading v-if="!clip && !passwordRequired && !unavailable && !error" :label="t('shell.nav.sharedClip')">
    <VideoCardFrame class="shared-clip">
      <template #cover>
        <SkeletonBlock class="share-cover-loading" height="100%" rounded="0"/>
        <SkeletonBlock class="share-duration-loading" width="42px" height="20px"/>
      </template>
      <SkeletonBlock width="65%" height="1rem"/>
      <div class="d-flex justify-space-between ga-3">
        <SkeletonBlock width="18%"/>
        <SkeletonBlock width="36%"/>
      </div>
      <div class="d-flex align-center ga-2 mt-2">
        <SkeletonBlock width="28px" height="28px" rounded="50%"/>
        <SkeletonBlock width="7rem"/>
      </div>
      <SkeletonBlock v-if="!auth.canDownloadRecordings" class="mt-2" width="65%"/>
      <template v-if="auth.canDownloadRecordings" #actions>
        <SkeletonBlock class="ms-auto" width="7rem" height="36px" rounded="8px"/>
      </template>
    </VideoCardFrame>
  </ContentLoading>
  <v-alert v-else-if="unavailable" type="warning">{{ t('sharing.unavailable') }}</v-alert>
  <ContentCard v-else-if="passwordRequired" class="shared-clip" :title="t('sharing.unlockTitle')">
    <form :id="unlockFormId" class="form-stack" @submit.prevent="unlock">
      <v-text-field v-model="password" :label="t('sharing.password')" type="password" required minlength="4"
                    maxlength="64" :disabled="busy"/>
      <v-alert v-if="error" type="error">{{ error }}</v-alert>
    </form>
    <template #actions>
      <v-btn type="submit" :form="unlockFormId" color="primary" :loading="busy">{{ t('sharing.unlock') }}</v-btn>
    </template>
  </ContentCard>
  <v-alert v-else-if="error" type="error">
    {{ error }}
    <template #append>
      <v-btn variant="text" size="small" @click="load()">{{ t('views.common.retry') }}</v-btn>
    </template>
  </v-alert>
  <VideoCard v-else-if="clip" class="shared-clip" :title="clip.title" :duration-ms="clip.durationMs"
             :cover-url="MediaAPI.sharedClipCover(id, token)" heading="h2">
    <template #metadata>
      <span>{{ formatBytes(clip.bytes) }}</span>
      <time :datetime="clip.expiresAtUtc">{{ t('views.clips.expires', { date: formatDate(clip.expiresAtUtc) }) }}</time>
    </template>
    <div v-if="clip.owner" class="mt-2">
      <UserIdentityLink :user-id="clip.owner.id" :name="clip.owner.displayName" :avatar-url="clip.owner.avatarUrl" :size="28"/>
    </div>
    <p v-if="!auth.canDownloadRecordings" class="text-body-2 mt-2">{{ t('sharing.downloadPermission') }}</p>
    <template v-if="auth.canDownloadRecordings" #actions>
      <v-btn :href="MediaAPI.downloadSharedClip(id, token)" download color="primary" class="ms-auto" prepend-icon="mdi-download">
        {{ t('views.common.download') }}
      </v-btn>
    </template>
  </VideoCard>
</template>

<script setup lang="ts">
import {onMounted, onScopeDispose, ref, useId} from 'vue'
import {useI18n} from 'vue-i18n'
import {useRoute, useRouter} from 'vue-router'
import {ApiError} from '@/apis/APIBase'
import {MediaAPI} from '@/apis/MediaAPI'
import ContentCard from '@/components/common/ContentCard.vue'
import ContentLoading from '@/components/common/ContentLoading.vue'
import PageHeader from '@/components/common/PageHeader.vue'
import SkeletonBlock from '@/components/common/SkeletonBlock.vue'
import UserIdentityLink from '@/components/common/UserIdentityLink.vue'
import VideoCard from '@/components/common/VideoCard.vue'
import VideoCardFrame from '@/components/common/VideoCardFrame.vue'
import {useAction} from '@/composables/useAction'
import type {SharedClip} from '@/models/clipShare'
import {useAuthStore} from '@/stores/auth'
import {formatBytes, formatDate} from '@/utilities/format'
import {keepSharePassword, takeSharePassword} from '@/utilities/sharePassword'

const {t} = useI18n()
const route = useRoute()
const router = useRouter()
const auth = useAuthStore()
const id = String(route.params.id)
const token = String(route.params.token)
const sharePath = route.path
const returnTo = route.fullPath
const clip = ref<SharedClip>()
const unavailable = ref(false)
const passwordRequired = ref(false)
const password = ref('')
const unlockFormId = useId()
const {busy, error, run} = useAction()
let active = true
let pendingPassword: string | undefined

onMounted(() => load(takeSharePassword(sharePath)))
onScopeDispose(() => {
  active = false
  if (!auth.user) { keepSharePassword(sharePath, pendingPassword) }
})

async function load(candidate?: string): Promise<void> {
  await run(async () => {
    const session = auth.sessionGeneration
    pendingPassword = candidate
    try {
      if (candidate) {
        await MediaAPI.unlockSharedClip(id, token, candidate)
      }
      clip.value = await MediaAPI.sharedClip(id, token)
      passwordRequired.value = false
      password.value = ''
    } catch (cause) {
      if (cause instanceof ApiError && cause.status === 401 && active && route.fullPath === returnTo && session === auth.sessionGeneration) {
        keepSharePassword(sharePath, candidate)
        if (auth.user) { auth.expireSession() }
        await router.replace({path: '/login', query: {returnTo}})
        return
      }
      if (cause instanceof ApiError && (cause.status === 404 || cause.status === 410)) {
        unavailable.value = true
        password.value = ''
        return
      }
      if (cause instanceof ApiError && cause.code === 'LIBRARY_CLIP_SHARE_PASSWORD_REQUIRED') {
        passwordRequired.value = true
        return
      }
      if (cause instanceof ApiError && cause.code === 'LIBRARY_CLIP_SHARE_PASSWORD_INVALID') {
        passwordRequired.value = true
      }
      throw cause
    } finally {
      pendingPassword = undefined
    }
  })
}

async function unlock(): Promise<void> {
  if (!busy.value && password.value) {
    await load(password.value)
  }
}
</script>

<style scoped>
.shared-clip {
  max-width: 560px;
  margin-inline: auto;
}

.share-cover-loading { position: absolute; inset: 0; }
.share-duration-loading { position: absolute; inset-inline-end: 10px; inset-block-end: 10px; }
</style>
