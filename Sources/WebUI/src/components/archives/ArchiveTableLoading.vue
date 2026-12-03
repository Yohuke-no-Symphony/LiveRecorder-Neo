<template>
  <ContentLoading :label="t(kind === 'live' ? 'archives.live' : 'archiveData.kinds.' + kind)">
    <div aria-hidden="true">
      <SkeletonBlock v-if="kind !== 'live'" class="my-2" height="224px"/>
      <v-table :density="kind === 'live' ? 'default' : 'compact'">
        <thead><tr><th v-for="(width, index) in widths" :key="index"><SkeletonBlock :width="width"/></th></tr></thead>
        <tbody><tr v-for="row in 3" :key="row">
          <td v-for="(width, index) in widths" :key="index"><SkeletonBlock :width="width"/></td>
        </tr></tbody>
      </v-table>
    </div>
  </ContentLoading>
</template>

<script setup lang="ts">
import {computed} from 'vue'
import {useI18n} from 'vue-i18n'
import ContentLoading from '@/components/common/ContentLoading.vue'
import SkeletonBlock from '@/components/common/SkeletonBlock.vue'
import type {ArchiveSnapshotKind} from '@/models/archiveSnapshots'

const props = defineProps<{kind: ArchiveSnapshotKind | 'live'}>()
const {t} = useI18n()
const columns = {
  live: ['12ch', '6ch', '15ch', '6ch'],
  followers: ['15ch', '6ch', '6ch', '5ch'],
  medals: ['15ch', '6ch', '5ch', '5ch', '5ch', '5ch', '6ch'],
  guards: ['15ch', '6ch', '6ch', '5ch', '5ch', '5ch', '5ch', '6ch', '5ch', '6ch'],
  videos: ['15ch', '6ch', '6ch', '4ch', '4ch', '4ch', '4ch', '5ch'],
}
const widths = computed(() => columns[props.kind])
</script>
