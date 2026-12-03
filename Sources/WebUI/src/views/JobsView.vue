<template>
  <TaskBoard :key="scope" :scope="scope">
    <template v-if="canSeeCollection" #tabs>
      <v-tabs :model-value="scope" color="primary" class="mb-4" @update:model-value="selectScope">
        <v-tab value="personal">{{ t('taskHistory.personalTab') }}</v-tab>
        <v-tab value="collection">{{ t('taskHistory.collectionTab') }}</v-tab>
      </v-tabs>
    </template>
  </TaskBoard>
</template>

<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute, useRouter } from 'vue-router'
import { PERMISSIONS } from '@/models/auth'
import { useAuthStore } from '@/stores/auth'
import TaskBoard from '@/components/tasks/TaskBoard.vue'

const { t } = useI18n()
const route = useRoute()
const router = useRouter()
const auth = useAuthStore()
const canSeeCollection = computed(() => auth.hasPermission(PERMISSIONS.manageArchiveCollection))
const scope = computed(() => canSeeCollection.value && route.query.tab === 'collection' ? 'collection' : 'personal')

function selectScope(value: unknown): void
{
  if (value === scope.value || value !== 'personal' && value !== 'collection') { return }
  void router.push({ path: route.path, query: value === 'collection' ? { tab: 'collection' } : {} })
}
</script>
