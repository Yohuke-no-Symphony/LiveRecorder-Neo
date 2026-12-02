<template>
  <div class="agent-image-preview" :style="imageDimensions">
    <header>
      <v-btn v-if="showBack" icon="mdi-arrow-left" variant="text" size="small" :aria-label="t('agentChat.back')" @click="emit('back')"/>
      <CardHeader embedded :title="name">
        <template #actions>
          <v-btn icon="mdi-download-outline" variant="text" size="small" :href="downloadUrl ?? src" :download="name"
                 :aria-label="t('agentChat.download')" :title="t('agentChat.download')"/>
          <v-btn icon="mdi-close" variant="text" size="small" :aria-label="t('agentChat.close')" @click="emit('close')"/>
        </template>
      </CardHeader>
    </header>
    <p v-if="failed" role="alert" class="image-error">{{ t('agentChat.imageLoadFailed') }}</p>
    <div v-else ref="viewport" class="agent-image-viewport" :class="{'can-pan': canPan, dragging}"
         tabindex="0" role="group" :aria-label="t('agentChat.preview')"
         @wheel="onWheel" @pointerdown="startDrag" @pointermove="moveDrag" @pointerup="endDrag"
         @pointercancel="endDrag" @lostpointercapture="endDrag" @keydown="panWithKeys">
      <img ref="image" :src="src" :alt="name" draggable="false" :style="imageTransform" @load="loaded" @error="failed = true"/>
      <ContentLoading v-if="!naturalSize" class="image-loading"/>
    </div>
    <div v-if="!failed" class="image-controls">
      <v-btn icon="mdi-minus" size="small" variant="text" :aria-label="t('agentChat.zoomOut')" :title="t('agentChat.zoomOut')"
             :disabled="!naturalSize || zoom <= MIN_ZOOM" @click="setZoom(zoom / ZOOM_STEP)"/>
      <v-btn icon="mdi-fit-to-screen-outline" size="small" variant="text" :aria-label="t('agentChat.fitImage')" :title="t('agentChat.fitImage')"
             :disabled="!naturalSize" @click="resetView"/>
      <v-btn icon="mdi-plus" size="small" variant="text" :aria-label="t('agentChat.zoomIn')" :title="t('agentChat.zoomIn')"
             :disabled="!naturalSize || zoom >= MAX_ZOOM" @click="setZoom(zoom * ZOOM_STEP)"/>
    </div>
  </div>
</template>

<script setup lang="ts">
import {computed, nextTick, ref, watch} from 'vue'
import {useI18n} from 'vue-i18n'
import CardHeader from '@/components/common/CardHeader.vue'
import ContentLoading from '@/components/common/ContentLoading.vue'

const props = defineProps<{name: string; src: string; downloadUrl?: string; showBack?: boolean}>()
const emit = defineEmits<{close: []; back: []}>()
const {t} = useI18n()
const MIN_ZOOM = 0.25
const MAX_ZOOM = 8
const ZOOM_STEP = 1.5
const viewport = ref<HTMLElement>()
const image = ref<HTMLImageElement>()
const naturalSize = ref<{width: number; height: number}>()
const failed = ref(false)
const zoom = ref(1)
const pan = ref({x: 0, y: 0})
const available = ref({width: 0, height: 0})
const fitted = ref({width: 0, height: 0})
const dragging = ref(false)
let drag: {id: number; x: number; y: number} | undefined

const imageDimensions = computed(() => naturalSize.value && ({
  '--natural-width': naturalSize.value.width + 'px',
  '--image-ratio': naturalSize.value.width / naturalSize.value.height,
}))
const imageTransform = computed(() => ({
  transform: `translate(${pan.value.x}px, ${pan.value.y}px) scale(${zoom.value})`,
}))
const limit = computed(() => ({
  x: Math.max(0, (fitted.value.width * zoom.value - available.value.width) / 2),
  y: Math.max(0, (fitted.value.height * zoom.value - available.value.height) / 2),
}))
const canPan = computed(() => limit.value.x > 0 || limit.value.y > 0)
const clamp = (value: number, min: number, max: number) => Math.min(max, Math.max(min, value))

function panTo(x: number, y: number) {
  pan.value = {x: clamp(x, -limit.value.x, limit.value.x), y: clamp(y, -limit.value.y, limit.value.y)}
}
function measure() {
  if (!viewport.value || !image.value) { return }
  available.value = {width: viewport.value.clientWidth, height: viewport.value.clientHeight}
  fitted.value = {width: image.value.offsetWidth, height: image.value.offsetHeight}
  panTo(pan.value.x, pan.value.y)
}
async function loaded() {
  if (!image.value?.naturalWidth || !image.value.naturalHeight) { return }
  naturalSize.value = {width: image.value.naturalWidth, height: image.value.naturalHeight}
  await nextTick()
  measure()
}
function resetView() {
  zoom.value = 1
  pan.value = {x: 0, y: 0}
}
function setZoom(value: number, anchorX = 0, anchorY = 0) {
  const next = clamp(value, MIN_ZOOM, MAX_ZOOM)
  const ratio = next / zoom.value
  zoom.value = next
  panTo(anchorX + (pan.value.x - anchorX) * ratio, anchorY + (pan.value.y - anchorY) * ratio)
}
function onWheel(event: WheelEvent) {
  if (!(event.ctrlKey || event.metaKey) || !naturalSize.value || !viewport.value) { return }
  event.preventDefault()
  const rect = viewport.value.getBoundingClientRect()
  const unit = event.deltaMode === 1 ? 16 : event.deltaMode === 2 ? rect.height : 1
  setZoom(zoom.value * Math.exp(-event.deltaY * unit * .002),
    event.clientX - rect.left - rect.width / 2, event.clientY - rect.top - rect.height / 2)
}
function startDrag(event: PointerEvent) {
  if (!viewport.value || drag || event.button !== 0 || !canPan.value) { return }
  viewport.value.setPointerCapture(event.pointerId)
  drag = {id: event.pointerId, x: event.clientX, y: event.clientY}
  dragging.value = true
}
function moveDrag(event: PointerEvent) {
  if (!drag || event.pointerId !== drag.id) { return }
  panTo(pan.value.x + event.clientX - drag.x, pan.value.y + event.clientY - drag.y)
  drag.x = event.clientX
  drag.y = event.clientY
}
function endDrag(event: PointerEvent) {
  if (!drag || event.pointerId !== drag.id) { return }
  drag = undefined
  dragging.value = false
  if (viewport.value?.hasPointerCapture(event.pointerId)) { viewport.value.releasePointerCapture(event.pointerId) }
}
function panWithKeys(event: KeyboardEvent) {
  if (!canPan.value) { return }
  const step = 40
  switch (event.key) {
    case 'ArrowLeft': panTo(pan.value.x + step, pan.value.y); break
    case 'ArrowRight': panTo(pan.value.x - step, pan.value.y); break
    case 'ArrowUp': panTo(pan.value.x, pan.value.y + step); break
    case 'ArrowDown': panTo(pan.value.x, pan.value.y - step); break
    default: return
  }
  event.preventDefault()
}
watch(() => props.src, () => {
  failed.value = false
  naturalSize.value = undefined
  resetView()
})
watch([viewport, image], ([area, picture], _, onCleanup) => {
  if (!area || !picture || typeof ResizeObserver === 'undefined') { return }
  const observer = new ResizeObserver(measure)
  observer.observe(area)
  observer.observe(picture)
  onCleanup(() => observer.disconnect())
}, {flush: 'post'})
</script>

<style scoped>
.agent-image-preview {
  --header-height: 52px;
  --controls-height: 44px;
  --image-max-height: max(1px, calc(100dvh - 48px - var(--header-height) - var(--controls-height)));
  --image-fit-width: min(var(--natural-width, 24rem), calc(var(--image-max-height) * var(--image-ratio, 1.5)), calc(100vw - 48px));
  width: max(min(18rem, calc(100vw - 48px)), var(--image-fit-width));
  max-width: 100%;
  min-width: 0;
  overflow: hidden;
  border-radius: 14px;
  background: rgb(var(--v-theme-surface));
}
header { display: flex; align-items: center; gap: 4px; height: var(--header-height); padding-inline: var(--ui-card-padding); }
header .card-header { flex: 1; min-width: 0; flex-wrap: nowrap; }
.agent-image-viewport { position: relative; display: grid; grid-template-columns: minmax(0, 1fr); place-items: center; overflow: hidden; background: rgba(var(--v-theme-on-surface), .045); }
.agent-image-viewport:focus-visible { outline: 2px solid rgb(var(--v-theme-primary)); outline-offset: -2px; }
.agent-image-viewport.can-pan { cursor: grab; touch-action: none; }
.agent-image-viewport.dragging { cursor: grabbing; }
.agent-image-viewport img { display: block; width: auto; height: auto; max-width: 100%; max-height: var(--image-max-height); pointer-events: none; user-select: none; }
.image-loading { position: absolute; inset: 0; }
.agent-image-viewport:has(.image-loading) { min-height: min(10rem, var(--image-max-height)); }
.image-controls { display: flex; align-items: center; justify-content: center; gap: 4px; height: var(--controls-height); }
.image-error { margin: 0; padding: var(--ui-card-padding); }
</style>
