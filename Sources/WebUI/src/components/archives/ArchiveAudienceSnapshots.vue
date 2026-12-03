<template>
  <div class="form-stack">
    <ArchiveSnapshotHistory :streamer-id="streamerId" kind="followers"/>
    <ArchiveSnapshotHistory :streamer-id="streamerId" kind="medals"/>
  </div>
</template>
<script setup lang="ts">
import ArchiveSnapshotHistory from './ArchiveSnapshotHistory.vue'
defineProps<{ streamerId: string }>()
</script>
