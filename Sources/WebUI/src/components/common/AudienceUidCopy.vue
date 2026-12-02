<template>
  <slot :uid="uid" :copied="copied" :copy="copy" :label="copyLabel">
    <button v-if="uid" type="button" class="copyable-name" v-bind="$attrs"
            :title="`${name} · ${copyLabel}`" :aria-label="`${name} · ${copyLabel}`" @click.stop="copy">
      {{ copied ? t('views.analytics.uidCopied') : name }}
    </button>
    <span v-else v-bind="$attrs" :title="name">{{ name }}</span>
  </slot>
  <span v-if="uid" class="d-sr-only" role="status">{{ copied ? t('views.analytics.uidCopied') : '' }}</span>
  <v-dialog v-if="manualUid" :model-value="true" max-width="360" :aria-label="copyLabel" @update:model-value="closeManualCopy">
    <ContentCard :title="copyLabel">
      <v-text-field :model-value="manualUid" label="UID" readonly autofocus hide-details density="compact"/>
      <p class="text-body-2 mt-2">{{ t('views.analytics.copyUidManually') }}</p>
      <template #actions>
        <v-btn variant="text" @click="closeManualCopy">{{ t('views.common.close') }}</v-btn>
      </template>
    </ContentCard>
  </v-dialog>
</template>

<script setup lang="ts">
import {computed, nextTick, onScopeDispose, ref, watch} from 'vue'
import {useI18n} from 'vue-i18n'
import ContentCard from './ContentCard.vue'
import {copyText} from '@/utilities/clipboard'
import {audienceUserId} from '@/utilities/eventAssets'

defineOptions({inheritAttrs: false})
const props = defineProps<{ userId?: unknown; name?: string }>()
const {t} = useI18n()
const uid = computed(() => audienceUserId(props.userId))
const copyLabel = computed(() => t('views.analytics.copyUid'))
const copied = ref(false)
const manualUid = ref<string>()
let trigger: HTMLElement | undefined
let timer: ReturnType<typeof setTimeout> | undefined
let generation = 0

function reset(): void {
  generation++
  clearTimeout(timer)
  trigger = undefined
  copied.value = false
  manualUid.value = undefined
}

async function copy(event: MouseEvent): Promise<void> {
  const value = uid.value
  if (!value) return
  reset()
  trigger = event.currentTarget as HTMLElement
  const operation = generation
  const success = await copyText(value)
  if (operation !== generation) return
  if (success) {
    copied.value = true
    timer = setTimeout(() => { copied.value = false }, 2000)
  } else {
    manualUid.value = value
  }
}

async function closeManualCopy(): Promise<void> {
  manualUid.value = undefined
  await nextTick()
  trigger?.focus()
}

watch(uid, reset, {flush: 'sync'})
onScopeDispose(reset)
</script>

<style scoped>
.copyable-name {
  color: inherit;
  font: inherit;
  text-align: start;
  cursor: pointer;
  border: 0;
  background: transparent;
  padding: 0;
}

.copyable-name:hover {
  color: rgb(var(--v-theme-primary));
  text-decoration: underline;
}

.copyable-name:focus-visible {
  border-radius: 3px;
  outline: 2px solid rgb(var(--v-theme-primary));
  outline-offset: 2px;
}
</style>
