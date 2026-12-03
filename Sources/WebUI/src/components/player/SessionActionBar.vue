<template>
  <div class="session-actions">
    <template v-for="action in actions" :key="action">
      <SkeletonBlock v-if="loading" width="40px" height="40px" rounded="50%"/>
      <slot v-else :name="action"/>
    </template>
  </div>
</template>

<script setup lang="ts">
import {computed} from 'vue'
import {useAuthStore} from '@/stores/auth'
import SkeletonBlock from '@/components/common/SkeletonBlock.vue'

const props = defineProps<{finished?: boolean; loading?: boolean; hasArchive?: boolean}>()
const auth = useAuthStore()
const actions = computed(() => [
  'copy',
  ...(auth.canViewAnalytics ? ['analytics'] : []),
  ...(auth.canConfigureRecordings ? ['configure'] : []),
  ...(auth.canManageRecordings ? ['retention'] : []),
  ...(auth.canDownloadRecordings || (props.hasArchive || props.loading) && auth.canDownloadLiveArchives ? ['download'] : []),
  ...(auth.canCreateClips ? ['clip'] : []),
  ...(auth.canManageRecordings && (props.finished || props.loading) ? ['more'] : []),
])
</script>

<style scoped>
.session-actions {
  display: flex;
  flex-shrink: 0;
  flex-wrap: wrap;
  justify-content: flex-end;
  align-items: center;
  gap: 8px;
  margin-left: auto;
  max-width: 100%;
}
</style>
