<template>
  <ul class="archive-event-rows-loading" aria-hidden="true">
    <li v-for="width in ['22ch', '38ch', '16ch', '29ch']" :key="width">
      <div class="d-flex align-center ga-2">
        <SkeletonBlock width="28px" height="28px" rounded="50%"/>
        <SkeletonBlock width="7ch"/>
        <SkeletonBlock class="ms-auto" width="5ch" height=".6rem"/>
      </div>
      <div class="message-body"><SkeletonBlock :width="width"/></div>
    </li>
  </ul>
</template>

<script setup lang="ts">
import SkeletonBlock from '@/components/common/SkeletonBlock.vue'
</script>

<style scoped>
.archive-event-rows-loading {
  padding: 0;
  list-style: none;
}

.archive-event-rows-loading li {
  padding: 12px var(--ui-card-padding);
  border-bottom: 1px solid rgba(var(--v-theme-on-surface), .12);
}

.message-body {
  margin: 7px 0 0 36px;
  font-size: .8rem;
  line-height: 1.65;
}
</style>
