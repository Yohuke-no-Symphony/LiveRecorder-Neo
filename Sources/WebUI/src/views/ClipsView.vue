<template>
  <PageHeader :title="t('views.clips.mine')">
    <v-btn variant="outlined" to="/jobs" prepend-icon="mdi-progress-clock">{{ t('views.common.jobs') }}</v-btn>
  </PageHeader>
  <ContentLoadError v-if="error" :message="error" @retry="load"/>
  <ClipGridLoading v-if="!clips && !error" :label="t('views.clips.mine')"/>
  <div v-else-if="clips?.length" class="media-grid">
    <ClipCard v-for="clip in clips" :key="clip.id" :clip="clip" @preview="preview(clip)" @share="sharingClip = clip"
              @trash="selected = clip"/>
  </div>
  <EmptyState v-else-if="clips" :title="t('views.clips.empty')" icon="mdi-content-cut">
    <v-btn color="primary" to="/">{{ t('views.clips.browse') }}</v-btn>
  </EmptyState>
  <ConfirmDialog :model-value="!!selected" :title="t('views.clips.trashConfirm')" :message="selected?.title"
                 :action-label="t('views.common.moveToTrash')" :busy="loading || deleting" :error="deleteError"
                 @update:model-value="!$event && (selected = undefined)" @confirm="deleteClip"/>
  <ClipPreviewDialog v-model="previewOpen" :clip="previewedClip"/>
  <ClipShareDialog v-if="sharingClip" :clip="sharingClip" :model-value="true"
                   @update:model-value="!$event && (sharingClip = undefined)"/>
</template>

<script setup lang="ts">
import {useI18n} from 'vue-i18n'
import {ref} from 'vue'
import {MediaAPI} from '@/apis/MediaAPI'
import {useAuthStore} from '@/stores/auth'
import {useAction} from '@/composables/useAction'
import {useContentResource} from '@/composables/useContentResource'
import {usePolling} from '@/composables/usePolling'
import type {Clip} from '@/models/media'
import ClipCard from '@/components/clips/ClipCard.vue'
import ClipShareDialog from '@/components/clips/ClipShareDialog.vue'
import PageHeader from '@/components/common/PageHeader.vue'
import EmptyState from '@/components/common/EmptyState.vue'
import ClipGridLoading from '@/components/clips/ClipGridLoading.vue'
import ContentLoadError from '@/components/common/ContentLoadError.vue'
import ConfirmDialog from '@/components/common/ConfirmDialog.vue'
import ClipPreviewDialog from '@/components/player/ClipPreviewDialog.vue'

const {t} = useI18n()

const auth = useAuthStore()
const {data: clips, loading, error, load} = useContentResource(MediaAPI.clips)
const selected = ref<Clip>()
const previewedClip = ref<Clip>()
const previewOpen = ref(false)
const sharingClip = ref<Clip>()
const {busy: deleting, error: deleteError, run: runDelete} = useAction()

async function deleteClip(): Promise<void> {
  const clip = selected.value
  if (!clip || loading.value || deleting.value) {
    return
  }
  await runDelete(async () => {
    await MediaAPI.deleteClip(clip.id)
    clips.value = clips.value?.filter(item => item.id !== clip.id)
    selected.value = undefined
    await load()
  })
}

function preview(clip: Clip): void {
  if (!auth.canViewRecordings || clip.isTrashed || new Date(clip.expiresAtUtc).getTime() <= Date.now()) {
    return
  }
  previewedClip.value = clip
  previewOpen.value = true
}

usePolling(async () => {
  if (!selected.value && !deleting.value) {
    await load()
  }
}, 10000)
</script>
