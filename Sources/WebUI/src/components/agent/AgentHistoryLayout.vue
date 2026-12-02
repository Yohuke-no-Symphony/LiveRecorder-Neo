<template>
  <div ref="layout" class="agent-layout" :class="{ 'is-resizing': drag }">
    <button v-if="open" type="button" class="agent-backdrop" :aria-label="t('agentChat.close')" @click="open = false"/>
    <aside id="agent-history" class="agent-history" :class="{ 'is-open': open }"
           :style="{ flexBasis: width + 'px' }" :aria-label="t('agentChat.history')">
      <slot name="history"/>
    </aside>
    <div class="agent-splitter" role="separator" tabindex="0" aria-orientation="vertical" aria-controls="agent-history"
         :aria-label="t('agentChat.resizeHistory')" :title="t('agentChat.resizeHistory')"
         :aria-valuemin="MIN_WIDTH" :aria-valuemax="maxWidth" :aria-valuenow="width"
         @pointerdown="startDrag" @pointermove="moveDrag" @lostpointercapture="endDrag"
         @keydown.left.prevent="resize(width - 16)" @keydown.right.prevent="resize(width + 16)"
         @keydown.home.prevent="resize(MIN_WIDTH)" @keydown.end.prevent="resize(maxWidth)"/>
    <slot/>
  </div>
</template>

<script setup lang="ts">
import {computed, onMounted, onScopeDispose, ref} from 'vue'
import {useI18n} from 'vue-i18n'

const {t} = useI18n()
const open = defineModel<boolean>('open', {required: true})
const MIN_WIDTH = 180
const layout = ref<HTMLElement>()
const layoutWidth = ref(0)
const preferredWidth = ref<number>()
const maxWidth = computed(() => Math.max(MIN_WIDTH, Math.min(520, Math.floor(layoutWidth.value * .45))))
const width = computed(() => clamp(preferredWidth.value ?? Math.min(272, layoutWidth.value * .2)))
const drag = ref<{pointerId: number; startX: number; startWidth: number}>()
let observer: ResizeObserver | undefined

function clamp(value: number): number {
  return Math.max(MIN_WIDTH, Math.min(maxWidth.value, Math.round(value)))
}

function resize(value: number): void {
  preferredWidth.value = clamp(value)
}

function startDrag(event: PointerEvent): void {
  if (event.button !== 0 || drag.value) { return }
  const splitter = event.currentTarget as HTMLElement
  splitter.setPointerCapture(event.pointerId)
  drag.value = {pointerId: event.pointerId, startX: event.clientX, startWidth: width.value}
}

function moveDrag(event: PointerEvent): void {
  const active = drag.value
  if (active && active.pointerId === event.pointerId) {
    resize(active.startWidth + event.clientX - active.startX)
  }
}

function endDrag(event: PointerEvent): void {
  if (drag.value?.pointerId === event.pointerId) { drag.value = undefined }
}

onMounted(() => {
  const element = layout.value!
  layoutWidth.value = element.clientWidth
  if (typeof ResizeObserver !== 'undefined') {
    observer = new ResizeObserver(() => { layoutWidth.value = element.clientWidth })
    observer.observe(element)
  }
})
onScopeDispose(() => observer?.disconnect())
</script>

<style scoped>
.agent-layout {
  position: relative; display: flex; width: 100%; height: 100%; overflow: hidden;
  background: rgb(var(--v-theme-background)); color: rgb(var(--v-theme-on-background));
}
.agent-layout.is-resizing { cursor: col-resize; user-select: none; }
.agent-history {
  flex: none; display: flex; flex-direction: column; min-width: 0; padding: 13px 10px;
  background: rgb(var(--v-theme-background));
}
.agent-splitter {
  position: relative; z-index: 1; flex: 0 0 10px; margin-inline: -5px;
  cursor: col-resize; touch-action: none; user-select: none;
}
.agent-splitter::before {
  content: ''; position: absolute; inset-block: 0; inset-inline-start: 50%;
  width: 1px; background: rgba(var(--v-theme-on-background), .09);
}
.agent-splitter:is(:hover, :focus-visible)::before, .is-resizing .agent-splitter::before {
  width: 2px; background: rgb(var(--v-theme-primary));
}
.agent-backdrop { display: none; }
@container (max-width: 680px) {
  .agent-history, .agent-splitter { display: none; }
  .agent-backdrop { display: block; position: absolute; inset: 0; z-index: 3; background: rgba(0,0,0,.35); }
  .agent-history.is-open {
    display: flex; position: absolute; inset: 0 auto 0 0; z-index: 4; width: min(85%, 270px);
    border-inline-end: var(--agent-border);
  }
}
</style>
