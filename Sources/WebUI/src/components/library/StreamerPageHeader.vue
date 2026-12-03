<template>
  <PageHeader class="streamer-heading" :title="streamer?.name || fallbackTitle"
              :eyebrow="streamer ? t('views.streamer.room', {roomId: streamer.roomId}) : undefined">
    <template #avatar>
      <UserAvatar v-if="streamer" :name="streamer.name" :avatar-url="MediaAPI.avatar(streamer.id)" :size="66"/>
      <SkeletonBlock v-else-if="loading" width="66px" height="66px" rounded="50%"/>
    </template>
    <StatusChip v-if="streamer?.isLive" status="live"/>
    <v-btn variant="outlined" prepend-icon="mdi-arrow-left" :to="backTo">{{ backLabel }}</v-btn>
  </PageHeader>
</template>

<script setup lang="ts">
import {useI18n} from 'vue-i18n'
import type {StreamerIdentity} from '@/models/media'
import {MediaAPI} from '@/apis/MediaAPI'
import PageHeader from '@/components/common/PageHeader.vue'
import UserAvatar from '@/components/common/UserAvatar.vue'
import SkeletonBlock from '@/components/common/SkeletonBlock.vue'
import StatusChip from '@/components/common/StatusChip.vue'

defineProps<{
  streamer?: StreamerIdentity
  loading?: boolean
  fallbackTitle: string
  backTo: string
  backLabel: string
}>()
const {t} = useI18n()
</script>

<style scoped>
.streamer-heading :deep(.page-title) {
  overflow-wrap: anywhere;
}
.streamer-heading :deep(.page-actions) {
  width: auto;
  margin-inline-start: auto;
}
</style>
