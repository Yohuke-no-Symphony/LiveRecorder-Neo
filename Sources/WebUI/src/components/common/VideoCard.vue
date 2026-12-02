<template>
  <VideoCardFrame :to="to" :title="title">
    <template #cover>
      <v-img v-if="imageSource" :src="imageSource" :aspect-ratio="4 / 3" alt="" cover @error="retry" @load="loaded">
        <template #error>
          <v-icon class="video-card-fallback" icon="mdi-play-box-outline" size="40" aria-hidden="true"/>
        </template>
      </v-img>
      <v-icon v-else class="video-card-fallback" icon="mdi-play-box-outline" size="40" aria-hidden="true"/>
      <span class="video-card-duration mono">{{ formatDuration(durationMs) }}</span>
      <span v-if="to" class="video-card-overlay" aria-hidden="true"><v-icon :icon="linkIcon" size="34"/></span>
    </template>
    <component :is="heading" class="video-card-title" :title="title">{{ title }}</component>
    <div v-if="$slots.metadata" class="video-card-metadata muted"><slot name="metadata"/></div>
    <slot/>
    <template v-if="$slots.actions" #actions><slot name="actions"/></template>
  </VideoCardFrame>
</template>

<script setup lang="ts">
import type {RouteLocationRaw} from 'vue-router'
import VideoCardFrame from './VideoCardFrame.vue'
import {useRetryableImage} from '@/composables/useRetryableImage'
import {formatDuration} from '@/utilities/format'

const props = withDefaults(defineProps<{
  title: string
  durationMs: number
  coverUrl?: string
  to?: RouteLocationRaw
  heading?: 'h2' | 'h3'
  linkIcon?: string
}>(), {heading: 'h3', linkIcon: 'mdi-play'})
const {imageSource, retry, loaded} = useRetryableImage(() => props.coverUrl)
</script>

<style scoped>
.video-card-fallback {
  position: absolute;
  inset: 0;
  margin: auto;
  color: rgba(var(--v-theme-on-surface), .28);
}

.video-card-duration {
  position: absolute;
  right: 10px;
  bottom: 10px;
  padding: 3px 6px;
  border-radius: 5px;
  background: #000a;
  -webkit-backdrop-filter: var(--ui-backdrop-blur);
  backdrop-filter: var(--ui-backdrop-blur);
  color: white;
  font-size: .7rem;
}

.video-card-overlay {
  display: grid;
  place-items: center;
  position: absolute;
  inset: 0;
  opacity: 0;
  color: white;
  background: #0003;
  transition: opacity .18s;
}

.video-card-title {
  display: -webkit-box;
  -webkit-box-orient: vertical;
  -webkit-line-clamp: 2;
  overflow: hidden;
  overflow-wrap: anywhere;
  margin: 0;
  font-size: .94rem;
  font-weight: 550;
  line-height: 1.4;
}

.video-card-metadata {
  display: flex;
  flex-wrap: wrap;
  justify-content: space-between;
  gap: 4px 12px;
  overflow-wrap: anywhere;
  font-size: .75rem;
  line-height: 1.5;
}
</style>
