<template>
  <div class="preview-frame">
    <video ref="video" crossorigin="use-credentials" muted playsinline preload="metadata"/>
    <div v-if="loading || gap || error" class="preview-placeholder" :class="{ 'preview-loading': loading }">
      <span v-if="gap">{{ t('components.events.gap') }}</span>
      <span v-else-if="error">{{ t('components.player.loadFailed') }}</span>
    </div>
  </div>
</template>

<script setup lang="ts">
import {onBeforeUnmount, onMounted, ref, watch} from 'vue'
import {useI18n} from 'vue-i18n'
import {usePlaybackController} from '@/composables/usePlaybackController'
import type {PlaybackWindow, TimelineGap} from '@/models/media'
import type {PlaybackLoadOptions} from '@/models/playbackLoadOptions'

const props = defineProps<{
  offsetMs: number;
  durationMs: number;
  gaps: TimelineGap[];
  isLive: boolean;
  loadWindow: (offsetMs: number, options?: PlaybackLoadOptions) => Promise<PlaybackWindow | undefined>;
}>()

const FRAME_INTERVAL_MS = 120
const IN_FLIGHT_FRAME_INTERVAL_MS = 600

const {t} = useI18n()
const video = ref<HTMLVideoElement>()
const currentMs = ref(props.offsetMs)
const {loading, gap, error, muted, seek} = usePlaybackController({
  video, currentMs, scrubbing: ref(false),
  durationMs: () => props.durationMs,
  gaps: () => props.gaps,
  isLive: () => props.isLive,
  initialOffsetMs: () => props.offsetMs,
  loadWindow: (offsetMs, options) => props.loadWindow(offsetMs, options),
})
muted.value = true

let lastSeekAt = 0
let timer: ReturnType<typeof setTimeout> | undefined

function clearTimer(): void {
  clearTimeout(timer)
  timer = undefined
}

function queueFrame(): void {
  if (timer !== undefined || props.offsetMs === currentMs.value) {
    return
  }
  const interval = loading.value ? IN_FLIGHT_FRAME_INTERVAL_MS : FRAME_INTERVAL_MS
  timer = setTimeout(() => {
    timer = undefined
    if (props.offsetMs !== currentMs.value) {
      lastSeekAt = performance.now()
      void seek(props.offsetMs)
    }
  }, Math.max(0, lastSeekAt + interval - performance.now()))
}

watch(() => props.offsetMs, queueFrame)
watch(loading, value => {
  if (!value) {
    clearTimer()
    queueFrame()
  }
})
onMounted(() => { lastSeekAt = performance.now() })
onBeforeUnmount(() => {
  clearTimer()
  const element = video.value
  if (element?.hasAttribute('src')) {
    element.removeAttribute('src')
    element.load()
  }
})
</script>

<style scoped>
.preview-frame {
  position: relative;
  aspect-ratio: 16 / 9;
  background: #000;
}

video {
  display: block;
  width: 100%;
  height: 100%;
  object-fit: contain;
}

.preview-placeholder {
  position: absolute;
  inset: 0;
  display: grid;
  place-items: center;
  padding: 6px;
  background: #101216;
  color: #c8ccd5;
  font-size: .75rem;
}

.preview-loading {
  background: #202630;
}
</style>
