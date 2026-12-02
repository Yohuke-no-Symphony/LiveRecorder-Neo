<template>
  <template v-for="(part,index) in parts" :key="index">
    <span v-if="part.mention" class="agent-mention-badge" :title="part.mention.id">{{ part.text }}</span><template v-else>{{ part.text }}</template>
  </template>
</template>
<script setup lang="ts">
import {computed} from 'vue'
import type {AgentMention} from '@/models/agentChat'
import {messageSegments} from './agentMentionSegments'
const props = defineProps<{text:string; mentions?:AgentMention[]}>()
const parts = computed(() => messageSegments(props.text,props.mentions))
</script>
<style scoped>
.agent-mention-badge { padding:.06em .3em; border-radius:.4em; background:rgba(var(--v-theme-primary),.18); font-weight:550; }
</style>
