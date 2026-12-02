<template>
  <template v-for="(part,index) in parts" :key="index">
    <AgentOperationsReportLink v-if="part.mention?.kind === 'report' && isOperationsReportId(part.mention.id)"
                               :report-id="part.mention.id" :label="part.text">
      <AgentMentionBadge :kind="part.mention.kind" :id="part.mention.id" :name="part.text.slice(1)"/>
    </AgentOperationsReportLink>
    <AgentMentionBadge v-else-if="part.mention" :kind="part.mention.kind" :id="part.mention.id" :name="part.text.slice(1)"/>
    <template v-else>{{ part.text }}</template>
  </template>
</template>
<script setup lang="ts">
import {computed} from 'vue'
import type {AgentMention} from '@/models/agentChat'
import {messageSegments} from './agentMentionSegments'
import {isOperationsReportId} from '@/utilities/operationsReportLink'
import AgentOperationsReportLink from './AgentOperationsReportLink.vue'
import AgentMentionBadge from './AgentMentionBadge.vue'
const props = defineProps<{text:string; mentions?:AgentMention[]}>()
const parts = computed(() => messageSegments(props.text,props.mentions))
</script>
