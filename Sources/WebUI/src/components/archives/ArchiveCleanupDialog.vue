<template>
  <v-btn v-if="auth.canPurgeLiveArchives" size="small" variant="text" prepend-icon="mdi-trash-can-outline" @click="open">
    {{ t('archives.cleanup.action') }}
  </v-btn>
  <v-dialog v-model="opened" max-width="480" :persistent="busy" :aria-label="t('archives.cleanup.action')">
    <ContentCard :title="t('archives.cleanup.action')">
      <form :id="formId" class="form-stack" @submit.prevent="submit">
        <strong>{{ streamerName || streamerId }} · {{ t('archiveData.kinds.' + kind) }}</strong>
        <template v-if="count === undefined">
          <v-radio-group v-model="all" hide-details :disabled="busy">
            <v-radio :value="false" :label="t('archives.cleanup.before')"/>
            <v-radio :value="true" :label="t('archives.cleanup.all')"/>
          </v-radio-group>
          <v-date-input v-if="!all" v-model="cutoff" :label="t('archives.cleanup.cutoff')" :disabled="busy"
                        prepend-icon="" prepend-inner-icon="mdi-calendar" clearable/>
        </template>
        <template v-else>
          <p>{{ all ? t('archives.cleanup.all') : t('archives.cleanup.scope', {date: cutoff?.toLocaleDateString(locale)}) }}</p>
          <p role="status">{{ t('archives.cleanup.confirm', {count: formatNumber(count)}) }}</p>
        </template>
        <v-alert v-if="error" type="error" role="alert">{{ error }}</v-alert>
      </form>
      <template #actions>
        <v-btn variant="text" :disabled="busy" @click="opened = false">{{ t('components.common.cancel') }}</v-btn>
        <v-btn v-if="count !== undefined" variant="text" :disabled="busy" @click="count = undefined; error = ''">{{ t('archives.cleanup.edit') }}</v-btn>
        <v-btn type="submit" :form="formId" :color="count === undefined ? 'primary' : 'error'"
               :loading="busy" :disabled="(!all && !beforeUtc) || count === 0">
          {{ t(count === undefined ? 'archives.cleanup.preview' : 'archives.cleanup.delete') }}
        </v-btn>
      </template>
    </ContentCard>
  </v-dialog>
</template>

<script setup lang="ts">
import {computed, ref, useId, watch} from 'vue'
import {useI18n} from 'vue-i18n'
import {ArchiveSnapshotsAPI} from '@/apis/ArchiveSnapshotsAPI'
import ContentCard from '@/components/common/ContentCard.vue'
import {useAction} from '@/composables/useAction'
import type {ArchiveCleanupKind} from '@/models/archiveSnapshots'
import {useAuthStore} from '@/stores/auth'
import {formatNumber} from '@/utilities/format'

const props = defineProps<{streamerId: string; streamerName?: string; kind: ArchiveCleanupKind}>()
const emit = defineEmits<{cleaned: []}>()
const auth = useAuthStore()
const {t, locale} = useI18n()
const formId = useId()
const opened = ref(false)
const all = ref(false)
const cutoff = ref<Date | null>(null)
const count = ref<number>()
const {busy, error, run} = useAction()
const beforeUtc = computed(() => {
  const date = cutoff.value
  return date && Number.isFinite(date.getTime()) ? new Date(date.getFullYear(), date.getMonth(), date.getDate()).toISOString() : undefined
})

function open(): void {
  all.value = false
  cutoff.value = null
  count.value = undefined
  error.value = ''
  opened.value = true
}

async function submit(): Promise<void> {
  if (!auth.canPurgeLiveArchives || busy.value || (!all.value && !beforeUtc.value) || count.value === 0) { return }
  const preview = count.value === undefined
  const id = props.streamerId
  const kind = props.kind
  const result = await run(() => ArchiveSnapshotsAPI.cleanup(id, {
    kind, all: all.value, beforeUtc: all.value ? undefined : beforeUtc.value, expectedCount: count.value,
  }, preview))
  if (!result) { count.value = undefined; return }
  if (props.streamerId !== id || props.kind !== kind || !opened.value) { return }
  if (preview) {
    count.value = result.count
  } else {
    opened.value = false
    emit('cleaned')
  }
}

watch([() => props.streamerId, () => props.kind, () => auth.canPurgeLiveArchives], () => { opened.value = false })
</script>
