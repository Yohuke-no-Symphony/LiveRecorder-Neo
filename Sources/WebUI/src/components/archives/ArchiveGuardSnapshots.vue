<template><ArchiveSnapshotHistory :streamer-id="streamerId" kind="guards"/></template>
<script setup lang="ts">
import ArchiveSnapshotHistory from './ArchiveSnapshotHistory.vue'
defineProps<{ streamerId: string }>()
</script>
