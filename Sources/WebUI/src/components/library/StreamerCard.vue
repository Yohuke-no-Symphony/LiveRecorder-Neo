<template>
  <v-card :to="streamer && !pickMode ? (to ?? `/streamers/${streamer.id}`) : undefined" :tag="pickMode ? 'button' : undefined"
          :type="pickMode ? 'button' : undefined" class="streamer-card pa-5" :class="{ 'streamer-placeholder': loading }"
          :aria-hidden="loading || undefined" :inert="loading || undefined" @click="pickMode && emit('pick')">
    <div class="d-flex align-center justify-space-between mb-5">
      <v-avatar size="58" color="surface-variant">
        <v-img v-if="streamer" :src="MediaAPI.avatar(streamer.id)">
          <template #error>
            <v-icon icon="mdi-account" size="30"/>
          </template>
        </v-img>
        <SkeletonBlock v-else width="58px" height="58px" rounded="50%"/>
      </v-avatar>
      <span v-if="streamer?.isLive" class="live-dot" :aria-label="t('components.library.live')"/>
      <v-icon v-else-if="streamer" icon="mdi-chevron-right" size="18" class="muted"/>
      <SkeletonBlock v-else width="12px" height="12px"/>
    </div>
    <h3 class="text-body-1 font-weight-medium text-truncate">
      <template v-if="streamer">{{ streamer.name || t('components.library.room', {roomId: streamer.roomId}) }}</template>
      <SkeletonBlock v-else width="70%"/>
    </h3>
    <div class="text-caption muted mt-2">
      <template v-if="streamer">{{ t('components.library.room', {roomId: streamer.roomId}) }}</template>
      <SkeletonBlock v-else width="50%"/>
    </div>
  </v-card>
</template>

<script setup lang="ts">
import {useI18n} from 'vue-i18n'
import {MediaAPI} from '@/apis/MediaAPI'
import type {RouteLocationRaw} from 'vue-router'
import type {StreamerIdentity} from '@/models/media'
import SkeletonBlock from '@/components/common/SkeletonBlock.vue'

const {t} = useI18n()
defineProps<{streamer: StreamerIdentity; to?: RouteLocationRaw; pickMode?: boolean; loading?: false}
  | {loading: true; streamer?: never; to?: never; pickMode?: never}>()
const emit = defineEmits<{ pick: [] }>()
</script>

<style scoped>.streamer-card {
  transition: border-color .18s;
}

.streamer-card:hover {
  border-color: rgba(var(--v-theme-primary), .4);
}

.streamer-placeholder :is(h3, .text-caption) {
  display: flex;
  align-items: center;
  min-height: 1lh;
}

button.streamer-card {
  width: 100%;
  text-align: left;
  font: inherit;
}

.live-dot {
  width: 7px;
  height: 7px;
  border-radius: 50%;
  background: rgb(var(--v-theme-primary));
  box-shadow: 0 0 0 5px rgba(var(--v-theme-primary), .1);
}</style>
