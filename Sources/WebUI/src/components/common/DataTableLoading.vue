<template>
  <ContentLoading :label="label">
    <v-card aria-hidden="true" inert>
      <v-data-table :headers="columns" :items="rows" :show-select="selection" item-value="id" disable-sort
                    :items-per-page="25" :items-per-page-options="[25, 50, 100]" page-text="…">
        <template v-for="column in columns" :key="column.key" #[`item.${column.key}`]>
          <slot :name="column.key">
            <SkeletonBlock width="5em"/>
          </slot>
        </template>
      </v-data-table>
    </v-card>
  </ContentLoading>
</template>

<script setup lang="ts">
import {computed} from 'vue'
import ContentLoading from './ContentLoading.vue'
import SkeletonBlock from './SkeletonBlock.vue'

const props = defineProps<{
  headers: readonly { key: string; title: string; align?: 'start' | 'center' | 'end'; nowrap?: boolean; cellProps?: Record<string, unknown> }[]
  selection?: boolean
  label?: string
}>()
const rows = Array.from({length: 4}, (_, id) => ({id}))
const columns = computed(() => props.headers.map(({key, title, align, nowrap, cellProps}) => ({
  key, title, align, nowrap, cellProps,
})))
</script>
