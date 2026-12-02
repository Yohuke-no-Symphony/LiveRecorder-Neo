<template>
  <template v-for="(part,index) in parts" :key="index">
    <AgentMentionBadge v-if="part.mention" :kind="part.mention.kind" :id="part.mention.id" :name="part.text.slice(1)"/><template v-else>{{ part.text }}</template>
  </template>
</template>
<script setup lang="ts">
import {computed} from 'vue'
import type {AgentMention} from '@/models/agentChat'
import {messageSegments} from './agentMentionSegments'
import AgentMentionBadge from './AgentMentionBadge.vue'
const props = defineProps<{text:string; mentions?:AgentMention[]}>()
const parts = computed(() => messageSegments(props.text,props.mentions))
</script>
