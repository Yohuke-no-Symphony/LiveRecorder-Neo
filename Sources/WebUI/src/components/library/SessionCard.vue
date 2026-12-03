<template>
  <v-card class="session-card" :class="{ 'is-selected': selected }" @contextmenu="openContextMenu"
          @keydown="onMenuKeydown">
    <router-link v-slot="{ href, navigate }" :to="destination" custom>
      <component :is="buttonAction ? 'button' : 'a'" :href="buttonAction ? undefined : href"
                 :type="buttonAction ? 'button' : undefined" :disabled="buttonAction ? disabled : undefined"
                 class="session-link" :role="!pickMode && selectionMode ? 'button' : undefined"
                 :aria-haspopup="openInDialog && !selectionMode ? 'dialog' : undefined"
                 :aria-pressed="pickMode || selectionMode ? selected : undefined"
                 :aria-disabled="!pickMode && selectionMode && !canSelect ? true : undefined"
                 @click="onClick($event, navigate)" @keydown.space="onSelectionKeydown">
        <div class="session-cover">
          <v-img :src="imageSource" :aspect-ratio="4 / 3" cover @error="retry" @load="loaded">
            <template #error>
              <div class="cover-fallback">
                <v-icon icon="mdi-play-box-outline" size="40"/>
              </div>
            </template>
          </v-img>
          <div class="cover-top">
            <v-chip v-if="isRecording" color="error" variant="flat" size="x-small"
                    prepend-icon="mdi-record">{{ t('components.status.recording') }}
            </v-chip>
          </div>
          <v-chip v-if="pickMode && selected" class="session-current" color="primary" variant="flat" size="x-small"
                  prepend-icon="mdi-check">{{ t('components.library.currentSession') }}
          </v-chip>
          <v-chip v-if="recordingSession?.isPermanent" class="permanent-badge" color="primary" variant="flat" size="x-small"
                  prepend-icon="mdi-shield-check-outline">{{ t('shell.retention.permanent') }}
          </v-chip>
          <span class="duration mono">{{ duration }}</span>
          <div class="cover-play">
            <v-icon :icon="pickMode ? 'mdi-check' : openInDialog ? 'mdi-chart-timeline-variant' : 'mdi-play'" size="34"/>
          </div>
        </div>
        <div class="session-info">
          <h3 class="session-title">{{ session.title || t('components.library.unnamedSession') }}</h3>
          <div class="d-flex align-center justify-space-between ga-2">
            <span class="text-caption muted text-truncate">{{ streamerName || formatDate(session.startedAtUtc) }}</span>
            <v-icon v-if="session.hasDanmu" icon="mdi-comment-text-outline" size="15" color="secondary"
                    :aria-label="t('components.library.hasDanmu')"/>
          </div>
          <div v-if="streamerName" class="text-caption muted">{{ formatDate(session.startedAtUtc) }}</div>
          <SessionExpiry v-if="recordingSession" :session="recordingSession"/>
          <div v-else-if="'mediaState' in session && (archiveLink || session.mediaState !== 'Available')" class="text-caption muted">
            {{ t(`archives.media.${session.mediaState}`) }}
          </div>
        </div>
      </component>
    </router-link>
    <v-checkbox-btn v-if="selectionMode && !pickMode" class="session-select" :model-value="selected"
                    :disabled="disabled || !canSelect"
                    :aria-label="t('components.library.selectSession', { title: session.title || t('components.library.unnamedSession') })"
                    @update:model-value="emit('toggle')"/>
    <v-btn v-if="allowActions && !pickMode" class="session-actions" icon="mdi-dots-horizontal" size="small"
           variant="flat" :disabled="disabled" aria-haspopup="menu"
           :aria-label="t('components.library.actionsForSession', { title: session.title || t('components.library.unnamedSession') })"
           @click.stop="emit('actions', $event)"/>
  </v-card>
</template>

<script setup lang="ts">
import {useI18n} from 'vue-i18n'
import {computed} from 'vue'
import {MediaAPI} from '@/apis/MediaAPI'
import {LiveArchiveAPI} from '@/apis/LiveArchiveAPI'
import {useRetryableImage} from '@/composables/useRetryableImage'
import type {BroadcastSession} from '@/models/media'
import type {LiveArchiveSession} from '@/models/liveArchive'
import {formatDate, formatDuration} from '@/utilities/format'
import SessionExpiry from './SessionExpiry.vue'

const {t} = useI18n()

const props = defineProps<{
  session: BroadcastSession | LiveArchiveSession;
  streamerName?: string;
  allowActions?: boolean;
  selectionMode?: boolean;
  pickMode?: boolean;
  openInDialog?: boolean;
  archiveLink?: boolean;
  selected?: boolean;
  canSelect?: boolean;
  disabled?: boolean
}>()
const {imageSource, retry, loaded} = useRetryableImage(() => 'archiveState' in props.session
  ? LiveArchiveAPI.cover(props.session.id) : MediaAPI.cover(props.session.id))
const emit = defineEmits<{ actions: [event: MouseEvent | KeyboardEvent]; toggle: []; pick: []; open: [button: HTMLElement] }>()
const buttonAction = computed(() => props.pickMode || props.openInDialog)
const destination = computed(() => props.archiveLink ? {name: 'archive-live-session', params: {id: props.session.id}} : `/sessions/${props.session.id}`)
const recordingSession = computed(() => 'lastMediaAtUtc' in props.session ? props.session : undefined)
const isRecording = computed(() => recordingSession.value ? recordingSession.value.state.toLowerCase() === 'recording' : !props.session.endedAtUtc)
const duration = computed(() => {
  const session = props.session
  return formatDuration('durationMs' in session ? session.durationMs : Math.max(0,
    new Date(session.endedAtUtc ?? session.lastMediaAtUtc).getTime() - new Date(session.startedAtUtc).getTime()))
})

function onClick(event: MouseEvent, navigate: (event?: MouseEvent) => unknown): void {
  if (props.disabled) {
    event.preventDefault();
    return
  }
  if (props.pickMode) {
    event.preventDefault();
    emit('pick');
    return
  }
  if (!props.selectionMode) {
    if (props.openInDialog) {
      event.preventDefault()
      emit('open', event.currentTarget as HTMLElement)
      return
    }
    navigate(event);
    return
  }
  event.preventDefault()
  if (props.canSelect && !props.disabled) {
    emit('toggle')
  }
}

function onSelectionKeydown(event: KeyboardEvent): void {
  if (props.pickMode || !props.selectionMode) {
    return
  }
  event.preventDefault()
  if (props.canSelect && !props.disabled) {
    emit('toggle')
  }
}

function openContextMenu(event: MouseEvent): void {
  if (props.pickMode || !props.allowActions) {
    return
  }
  event.preventDefault()
  event.stopPropagation()
  if (!props.disabled) {
    emit('actions', event)
  }
}

function onMenuKeydown(event: KeyboardEvent): void {
  if (event.key !== 'ContextMenu' && !(event.shiftKey && event.key === 'F10')) {
    return
  }
  if (props.pickMode || !props.allowActions) {
    return
  }
  event.preventDefault()
  event.stopPropagation()
  if (!props.disabled) {
    emit('actions', event)
  }
}
</script>

<style scoped src="./sessionCardLayout.css"></style>

<style scoped>
.session-card {
  position: relative;
  overflow: hidden;
  transition: transform .18s ease, border-color .18s ease;
}

.session-card:hover {
  transform: translateY(-3px);
  border-color: rgba(var(--v-theme-primary), .4);
}

.session-card.is-selected {
  border-color: rgb(var(--v-theme-primary));
  box-shadow: 0 0 0 1px rgb(var(--v-theme-primary));
}

.session-link {
  display: block;
  width: 100%;
  color: inherit;
  text-decoration: none;
  text-align: left;
}

button.session-link {
  border: 0;
  background: transparent;
  font: inherit;
  cursor: pointer;
}

button.session-link:disabled {
  cursor: default;
  opacity: .5;
}

.session-link:focus-visible {
  outline: 2px solid rgb(var(--v-theme-primary));
  outline-offset: -3px;
}

.session-actions,
.duration {
  -webkit-backdrop-filter: var(--ui-backdrop-blur);
  backdrop-filter: var(--ui-backdrop-blur);
}

.session-actions {
  position: absolute;
  top: 8px;
  right: 8px;
  color: white;
  background: #0008;
}

.session-current {
  position: absolute;
  top: 8px;
  right: 8px;
}

.session-select {
  position: absolute;
  top: 8px;
  left: 8px;
  border-radius: 6px;
  background: rgb(var(--v-theme-surface));
}

.session-card:has(.session-select) .cover-top {
  top: 56px;
}

.cover-fallback {
  display: grid;
  place-items: center;
  height: 100%;
  color: rgba(var(--v-theme-on-surface), .15);
}

.cover-top {
  position: absolute;
  left: 12px;
  top: 12px;
}

.permanent-badge {
  position: absolute;
  left: 12px;
  bottom: 10px;
}

.duration {
  position: absolute;
  bottom: 10px;
  right: 10px;
  font-size: .7rem;
  color: white;
  border-radius: 5px;
  padding: 3px 6px;
  background: #000a;
}

.cover-play {
  display: grid;
  place-items: center;
  position: absolute;
  inset: 0;
  opacity: 0;
  color: white;
  background: #0003;
  transition: opacity .18s;
}

.session-card:hover .cover-play {
  opacity: 1;
}

</style>
