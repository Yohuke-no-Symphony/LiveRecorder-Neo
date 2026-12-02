<template>
  <slot v-if="items.length === 1"/>
  <details v-else class="agent-activity-group" :open="expanded ?? initiallyOpen" @toggle.self="rememberOpen">
    <summary>
      <v-icon :icon="summary.icon" size="17"/>
      <span class="group-label" :title="summary.label">{{ summary.label }}</span>
      <span class="group-count">· {{ t('agentChat.activityGroup.count', items.length) }}</span>
      <span v-if="summary.failed" class="group-failed">· {{ t('agentChat.activityGroup.failed', summary.failed) }}</span>
      <v-icon class="group-chevron" icon="mdi-chevron-right" size="15"/>
    </summary>
    <div class="group-items"><slot/></div>
  </details>
</template>

<script setup lang="ts">
import {computed, ref} from 'vue'
import {useI18n} from 'vue-i18n'
import {agentActivityCategory, agentToolIcon, type ActivityEntry} from './agentActivityGroups'

const props = defineProps<{items: readonly ActivityEntry[]; active?: boolean; initiallyOpen?: boolean}>()
const {t, te} = useI18n()
const expanded = ref<boolean>()
const summary = computed(() =>
{
  const categories = new Set<string>()
  let running: string | undefined
  let failed = 0
  for (const {activity} of props.items)
  {
    categories.add(agentActivityCategory(activity.name))
    if (props.active && activity.state === 'Running') { running = activity.name }
    if (activity.state === 'Failed') { failed++ }
  }
  if (running)
  {
    const key = 'agentChat.tools.' + running
    const tool = te(key) ? t(key) : running.replaceAll('_', ' ')
    return {label:t('agentChat.activityGroup.running', {tool}), icon:agentToolIcon(running), failed}
  }
  const labels = Array.from(categories, category => t('agentChat.activityGroup.categories.' + category))
  return {label:labels.join(t('agentChat.activityGroup.separator')), icon:'mdi-folder-outline', failed}
})

function rememberOpen(event: Event)
{
  expanded.value = (event.currentTarget as HTMLDetailsElement).open
}
</script>

<style scoped>
.agent-activity-group {
  min-inline-size: 0;
  font-size: .85rem;
  color: rgba(var(--v-theme-on-surface), .7);
}
.agent-activity-group > summary {
  display: flex;
  align-items: center;
  gap: 6px;
  inline-size: fit-content;
  max-inline-size: 100%;
  min-block-size: 24px;
  list-style: none;
  cursor: pointer;
}
.agent-activity-group > summary::-webkit-details-marker { display: none; }
.agent-activity-group > summary:focus-visible {
  border-radius: 3px;
  outline: 2px solid rgb(var(--v-theme-primary));
  outline-offset: 2px;
}
.group-label { min-inline-size: 0; overflow: hidden; white-space: nowrap; text-overflow: ellipsis; }
.group-count, .group-failed { flex: none; white-space: nowrap; }
.group-failed { color: rgb(var(--v-theme-error)); }
.agent-activity-group[open] > summary .group-chevron { transform: rotate(90deg); }
.group-items {
  display: grid;
  gap: 6px;
  min-inline-size: 0;
  margin-block: 5px 2px;
  margin-inline-start: 8px;
  padding-inline-start: 14px;
  border-inline-start: 1px solid rgba(var(--v-theme-on-surface), .2);
}
</style>
