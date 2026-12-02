<template>
  <ContentLoading class="session-playback-loading" :label="t('shell.nav.playRecording')">
    <div class="session-heading mb-6" aria-hidden="true">
      <span class="text-body-2 muted"><v-icon icon="mdi-chevron-left" size="18"/><SkeletonBlock width="80px"/></span>
      <v-chip size="small"><SkeletonBlock width="36px"/></v-chip>
    </div>
    <div class="playback-layout" aria-hidden="true">
      <div class="playback-main">
        <section class="media-player playback-player" inert>
          <div class="video-stage-placeholder">
            <v-progress-circular indeterminate color="primary" size="38" aria-hidden="true"/>
          </div>
          <div class="player-controls">
            <PlaybackTimeline :duration-ms="0" :model-value="0" :gaps="[]"/>
            <div class="player-toolbar d-flex align-center ga-1">
              <v-btn v-for="icon in ['mdi-play', 'mdi-rewind-10', 'mdi-fast-forward-10']" :key="icon" :icon="icon"
                     size="small" variant="text" color="white"/>
              <PlaybackBookmarkActions :current-ms="0" :duration-ms="0" :selection="{}" :editable="false"/>
              <span class="player-time mono"><SkeletonBlock width="calc(19ch + 6px)"/></span>
              <v-spacer/>
              <v-btn size="small" variant="text"><SkeletonBlock width="2ch"/></v-btn>
              <v-btn icon="mdi-volume-high" size="small" variant="text" color="white"/>
              <div class="volume-slider flex-grow-1"><SkeletonBlock height="3px"/></div>
              <v-btn icon="mdi-fullscreen" size="small" variant="text" color="white"/>
            </div>
          </div>
        </section>
        <div class="session-meta">
          <h1 class="title-placeholder"><SkeletonBlock width="58%"/></h1>
          <div class="session-details">
            <div class="session-info">
              <span class="session-info-item"><v-icon icon="mdi-calendar-clock-outline" size="16"/><SkeletonBlock width="15ch"/></span>
              <span class="session-info-item"><v-icon icon="mdi-timer-outline" size="16"/><SkeletonBlock width="8ch"/></span>
              <span class="session-info-item"><v-icon icon="mdi-harddisk" size="16"/><SkeletonBlock width="5ch"/></span>
            </div>
            <SessionActionBar loading/>
          </div>
        </div>
        <SessionBookmarkList class="mt-4" inert :bookmarks="[]" loading :saving="false" error=""/>
      </div>
      <v-card class="playback-feed">
        <div class="d-flex justify-space-around align-center feed-tabs-placeholder">
          <SkeletonBlock v-for="tab in 3" :key="tab" width="18%"/>
        </div>
        <div class="card-content"><SkeletonBlock width="68px" height="1rem"/></div>
        <div v-for="row in 3" :key="row" class="d-flex align-center ga-3 px-4 py-3">
          <SkeletonBlock width="32px" height="32px" rounded="50%"/>
          <div class="d-flex flex-column flex-grow-1 ga-2">
            <SkeletonBlock width="36%"/><SkeletonBlock width="65%"/>
          </div>
        </div>
      </v-card>
    </div>
  </ContentLoading>
</template>

<script setup lang="ts">
import {useI18n} from 'vue-i18n'
import ContentLoading from '@/components/common/ContentLoading.vue'
import SkeletonBlock from '@/components/common/SkeletonBlock.vue'
import PlaybackTimeline from './PlaybackTimeline.vue'
import PlaybackBookmarkActions from './PlaybackBookmarkActions.vue'
import SessionActionBar from './SessionActionBar.vue'
import SessionBookmarkList from './SessionBookmarkList.vue'

const {t} = useI18n()
</script>

<style scoped src="./sessionPlaybackLayout.css"></style>
<style scoped src="./mediaPlayerLayout.css"></style>
<style scoped>
.video-stage-placeholder {
  display: grid;
  place-items: center;
}

.media-player :deep(.skeleton-block) {
  --v-theme-on-surface: 255, 255, 255;
  --v-theme-surface: 8, 9, 12;
}

.title-placeholder {
  display: flex;
  align-items: center;
  min-height: 1lh;
}

.session-info-item {
  min-height: 1lh;
}

.feed-tabs-placeholder {
  min-height: 36px;
  border-bottom: 1px solid rgba(var(--v-theme-on-surface), .07);
}
</style>
