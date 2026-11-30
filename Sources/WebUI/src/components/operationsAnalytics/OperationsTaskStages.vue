<template>
  <div :class="{ 'operations-task-stages-compact': compact }">
    <TaskStages :stages="stages" :task-type="taskType" :selected-id="selectedStage?.id" expanded :compact="compact" @select="selectStage"/>
    <TaskStageDetails v-if="selectedStage" :stage="selectedStage" :task-type="taskType" :error="stageError" :compact="compact"/>
  </div>
</template>

<script setup lang="ts">
import { computed, ref } from 'vue'
import TaskStageDetails from '@/components/tasks/TaskStageDetails.vue'
import TaskStages from '@/components/tasks/TaskStages.vue'
import type { TaskStage } from '@/models/taskHistory'
import { taskStageError } from '@/utilities/taskHistory'

const props = defineProps<{ stages: TaskStage[]; taskType: string; jobError?: string | null; compact?: boolean }>()
const selectedId = ref<string>()
const selectedStage = computed(() => props.stages.find(stage => stage.id === selectedId.value))
const stageError = computed(() =>
{
  const error = selectedStage.value ? taskStageError(selectedStage.value) : ''
  return error === props.jobError ? '' : error
})

function selectStage(id: string): void
{
  selectedId.value = selectedId.value === id ? undefined : id
}
</script>

<style scoped>
.operations-task-stages-compact {
  display: grid;
  gap: 8px;
  min-width: 0;
  max-width: 32rem;
}
</style>
