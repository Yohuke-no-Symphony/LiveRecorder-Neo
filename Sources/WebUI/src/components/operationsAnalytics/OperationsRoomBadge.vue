<template>
  <span class="operations-room-badge" :title="room?.name">
    <UserAvatar v-if="room" :name="room.name" :avatar-url="avatar" :size="20"/>
    <SkeletonBlock v-else width="20px" height="20px" rounded="50%"/>
    <span class="operations-room-name"><template v-if="room">{{ room.name }}</template><SkeletonBlock v-else width="6ch"/></span>
  </span>
</template>

<script setup lang="ts">
import { computed } from 'vue'
import { getServerUrl } from '@/apis/ServerURL'
import UserAvatar from '@/components/common/UserAvatar.vue'
import SkeletonBlock from '@/components/common/SkeletonBlock.vue'
import type { OperationsRoomIdentity } from './reportDisplay'

const props = defineProps<{ room?: OperationsRoomIdentity }>()
const avatar = computed(() => props.room?.avatarUrl?.startsWith('/api/')
  ? getServerUrl(props.room.avatarUrl) : props.room?.avatarUrl)
</script>

<style scoped>
.operations-room-badge {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  max-width: min(100%, 14rem);
  min-width: 0;
  padding: 3px 8px 3px 4px;
  border-radius: var(--v-border-radius-md, 8px);
  background: rgba(var(--v-theme-on-surface), .07);
  color: rgb(var(--v-theme-on-surface));
  font-size: .8125rem;
  font-weight: 500;
  line-height: 1.25;
  vertical-align: middle;
}

.operations-room-badge > :deep(.v-avatar) {
  flex: 0 0 auto;
  font-size: .6875rem;
}

.operations-room-name {
  min-width: 0;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}
</style>
