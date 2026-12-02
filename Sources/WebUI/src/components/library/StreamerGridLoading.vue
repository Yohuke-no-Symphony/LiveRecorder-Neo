<template>
  <ContentLoading class="streamer-grid streamer-grid-loading" :label="t('views.library.streamers')">
    <StreamerCard v-for="room in 4" :key="room" loading/>
  </ContentLoading>
</template>

<script setup lang="ts">
import {useI18n} from 'vue-i18n'
import ContentLoading from '@/components/common/ContentLoading.vue'
import StreamerCard from './StreamerCard.vue'

const {t} = useI18n()
</script>
