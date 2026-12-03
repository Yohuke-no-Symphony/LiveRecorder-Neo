<template>
  <div class="collection-schedule">
    <span class="text-body-2">{{ summary }}</span>
    <v-btn icon="mdi-pencil-outline" variant="text" size="small" type="button" :disabled="disabled"
           :aria-label="editorTitle" @click="openEditor"/>
  </div>
  <v-dialog v-model="opened" scrollable max-width="640" :aria-labelledby="titleId">
    <ContentCard :title="editorTitle" :title-id="titleId">
      <form :id="formId" class="form-stack" @submit.prevent="apply">
        <v-tabs :model-value="tab" color="primary" show-arrows @update:model-value="selectTab">
          <v-tab value="expression">{{ t('archiveData.schedule.expression') }}</v-tab>
          <v-tab value="visual">{{ t('archiveData.schedule.visual') }}</v-tab>
          <v-tab value="interval">{{ t('archiveData.schedule.interval') }}</v-tab>
        </v-tabs>
        <v-text-field v-if="tab === 'expression'" v-model="expression" :label="t('archiveData.schedule.cronExpression')"
                      maxlength="128" required :error-messages="expression && !validExpression ? t('archiveData.schedule.invalid') : undefined"/>
        <template v-else-if="tab === 'visual'">
          <v-alert v-if="replacesExpression" type="warning" variant="tonal">{{ t('archiveData.schedule.visualReplacement') }}</v-alert>
          <div class="d-flex flex-column ga-2">
            <CollectionScheduleVisual v-model="visual"/>
            <div v-if="visualExpression" class="d-flex flex-column ga-1" role="status">
              <span class="text-body-2">{{ describe(visualExpression) }}</span>
              <code class="text-caption text-medium-emphasis">{{ visualExpression }}</code>
            </div>
          </div>
        </template>
        <v-text-field v-else v-model.number="draftInterval" :label="intervalLabel" type="number" :min="minimum"
                      :max="maximum" step="1" required/>
      </form>
      <template #actions>
        <v-btn type="button" variant="text" @click="opened = false">{{ t('views.common.cancel') }}</v-btn>
        <v-btn type="submit" color="primary" :form="formId" :disabled="!canApply">
          {{ t(tab === 'visual' && replacesExpression ? 'archiveData.schedule.replace' : 'archiveData.schedule.apply') }}
        </v-btn>
      </template>
    </ContentCard>
  </v-dialog>
</template>

<script setup lang="ts">
import { computed, ref, useId } from 'vue'
import { useI18n } from 'vue-i18n'
import ContentCard from '@/components/common/ContentCard.vue'
import { defaultCollectionCronVisual, expressionFromCollectionCron, isCollectionCron, summarizeCollectionCron, visualCollectionCron } from '@/models/collectionCron'
import CollectionScheduleVisual from './CollectionScheduleVisual.vue'

const props = defineProps<{
  label: string; intervalLabel: string; unit: 'hours' | 'minutes'; minimum: number; maximum: number; disabled: boolean
}>()
const cron = defineModel<string | null | undefined>('cron')
const interval = defineModel<number>('interval', { required: true })
const { t, locale } = useI18n()
const titleId = useId()
const formId = useId()
const opened = ref(false)
const tab = ref<'expression' | 'visual' | 'interval'>('expression')
const expression = ref('')
const visual = ref(defaultCollectionCronVisual())
const draftInterval = ref(0)
const replacesExpression = ref(false)
let initialVisual = ''
const editorTitle = computed(() => t('archiveData.schedule.edit', { name: props.label }))
const describe = (value: string): string | undefined => summarizeCollectionCron(value, locale.value, (key, args) =>
  args ? t(key, args) : t(key))
const summary = computed(() => cron.value ? describe(cron.value) ?? t('archiveData.schedule.invalid')
  : t(`archiveData.schedule.every.${props.unit}`, { value: interval.value }))
const visualExpression = computed(() => expressionFromCollectionCron(visual.value))
const validExpression = computed(() => isCollectionCron(expression.value))
const canApply = computed(() => {
  if (tab.value === 'expression') { return validExpression.value }
  if (tab.value === 'visual') { return !!visualExpression.value }
  return Number.isInteger(draftInterval.value) && draftInterval.value >= props.minimum && draftInterval.value <= props.maximum
})

function openEditor(): void
{
  tab.value = 'expression'
  expression.value = cron.value ?? ''
  draftInterval.value = interval.value
  opened.value = true
}

function selectTab(value: unknown): void
{
  if (value !== 'expression' && value !== 'visual' && value !== 'interval' || value === tab.value) { return }
  if (tab.value === 'visual' && !replacesExpression.value && visualExpression.value && visualExpression.value !== initialVisual)
  {
    expression.value = visualExpression.value
  }
  if (value === 'visual')
  {
    const parsed = visualCollectionCron(expression.value)
    visual.value = parsed ?? defaultCollectionCronVisual()
    replacesExpression.value = !!expression.value.trim() && !parsed
    initialVisual = visualExpression.value ?? ''
  }
  tab.value = value
}

function apply(): void
{
  if (!canApply.value) { return }
  if (tab.value === 'interval')
  {
    interval.value = draftInterval.value
    if (cron.value !== undefined) { cron.value = null }
  }
  else
  {
    cron.value = tab.value === 'visual' ? visualExpression.value : expression.value.trim().split(/[ \t]+/).join(' ')
  }
  opened.value = false
}
</script>

<style scoped>
.collection-schedule {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 8px;
  min-width: 0;
}
</style>
