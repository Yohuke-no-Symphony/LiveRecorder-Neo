<template>
  <section class="translation-panel" :aria-label="t('translations.title')">
    <CardHeader :title="t('translations.title')">
      <template #suffix><span v-if="hasSnapshot" class="text-caption muted mono">{{ formatNumber(visibleEntries.length) }}</span>
      </template>
      <template #actions>
        <v-btn v-if="!searchOpen" icon="mdi-magnify" variant="text" size="small" :aria-label="t('translations.search')"
               :title="t('translations.search')" @click="searchOpen = true"/>
        <v-btn icon="mdi-crosshairs-gps" variant="text" size="small" :disabled="!hasSeekableEntries"
               :aria-label="t('translations.locate')" :title="t('translations.locate')" @click="locate"/>
        <v-btn icon="mdi-refresh" variant="text" size="small" :loading="loading" :disabled="!enabled"
               :aria-label="t('translations.refresh')" @click="refresh()"/>
        <v-btn v-if="auth.canConfigureRecordings" icon="mdi-cog-outline" variant="text" size="small"
               :aria-label="t('shell.recordingConfiguration.title')" @click="emit('configure')"/>
      </template>
    </CardHeader>
    <PlaybackListSearch v-model="searchText" :open="searchOpen" :label="t('translations.search')" @close="closeSearch"/>
    <v-progress-linear v-if="loading" indeterminate color="primary" :aria-label="t('translations.loading')"/>
    <v-alert v-if="error" type="error" density="compact" class="mx-4 my-3">{{ error }}</v-alert>
    <v-virtual-scroll v-if="visibleEntries.length" ref="entryScroll" class="translation-scroll" :items="visibleEntries"
                      :item-height="88" item-key="sequence">
      <template #default="{ item }">
        <div class="translation-row" :class="{ 'translation-entry-located': locatedSequence === item.sequence }">
          <div class="translation-meta">
            <AudienceUidCopy class="translation-author" :name="item.userName || t('components.events.guest')" :user-id="item.userId"/>
            <span class="translation-time mono">{{ formatDuration(item.offsetMs, true) }}</span>
          </div>
          <button type="button" class="translation-entry" :aria-current="locatedSequence === item.sequence ? 'true' : undefined"
                :disabled="!canSeek(item.offsetMs)"
                :aria-label="t('translations.jump', { time: formatDuration(item.offsetMs, true), message: item.text })"
                @click="seek(item.offsetMs)">
            {{ item.text }}
          </button>
        </div>
      </template>
    </v-virtual-scroll>
    <div v-else-if="!loading && !error" class="translation-empty">
      <v-icon icon="mdi-translate" size="28"/>
      <span v-if="!enabled">{{ t('components.events.notRecorded') }}</span>
      <span v-else-if="isSearching">{{ t('components.player.noSearchResults') }}</span>
      <span v-else>{{ t('translations.empty') }}</span>
    </div>
  </section>
</template>

<script setup lang="ts">
import {useI18n} from 'vue-i18n'
import {computed, nextTick, ref, watch} from 'vue'
import {useAuthStore} from '@/stores/auth'
import CardHeader from '@/components/common/CardHeader.vue'
import AudienceUidCopy from '@/components/common/AudienceUidCopy.vue'
import {useSessionTranslations} from '@/composables/useSessionTranslations'
import {usePlaybackListSearch} from '@/composables/usePlaybackListSearch'
import {formatDuration, formatNumber} from '@/utilities/format'
import {findNearestPlaybackEntryIndex} from '@/utilities/nearestPlaybackEntry'
import PlaybackListSearch from './PlaybackListSearch.vue'

const props = withDefaults(defineProps<{
  sessionId: string;
  durationMs: number;
  offsetMs?: number;
  enabled: boolean;
  isLive: boolean;
  active?: boolean;
  configurationRevision?: number
}>(), {active: true, offsetMs: 0})
const emit = defineEmits<{ seek: [offsetMs: number]; configure: [] }>()
const {t} = useI18n()
const auth = useAuthStore()
const {
  entries,
  loading,
  hasSnapshot,
  error,
  refresh
} = useSessionTranslations(() => props.sessionId, () => props.active, () => props.enabled, () => props.isLive, () => props.configurationRevision)
const {searchOpen, searchText, isSearching, matchesSearch, closeSearch} = usePlaybackListSearch(() => props.sessionId)
const visibleEntries = computed(() => isSearching.value ? entries.value.filter(item => matchesSearch(item.text, item.userName)) : entries.value)
const entryScroll = ref<{ scrollToIndex: (index: number, position: 'start' | 'center') => void }>()
const locatedSequence = ref<number>()
const hasSeekableEntries = computed(() => visibleEntries.value.some(item => canSeek(item.offsetMs)))
watch([entries, searchText], () => {
  locatedSequence.value = undefined
})
watch(searchText, () => {
  if (props.active && searchOpen.value && visibleEntries.value.length) {
    entryScroll.value?.scrollToIndex(0, 'start')
  }
}, {flush: 'post'})

async function locate(): Promise<void> {
  const index = findNearestPlaybackEntryIndex(visibleEntries.value, props.offsetMs, props.durationMs)
  if (index < 0) {
    return
  }
  const sequence = visibleEntries.value[index]!.sequence
  locatedSequence.value = sequence
  await nextTick()
  if (props.active && visibleEntries.value[index]?.sequence === sequence) {
    entryScroll.value?.scrollToIndex(index, 'center')
  }
}

function canSeek(offsetMs: number): boolean {
  return Number.isFinite(offsetMs) && Number.isFinite(props.durationMs) && offsetMs >= 0 && offsetMs < props.durationMs
}

function seek(offsetMs: number): void {
  if (canSeek(offsetMs)) {
    emit('seek', offsetMs)
  }
}
</script>

<style scoped>
.translation-panel {
  display: flex;
  flex-direction: column;
  min-width: 0;
  min-height: 0;
  overflow: hidden;
}

.translation-panel > .card-header {
  flex-shrink: 0;
}

.translation-scroll {
  flex: 1;
  min-height: 0;
  overflow-y: auto;
  overscroll-behavior-y: contain;
}

.translation-row {
  position: relative;
  display: flex;
  flex-direction: column;
  gap: 7px;
  width: 100%;
  padding: 14px var(--ui-card-padding);
  border-top: 1px solid rgba(var(--v-theme-on-surface), .06);
}

.translation-row:has(.translation-entry:hover:not(:disabled)) {
  background: rgba(var(--v-theme-primary), .06);
}

.translation-entry-located {
  background: rgba(var(--v-theme-primary), .12);
  box-shadow: inset 3px 0 rgb(var(--v-theme-primary));
}

.translation-entry::after {
  content: '';
  position: absolute;
  inset: 0;
}

.translation-entry:focus-visible::after {
  outline: 2px solid rgb(var(--v-theme-primary));
  outline-offset: -2px;
}

.translation-entry:disabled {
  cursor: default;
  opacity: .45;
}

.translation-meta {
  display: flex;
  align-items: baseline;
  gap: 12px;
  width: 100%;
  min-width: 0;
  color: rgba(var(--v-theme-on-surface), .5);
  font-size: .7rem;
}

.translation-meta :deep(.translation-author) {
  min-width: 0;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.translation-meta :deep(button.translation-author) {
  position: relative;
  z-index: 1;
}

.translation-time {
  margin-left: auto;
  flex-shrink: 0;
  color: rgb(var(--v-theme-primary));
  font-size: .65rem;
}

.translation-entry {
  width: 100%;
  padding: 0;
  border: 0;
  background: transparent;
  color: inherit;
  text-align: start;
  cursor: pointer;
  white-space: pre-wrap;
  overflow-wrap: anywhere;
  font-size: .86rem;
  line-height: 1.65;
}

.translation-empty {
  flex: 1;
  display: flex;
  flex-direction: column;
  align-items: center;
  justify-content: center;
  gap: 14px;
  padding: 32px 16px;
  color: rgba(var(--v-theme-on-surface), .4);
  font-size: .8rem;
}
</style>
