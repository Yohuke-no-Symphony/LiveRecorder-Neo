<template>
  <div class="form-stack">
    <ArchiveSnapshotHistory :streamer-id="streamerId" :streamer-name="streamerName" kind="followers"/>
    <ArchiveSnapshotHistory :streamer-id="streamerId" :streamer-name="streamerName" kind="medals"/>
  </div>
</template>
<script setup lang="ts">
import ArchiveSnapshotHistory from './ArchiveSnapshotHistory.vue'
defineProps<{ streamerId: string; streamerName?: string }>()
</script>
