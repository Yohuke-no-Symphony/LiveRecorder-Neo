<template>
  <ContentLoading :label="t('archives.session')">
    <div class="d-flex flex-wrap align-center ga-2 mb-4" aria-hidden="true">
      <SkeletonBlock width="8ch"/><span>·</span><SkeletonBlock width="16ch"/><span>·</span><SkeletonBlock width="5ch"/>
    </div>
    <v-card variant="outlined" aria-hidden="true">
      <CardHeader :title="t('archives.events')"/>
      <div class="card-content"><SkeletonBlock width="20rem" height="48px"/></div>
      <ArchiveEventRowsLoading/>
    </v-card>
  </ContentLoading>
</template>

<script setup lang="ts">
import {useI18n} from 'vue-i18n'
import CardHeader from '@/components/common/CardHeader.vue'
import ContentLoading from '@/components/common/ContentLoading.vue'
import SkeletonBlock from '@/components/common/SkeletonBlock.vue'
import ArchiveEventRowsLoading from './ArchiveEventRowsLoading.vue'

const {t} = useI18n()
</script>
