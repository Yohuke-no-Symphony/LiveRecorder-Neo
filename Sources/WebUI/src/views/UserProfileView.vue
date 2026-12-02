<template>
  <PageHeader :title="profile?.displayName ?? t('shell.nav.userProfile')">
    <template #avatar>
      <UserAvatar v-if="profile" :name="profile.displayName" :avatar-url="profile.avatarUrl" :size="58"/>
      <ContentLoading v-else-if="!error" :label="t('shell.nav.userProfile')">
        <SkeletonBlock width="58px" height="58px" rounded="50%"/>
      </ContentLoading>
    </template>
    <v-btn v-if="profile && profile.id === auth.user?.id" variant="tonal" to="/account">
      {{ t('shell.nav.account') }}
    </v-btn>
  </PageHeader>
  <ContentLoadError v-if="error" :message="error" @retry="loadProfile"/>
  <section v-if="profile || auth.canViewRecordings" :aria-labelledby="sharesHeadingId" class="profile-shares">
    <h2 :id="sharesHeadingId" class="section-heading mb-0">{{ t('sharing.profileShares') }}</h2>
    <ContentCard v-if="!auth.canViewRecordings">
      <p class="text-body-2 muted">{{ t('sharing.profilePermission') }}</p>
    </ContentCard>
    <template v-else>
      <ClipGridLoading v-if="!shares && !shareError" compact :label="t('sharing.profileShares')"/>
      <ul v-if="shares?.length" class="media-grid profile-share-grid" role="list">
        <li v-for="share in shares" :key="share.id">
          <VideoCard class="flex-grow-1" :title="share.title" :duration-ms="share.durationMs"
                     :cover-url="MediaAPI.sharedClipCover(share.id, share.token)" link-icon="mdi-arrow-right"
                     :to="{name: 'shared-clip', params: {id: share.id, token: share.token}}">
            <template #metadata>
              <span>{{ formatBytes(share.bytes) }}</span>
              <time :datetime="share.createdAtUtc">{{ formatDate(share.createdAtUtc) }}</time>
            </template>
          </VideoCard>
        </li>
      </ul>
      <v-alert v-if="shareError" type="error">{{ shareError }}</v-alert>
      <EmptyState v-else-if="shares && !shares.length" :title="t('sharing.noProfileShares')" icon="mdi-share-variant-outline"/>
      <CardActions v-if="cursor || shareError" embedded>
        <v-btn variant="tonal" color="primary" :loading="loadingShares" @click="loadShares">
          {{ t(shareError ? 'views.common.retry' : 'sharing.moreProfileShares') }}
        </v-btn>
      </CardActions>
    </template>
  </section>
</template>

<script setup lang="ts">
import {onMounted, onScopeDispose, ref, useId, watch} from 'vue'
import {useI18n} from 'vue-i18n'
import {useRoute} from 'vue-router'
import {AuthAPI} from '@/apis/AuthAPI'
import {MediaAPI} from '@/apis/MediaAPI'
import CardActions from '@/components/common/CardActions.vue'
import ClipGridLoading from '@/components/clips/ClipGridLoading.vue'
import ContentCard from '@/components/common/ContentCard.vue'
import ContentLoadError from '@/components/common/ContentLoadError.vue'
import ContentLoading from '@/components/common/ContentLoading.vue'
import SkeletonBlock from '@/components/common/SkeletonBlock.vue'
import EmptyState from '@/components/common/EmptyState.vue'
import PageHeader from '@/components/common/PageHeader.vue'
import UserAvatar from '@/components/common/UserAvatar.vue'
import VideoCard from '@/components/common/VideoCard.vue'
import {useContentResource} from '@/composables/useContentResource'
import type {PublicClipShare, PublicClipShareCursor} from '@/models/clipShare'
import {useAuthStore} from '@/stores/auth'
import {formatBytes, formatDate} from '@/utilities/format'

const {t} = useI18n()
const route = useRoute()
const auth = useAuthStore()
const userId = String(route.params.userId)
const sharesHeadingId = useId()
const {data: profile, error, load: loadProfile} = useContentResource(() => AuthAPI.publicProfile(userId))
const shares = ref<PublicClipShare[]>()
const cursor = ref<PublicClipShareCursor | null>(null)
const loadingShares = ref(false)
const shareError = ref('')
let shareRequest = 0

onMounted(loadProfile)
watch(() => auth.canViewRecordings, canView => {
  shareRequest++
  shares.value = undefined
  cursor.value = null
  loadingShares.value = false
  shareError.value = ''
  if (canView) { void loadShares() }
}, {immediate: true})
onScopeDispose(() => { shareRequest++ })

async function loadShares(): Promise<void> {
  if (loadingShares.value || !auth.canViewRecordings) { return }
  const request = ++shareRequest
  loadingShares.value = true
  shareError.value = ''
  try {
    const result = await MediaAPI.publicClipShares(userId, cursor.value)
    if (request !== shareRequest) { return }
    shares.value = [...(shares.value ?? []), ...result.items]
    cursor.value = result.nextCursor
  } catch (cause) {
    if (request === shareRequest) { shareError.value = cause instanceof Error ? cause.message : t('components.common.operationFailed') }
  } finally {
    if (request === shareRequest) { loadingShares.value = false }
  }
}
</script>

<style scoped>
:deep(.page-title) {
  overflow-wrap: anywhere;
}

.profile-shares {
  display: flex;
  flex-direction: column;
  gap: var(--ui-layout-gap);
}

.profile-share-grid {
  list-style: none;
  margin: 0;
  padding: 0;
}

.profile-share-grid > li {
  display: flex;
  min-width: 0;
}
</style>
