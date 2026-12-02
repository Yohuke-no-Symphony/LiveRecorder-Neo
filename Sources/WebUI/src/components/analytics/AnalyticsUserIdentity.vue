<template>
  <span class="analytics-user-identity">
    <component :is="actionTag" :href="profileUrl" :type="actionTag === 'button' ? 'button' : undefined"
               :target="profileUrl ? '_blank' : undefined" :rel="profileUrl ? 'noopener noreferrer' : undefined"
               :title="name" class="analytics-user-action" v-bind="$attrs">
      <EventAvatar :name="name" :sources="avatarSources"/>
      <span class="analytics-user-text">
        <span class="analytics-user-name">{{ name }}</span>
        <span v-if="showUid" class="analytics-user-uid text-caption text-medium-emphasis">UID {{ userId }}</span>
      </span>
    </component>
    <template v-if="uid && !displayOnly">
      <v-btn ref="copyButton" :icon="copied ? 'mdi-check' : 'mdi-content-copy'" :color="copied ? 'success' : undefined"
             variant="text" size="x-small" type="button" class="analytics-user-copy"
             :aria-label="`${copyLabel} ${uid}`" :title="copyLabel" @click.stop="copyUid"/>
      <span class="d-sr-only" role="status">{{ copied ? t('views.analytics.uidCopied') : '' }}</span>
    </template>
    <v-dialog v-if="manualUid" :model-value="true" max-width="360" :aria-label="copyLabel" @update:model-value="closeManualCopy">
      <ContentCard :title="copyLabel">
        <v-text-field :model-value="manualUid" label="UID" readonly autofocus hide-details density="compact"/>
        <p class="text-body-2 mt-2">{{ t('views.analytics.copyUidManually') }}</p>
        <template #actions>
          <v-btn variant="text" @click="closeManualCopy">{{ t('views.common.close') }}</v-btn>
        </template>
      </ContentCard>
    </v-dialog>
  </span>
</template>

<script setup lang="ts">
import {computed, nextTick, onScopeDispose, ref, useTemplateRef, type ComponentPublicInstance} from 'vue'
import {useI18n} from 'vue-i18n'
import ContentCard from '@/components/common/ContentCard.vue'
import EventAvatar from '@/components/events/EventAvatar.vue'
import {copyText} from '@/utilities/clipboard'
import {audienceAvatarUrl, audienceProfileUrl, audienceUserId} from '@/utilities/eventAssets'

defineOptions({inheritAttrs: false})
const props = defineProps<{ userId: string; userName: string; showUid?: boolean; asButton?: boolean; displayOnly?: boolean }>()
const {t} = useI18n()
const name = computed(() => props.userName.trim() || t('views.analytics.guest'))
const uid = computed(() => audienceUserId(props.userId))
const profileUrl = computed(() => props.displayOnly || props.asButton ? undefined : audienceProfileUrl(props.userId))
const actionTag = computed(() => !props.displayOnly && props.asButton ? 'button' : profileUrl.value ? 'a' : 'span')
const avatarSources = computed(() => {
  const avatar = audienceAvatarUrl(props.userId)
  return avatar ? [avatar] : []
})
const copyLabel = computed(() => t('views.analytics.copyUid'))
const copyButton = useTemplateRef<ComponentPublicInstance>('copyButton')
const copiedUid = ref<string>()
const copied = computed(() => copiedUid.value !== undefined && copiedUid.value === uid.value)
const manualUid = ref<string>()
let feedbackTimer: ReturnType<typeof setTimeout> | undefined

async function copyUid(): Promise<void> {
  const value = uid.value
  if (!value) {
    return
  }
  const success = await copyText(value)
  if (!copyButton.value || uid.value !== value) {
    return
  }
  clearTimeout(feedbackTimer)
  copiedUid.value = success ? value : undefined
  if (success) {
    feedbackTimer = setTimeout(() => { copiedUid.value = undefined }, 2000)
  } else {
    manualUid.value = value
  }
}

async function closeManualCopy(): Promise<void> {
  manualUid.value = undefined
  await nextTick()
  copyButton.value?.$el.focus()
}

onScopeDispose(() => clearTimeout(feedbackTimer))
</script>

<style scoped>
.analytics-user-identity,
.analytics-user-action {
  display: inline-flex;
  align-items: center;
  min-width: 0;
  max-width: 100%;
  vertical-align: middle;
}

.analytics-user-identity {
  gap: 4px;
}

.analytics-user-action {
  gap: 10px;
  color: inherit;
  text-decoration: none;
}

.analytics-user-copy {
  flex-shrink: 0;
}

.analytics-user-text {
  display: grid;
  min-width: 0;
  max-width: min(320px, 45vw);
}

.analytics-user-name {
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.analytics-user-uid {
  font-variant-numeric: tabular-nums;
  white-space: nowrap;
}

button.analytics-user-action {
  appearance: none;
  border: 0;
  background: transparent;
  cursor: pointer;
  font: inherit;
  text-align: start;
}

.analytics-user-action:is(a, button):hover .analytics-user-name {
  color: rgb(var(--v-theme-primary));
  text-decoration: underline;
  text-underline-offset: 3px;
}

.analytics-user-action:is(a, button):focus-visible,
.analytics-user-copy:focus-visible {
  border-radius: 4px;
  outline: 2px solid rgb(var(--v-theme-primary));
  outline-offset: 4px;
}
</style>
