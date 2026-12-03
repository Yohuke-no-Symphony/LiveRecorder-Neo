<template>
  <v-select v-model="mode" :items="modes" :label="t('archives.captureMode')" :disabled="disabled"
            :hint="t('archives.captureModeHint')" persistent-hint/>
</template>

<script setup lang="ts">
import {computed} from 'vue'
import {useI18n} from 'vue-i18n'
import type {RecordingCaptureMode} from '@/models/media'

const mode = defineModel<RecordingCaptureMode>({required: true})
defineProps<{ disabled?: boolean }>()
const {t} = useI18n()
const modes = computed(() => [
  {title: t('archives.captureVideo'), value: 'Video'},
  {title: t('archives.captureDataOnly'), value: 'DataOnly'},
])
</script>
