<template>
  <v-card class="session-playback-sidebar">
    <v-tabs v-model="tab" grow density="compact" color="primary">
      <v-tab v-if="auth.canViewLiveArchives" value="events">{{ t('liveMarkers.eventsTab') }}</v-tab>
      <v-tab v-if="auth.canViewLiveArchives" value="translations">{{ t('translations.tab') }}</v-tab>
      <v-tab value="markers">{{ t('liveMarkers.recordsTab') }}</v-tab>
    </v-tabs>
    <section v-if="auth.canViewLiveArchives && tab === 'events' && eventTarget && !dismissed && (focusedEvent || targetUnavailable)"
             class="event-reference" :aria-label="t('agentChat.referencedEvent')">
      <header>
        <strong>{{ t('agentChat.referencedEvent') }}</strong>
        <v-btn size="x-small" variant="text" icon="mdi-close" :aria-label="t('agentChat.close')" @click="dismissed = true"/>
      </header>
      <EventMessageRow v-if="focusedEvent" :session-id="sessionId" :event="focusedEvent" @seek="emit('seek', $event)"/>
      <span v-else>{{ t('agentChat.eventUnavailable') }}</span>
    </section>
    <EventFeed v-if="auth.canViewLiveArchives" v-show="tab === 'events'" class="sidebar-panel" :active="tab === 'events'" :session-id="sessionId"
               :offset-ms="offsetMs" :enabled="hasDanmu" :is-live="isLive" :navigation-revision="navigationRevision"
               :retention-count="auth.user?.playbackEventRetentionCount ?? DEFAULT_PLAYBACK_EVENT_RETENTION_COUNT"
               @seek="emit('seek', $event)">
      <template #settings>
        <PlaybackEventSettings/>
      </template>
    </EventFeed>
    <SessionTranslationPanel v-if="auth.canViewLiveArchives" v-show="tab === 'translations'" class="sidebar-panel" :active="tab === 'translations'"
                             :session-id="sessionId" :duration-ms="durationMs" :offset-ms="offsetMs" :enabled="hasDanmu"
                             :is-live="isLive" :configuration-revision="configurationRevision"
                             @seek="emit('seek', $event)" @configure="emit('configure')"/>
    <SessionLiveMarkerPanel v-show="tab === 'markers'" class="sidebar-panel" :active="tab === 'markers'"
                            :session-id="sessionId" :duration-ms="durationMs" :offset-ms="offsetMs" :editable="editable"
                            :ended="ended" :file-id="liveMarkerFileId" @seek="emit('seek', $event)"/>
  </v-card>
</template>

<script setup lang="ts">
import {computed, ref, watch} from 'vue'
import {useI18n} from 'vue-i18n'
import {useAuthStore} from '@/stores/auth'
import {DEFAULT_PLAYBACK_EVENT_RETENTION_COUNT} from '@/models/playbackPreferences'
import {provideSessionEventSnapshot} from '@/composables/useSessionEventSnapshot'
import EventFeed from './EventFeed.vue'
import EventMessageRow from '@/components/events/EventMessageRow.vue'
import type {PlaybackEventTarget} from '@/utilities/playbackLink'
import PlaybackEventSettings from './PlaybackEventSettings.vue'
import SessionLiveMarkerPanel from './SessionLiveMarkerPanel.vue'
import SessionTranslationPanel from './SessionTranslationPanel.vue'

const props = withDefaults(defineProps<{
  sessionId: string;
  offsetMs: number;
  durationMs: number;
  hasDanmu: boolean;
  isLive: boolean;
  navigationRevision: number;
  mediaRevision?: number;
  eventTarget?: PlaybackEventTarget;
  editable?: boolean;
  configurationRevision?: number;
  ended?: boolean;
  liveMarkerFileId?: string;
  showLiveMarkers?: boolean
}>(), {editable: true})
const emit = defineEmits<{ seek: [offsetMs: number]; configure: [] }>()
const {t} = useI18n()
const auth = useAuthStore()
const tab = ref(auth.canViewLiveArchives ? 'events' : 'markers')
watch(() => auth.canViewLiveArchives, allowed => {
  if (!allowed) { tab.value = 'markers' }
})
watch([() => props.sessionId, () => props.showLiveMarkers, () => props.liveMarkerFileId], () => {
  if (props.showLiveMarkers || props.liveMarkerFileId) {
    tab.value = 'markers'
  }
}, {immediate: true})
const dismissed = ref(false)
watch([() => props.sessionId, () => props.eventTarget], () => {
  dismissed.value = false
  if (props.eventTarget && auth.canViewLiveArchives) tab.value = 'events'
}, {immediate: true})
const snapshot = provideSessionEventSnapshot({
  sessionId: () => props.sessionId,
  active: () => tab.value === 'events' || tab.value === 'translations',
  enabled: () => props.hasDanmu,
  isLive: () => props.isLive,
  configurationRevision: () => props.configurationRevision
})
const focusedEvent = computed(() => {
  const target = props.eventTarget
  if (!target || target.revision !== props.mediaRevision) return undefined
  return snapshot.events.value.find(event => event.sequence === target.sequence && Math.floor(event.offsetMs) === target.offsetMs)
})
const targetUnavailable = computed(() => props.eventTarget?.revision !== props.mediaRevision || !props.hasDanmu || snapshot.hasSnapshot.value)
</script>

<style scoped>
.session-playback-sidebar {
  display: flex;
  flex-direction: column;
  min-width: 0;
  min-height: 0;
  overflow: hidden;
}

.session-playback-sidebar > .v-tabs {
  flex: 0 0 auto;
  border-bottom: 1px solid rgba(var(--v-theme-on-surface), .07);
}

.sidebar-panel {
  flex: 1;
  min-height: 0;
  border: 0;
  border-radius: 0;
}
.event-reference { padding: 8px 16px; max-height: 30%; overflow: auto; background: rgba(var(--v-theme-primary), .08); }
.event-reference header { display: flex; align-items: center; justify-content: space-between; margin-bottom: 4px; }
.event-reference strong, .event-reference > span { font-size: .8rem; }
</style>
