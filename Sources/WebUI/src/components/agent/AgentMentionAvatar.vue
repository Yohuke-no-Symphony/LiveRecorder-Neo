<template>
  <EventAvatar :name="name" :sources="sources"/>
</template>

<script setup lang="ts">
import {computed} from 'vue'
import {getServerUrl} from '@/apis/ServerURL'
import EventAvatar from '@/components/events/EventAvatar.vue'
import type {AgentMention} from '@/models/agentChat'
import {audienceAvatarUrl} from '@/utilities/eventAssets'

const props = defineProps<{kind: AgentMention['kind']; id: string; name: string}>()
const sources = computed(() => {
  const url = props.kind === 'room'
    ? getServerUrl(`/api/rooms/${encodeURIComponent(props.id)}/avatar`)
    : audienceAvatarUrl(props.id)
  return url ? [url] : []
})
</script>
