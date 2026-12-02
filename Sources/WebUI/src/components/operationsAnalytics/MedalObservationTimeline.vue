<template>
  <div class="medal-timeline">
    <div ref="track" class="timeline-track" role="slider" tabindex="0"
         :aria-label="t('audienceMedals.timeline')" aria-orientation="horizontal"
         :aria-valuemin="1" :aria-valuemax="markers.length" :aria-valuenow="selected + 1"
         :aria-valuetext="date(markers[selected]!.observedAtUtc) + ' · ' + t('audienceMedals.status.' + markers[selected]!.status)"
         @keydown="onKey" @pointerdown="start" @pointermove="move"
         @pointerup="finish" @pointercancel="finish" @lostpointercapture="finish">
      <div class="timeline-line">
        <span class="timeline-progress" :style="{ width: position(cursorTime) }"/>
        <span v-for="(point, index) in times" :key="markers[index]!.id" class="timeline-mark"
              :data-index="index" :style="{ left: position(point) }" aria-hidden="true"/>
        <span class="timeline-thumb" :style="{ left: position(cursorTime) }"/>
      </div>
    </div>
    <div class="timeline-bounds text-caption text-medium-emphasis">
      <time>{{ date(markers[0]!.observedAtUtc) }}</time>
      <time>{{ date(markers[markers.length - 1]!.observedAtUtc) }}</time>
    </div>
    <output v-if="cursorTime !== times[selected]" class="timeline-cursor text-caption">
      {{ date(new Date(cursorTime).toISOString()) }}
    </output>
  </div>
</template>

<script setup lang="ts">
import { computed, ref, useTemplateRef } from 'vue'
import { useI18n } from 'vue-i18n'
import type { AudienceMedalMarker } from '@/models/audienceMedals'
import { reportingTime } from './reportDisplay'

const props = defineProps<{ markers: AudienceMedalMarker[]; timeZone: string }>()
const selected = defineModel<number>({ required: true })
const { t, locale } = useI18n()
const track = useTemplateRef<HTMLDivElement>('track')
const times = computed(() => props.markers.map(point => Date.parse(point.observedAtUtc)))
const first = computed(() => times.value[0]!)
const span = computed(() => times.value[times.value.length - 1]! - first.value)
const draggedTime = ref<number>()
const cursorTime = computed(() => draggedTime.value ?? times.value[selected.value]!)
const date = (time: string) => reportingTime(time, locale.value, props.timeZone)
const position = (time: number) => span.value ? (time - first.value) / span.value * 100 + '%' : '50%'
let pointer: number | undefined

function select(index: number): void
{
  draggedTime.value = undefined
  selected.value = index
}

function onKey(event: KeyboardEvent): void
{
  switch (event.key)
  {
    case 'Home': select(0); break
    case 'End': select(times.value.length - 1); break
    case 'ArrowLeft':
    case 'ArrowDown': select(Math.max(0, selected.value - 1)); break
    case 'ArrowRight':
    case 'ArrowUp': select(Math.min(times.value.length - 1, selected.value + 1)); break
    default: return
  }
  event.preventDefault()
}

function start(event: PointerEvent): void
{
  if (event.button !== 0 || pointer !== undefined || !track.value) { return }
  track.value.focus({ preventScroll: true })
  pointer = event.pointerId
  track.value.setPointerCapture(event.pointerId)
  const mark = event.target instanceof HTMLElement ? event.target.dataset.index : undefined
  if (mark !== undefined) { select(Number(mark)) }
  else { move(event) }
}

function move(event: PointerEvent): void
{
  if (pointer !== event.pointerId || !track.value) { return }
  const bounds = track.value.getBoundingClientRect()
  if (!bounds.width) { return }
  const fraction = Math.max(0, Math.min(1, (event.clientX - bounds.left) / bounds.width))
  const time = first.value + Math.round(fraction * span.value)
  let low = 0
  let high = times.value.length
  while (low < high)
  {
    const middle = Math.floor((low + high) / 2)
    if (times.value[middle]! <= time) { low = middle + 1 }
    else { high = middle }
  }
  draggedTime.value = time
  selected.value = Math.max(0, low - 1)
}

function finish(event: PointerEvent): void
{
  if (pointer === event.pointerId) { pointer = undefined }
}
</script>

<style scoped>
.medal-timeline { min-width: 0; }
.timeline-track {
  position: relative;
  display: flex;
  align-items: center;
  height: 32px;
  margin-inline: 8px;
  touch-action: pan-y;
  cursor: pointer;
  border-radius: 4px;
}
.timeline-track:focus-visible { outline: 2px solid rgb(var(--v-theme-primary)); outline-offset: 4px; }
.timeline-line {
  position: relative;
  width: 100%;
  height: 3px;
  background: rgba(var(--v-theme-on-surface), .22);
  border-radius: 2px;
}
.timeline-progress, .timeline-thumb { position: absolute; pointer-events: none; background: rgb(var(--v-theme-primary)); }
.timeline-progress { height: 100%; border-radius: inherit; }
.timeline-mark, .timeline-thumb { position: absolute; top: 50%; transform: translate(-50%, -50%); border-radius: 50%; }
.timeline-mark {
  width: 9px;
  height: 9px;
  background: rgb(var(--v-theme-surface));
  border: 2px solid rgb(var(--v-theme-primary));
}
.timeline-thumb {
  width: 15px;
  height: 15px;
  border: 2px solid rgb(var(--v-theme-surface));
  box-shadow: 0 0 0 1px rgb(var(--v-theme-primary));
}
.timeline-bounds { display: flex; justify-content: space-between; gap: 12px; font-variant-numeric: tabular-nums; }
.timeline-bounds time:last-child { text-align: end; }
.timeline-cursor { display: block; text-align: center; font-variant-numeric: tabular-nums; }
</style>
