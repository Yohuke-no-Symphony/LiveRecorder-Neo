<template>
  <div>
    <TaskStages :stages="stages" :task-type="taskType" :selected-id="selectedStage?.id" expanded @select="selectStage"/>
    <TaskStageDetails v-if="selectedStage" :stage="selectedStage" :task-type="taskType" :error="stageError"/>
  </div>
</template>

<script setup lang="ts">
import { computed, ref } from 'vue'
import TaskStageDetails from '@/components/tasks/TaskStageDetails.vue'
import TaskStages from '@/components/tasks/TaskStages.vue'
import type { TaskStage } from '@/models/taskHistory'
import { taskStageError } from '@/utilities/taskHistory'

const props = defineProps<{ stages: TaskStage[]; taskType: string; jobError?: string | null }>()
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
