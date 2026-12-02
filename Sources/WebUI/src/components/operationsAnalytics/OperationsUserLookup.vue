<template>
  <ContentCard tag="section" class="operations-lookup-panel" :title="t('operationsAnalytics.sections.userLookup')"
               :title-id="titleId" :aria-labelledby="titleId" @keydown.esc.stop.prevent="emit('close')">
    <template #header-actions>
      <v-btn icon="mdi-close" variant="text" size="small" :aria-label="t('views.common.close')" @click="emit('close')"/>
    </template>
    <form ref="lookupForm" class="operations-lookup" @submit.prevent="lookup(uid)">
      <v-text-field v-model="uid" :label="t('operationsAnalytics.uid')" type="text" inputmode="numeric" required
                    pattern="[0-9]+" maxlength="19" autocomplete="off" density="compact" hide-details="auto"
                    :error-messages="validation"/>
      <CardActions embedded>
        <v-btn type="submit" color="primary" prepend-icon="mdi-magnify" :loading="loading" :disabled="!uid.trim()">
          {{ t('operationsAnalytics.lookup') }}
        </v-btn>
      </CardActions>
    </form>
    <v-alert v-if="error" type="error" class="mt-3" role="alert">{{ error }}</v-alert>
    <p v-if="searched && !detail && !error" class="text-body-2 text-medium-emphasis mt-3" role="status">{{ t('operationsAnalytics.noUser') }}</p>
    <div v-if="detail" class="operations-lookup-result">
      <div class="operations-lookup-identity">
        <h3 class="section-heading ma-0">{{ t('operationsAnalytics.userDetails') }}</h3>
        <AnalyticsUserIdentity :user-id="detail.uid" :user-name="detail.userName || t('operationsAnalytics.unknownUserName')" show-uid/>
        <v-btn v-if="!readOnly" type="button" color="primary" variant="tonal" size="small" prepend-icon="mdi-chart-box-outline"
               @click="emit('generate', detail.uid, $event.currentTarget)">
          {{ t('operationsAnalytics.generateUserReport') }}
        </v-btn>
      </div>
      <OperationsUserDetails :report="report" :detail="detail" :room-identity="roomIdentity" compact/>
    </div>
  </ContentCard>
</template>

<script setup lang="ts">
import { onScopeDispose, ref, useId, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { ApiError } from '@/apis/APIBase'
import { OperationsAnalyticsAPI } from '@/apis/OperationsAnalyticsAPI'
import type { OperationsAnalyticsReport, OperationsAnalyticsUserDetail } from '@/models/operationsAnalytics'
import AnalyticsUserIdentity from '@/components/analytics/AnalyticsUserIdentity.vue'
import ContentCard from '@/components/common/ContentCard.vue'
import CardActions from '@/components/common/CardActions.vue'
import OperationsUserDetails from './OperationsUserDetails.vue'
import type { OperationsRoomIdentity } from './reportDisplay'

const props = defineProps<{ readOnly?: boolean; report: OperationsAnalyticsReport; roomIdentity: (id: string) => OperationsRoomIdentity }>()
const emit = defineEmits<{ stale: []; close: []; generate: [uid: string, trigger: EventTarget | null] }>()
const { t } = useI18n()
const titleId = useId()
const lookupForm = ref<HTMLFormElement>()
const uid = defineModel<string>('uid', { required: true })
const detail = defineModel<OperationsAnalyticsUserDetail | undefined>('detail', { required: true })
const loading = ref(false)
const searched = ref(false)
const validation = ref('')
const error = ref('')
let controller: AbortController | undefined

watch(uid, () => { validation.value = '' })
onScopeDispose(() => controller?.abort())

function focusInput(): void
{
  lookupForm.value?.querySelector('input')?.focus({ preventScroll: true })
}

function lookupUid(value: string): void
{
  uid.value = value
  void lookup(value)
}

defineExpose({ focusInput, lookupUid })

async function lookup(value: string): Promise<void>
{
  const entered = value.trim()
  if (!/^\d{1,19}$/.test(entered) || BigInt(entered) === 0n || BigInt(entered) > 9223372036854775807n)
  {
    validation.value = t('operationsAnalytics.invalidUid')
    return
  }
  controller?.abort()
  controller = new AbortController()
  const { signal } = controller
  detail.value = undefined
  loading.value = true
  searched.value = false
  error.value = ''
  try
  {
    const found = await OperationsAnalyticsAPI.lookup(props.report.reportId, BigInt(entered).toString(), signal)
    if (!signal.aborted)
    {
      detail.value = found ?? undefined
      searched.value = true
    }
  }
  catch (value)
  {
    if (!signal.aborted)
    {
      if (value instanceof ApiError && [401, 403, 404, 409].includes(value.status))
      {
        emit('stale')
      }
      error.value = value instanceof Error ? value.message : t('operationsAnalytics.loadFailed')
    }
  }
  finally
  {
    if (!signal.aborted)
    {
      loading.value = false
    }
  }
}
</script>

<style scoped>
.operations-lookup-panel {
  display: flex;
  flex-direction: column;
  max-height: min(34rem, 56dvh);
}

.operations-lookup-panel :deep(.content-card-body) {
  overscroll-behavior: contain;
}

.operations-lookup {
  display: flex;
  align-items: start;
  flex-wrap: wrap;
  gap: 12px;
  max-width: 34rem;
}

.operations-lookup > .v-input {
  flex: 1 1 10rem;
  min-width: 0;
}

.operations-lookup :deep(.card-actions) {
  min-height: 40px;
}

.operations-lookup-result {
  display: grid;
  gap: 12px;
  min-width: 0;
  margin-block-start: 16px;
}

.operations-lookup-identity {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 12px;
}
</style>
