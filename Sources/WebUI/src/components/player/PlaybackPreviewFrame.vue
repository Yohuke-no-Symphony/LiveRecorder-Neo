<template>
  <div class="preview-frame">
    <video ref="video" crossorigin="use-credentials" muted playsinline preload="metadata"/>
    <canvas v-show="hasFrame" ref="frame" class="preview-image"/>
    <div v-if="!hasFrame || gap || error" class="preview-placeholder" :class="{ 'preview-loading': loading }">
      <span v-if="gap">{{ t('components.events.gap') }}</span>
      <span v-else-if="error">{{ t('components.player.loadFailed') }}</span>
    </div>
  </div>
</template>

<script setup lang="ts">
import {onBeforeUnmount, ref, watch} from 'vue'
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
const FRAME_WIDTH = 320

const {t} = useI18n()
const video = ref<HTMLVideoElement>()
const frame = ref<HTMLCanvasElement>()
const hasFrame = ref(false)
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

let timer: ReturnType<typeof setTimeout> | undefined

function captureFrame(): void {
  const element = video.value
  const image = frame.value
  if (!element || !image || gap.value || error.value || element.seeking || element.readyState < 2 || !element.videoWidth || !element.videoHeight) {
    return
  }
  const context = image.getContext('2d')
  if (!context) {
    return
  }
  const width = Math.min(FRAME_WIDTH, element.videoWidth)
  const height = Math.max(1, Math.round(width * element.videoHeight / element.videoWidth))
  if (image.width !== width || image.height !== height) {
    image.width = width
    image.height = height
  }
  context.drawImage(element, 0, 0, width, height)
  hasFrame.value = true
}

function queueFrame(): void {
  if (loading.value || timer !== undefined || props.offsetMs === currentMs.value) {
    return
  }
  timer = setTimeout(() => {
    timer = undefined
    if (!loading.value && props.offsetMs !== currentMs.value) {
      void seek(props.offsetMs)
    }
  }, FRAME_INTERVAL_MS)
}

watch(() => props.offsetMs, queueFrame)
watch(loading, value => {
  if (!value) {
    captureFrame()
    queueFrame()
  }
}, {flush: 'post'})
onBeforeUnmount(() => {
  clearTimeout(timer)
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

video, .preview-image {
  position: absolute;
  inset: 0;
  display: block;
  width: 100%;
  height: 100%;
  object-fit: contain;
}

.preview-image {
  background: #000;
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
