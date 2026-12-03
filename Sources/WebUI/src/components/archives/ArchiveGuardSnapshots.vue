<template><ArchiveSnapshotHistory :streamer-id="streamerId" :streamer-name="streamerName" kind="guards"/></template>
<script setup lang="ts">
import ArchiveSnapshotHistory from './ArchiveSnapshotHistory.vue'
defineProps<{ streamerId: string; streamerName?: string }>()
</script>
