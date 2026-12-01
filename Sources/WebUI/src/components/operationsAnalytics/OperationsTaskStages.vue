<template>
  <div>
    <TaskStages :stages="stages" :task-type="taskType" :selected-id="selectedStage?.id" expanded compact @select="selectStage"/>
    <TaskStageDetails v-if="selectedStage" :stage="selectedStage" :task-type="taskType" :error="stageError"/>
  </div>
</template>

<script setup lang="ts">
import { computed, ref } from 'vue'
import TaskStageDetails from '@/components/tasks/TaskStageDetails.vue'
import TaskStages from '@/components/tasks/TaskStages.vue'
import type { TaskStage } from '@/models/taskHistory'
import { taskStageError } from '@/utilities/taskHistory'

const props = defineProps<{ stages: TaskStage[]; taskType: string }>()
const selectedId = ref<string | null>()
const selectedStage = computed(() => selectedId.value === undefined
  ? props.stages.find(stage => stage.state === 'Running' || stage.state === 'Waiting')
  : props.stages.find(stage => stage.id === selectedId.value))
const stageError = computed(() => selectedStage.value ? taskStageError(selectedStage.value) : '')

function selectStage(id: string): void
{
  selectedId.value = selectedStage.value?.id === id ? null : id
}
</script>
