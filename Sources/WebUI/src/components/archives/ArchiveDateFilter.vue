<template>
  <form @submit.prevent="apply">
    <div class="archive-date-toolbar">
      <slot/>
      <DateRangeFields v-model:start-date="from" v-model:end-date="to" class="archive-date-fields" clearable
                       :start-label="t('archives.dateFrom')" :end-label="t('archives.dateTo')"/>
      <slot name="before-apply"/>
      <v-btn type="submit" variant="tonal" :disabled="invalid">{{ t('archiveData.apply') }}</v-btn>
      <div v-if="$slots.end" class="archive-date-end"><slot name="end"/></div>
    </div>
    <v-alert v-if="invalid" type="error" variant="tonal" class="mt-3" role="alert">{{ t('archives.dateInvalid') }}</v-alert>
  </form>
</template>

<script setup lang="ts">
import {computed, ref} from 'vue'
import {useI18n} from 'vue-i18n'
import DateRangeFields from '@/components/common/DateRangeFields.vue'
import {archiveDateRange} from '@/utilities/archiveDates'

const emit = defineEmits<{apply: [range: ReturnType<typeof archiveDateRange>]}>()
const {t} = useI18n()
const from = ref('')
const to = ref('')
const invalid = computed(() => Boolean(from.value && to.value && from.value > to.value))
function apply(): void {
  if (!invalid.value) {
    emit('apply', archiveDateRange(from.value, to.value))
  }
}
</script>

<style scoped>
.archive-date-toolbar {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 12px;
}
.archive-date-fields {
  display: contents;
}
.archive-date-toolbar :deep(.v-input) {
  flex: 1 1 10rem;
  min-width: 0;
  max-width: 17rem;
}
.archive-date-end {
  flex: 1 1 10rem;
  max-width: 17rem;
  margin-inline-start: auto;
  min-width: 0;
}
</style>
