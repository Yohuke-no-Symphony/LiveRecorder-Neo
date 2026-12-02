<template>
  <div class="danmu-content message-text">
    <i18n-t v-if="replyName" keypath="components.events.reply" tag="span" scope="global" class="reply-name">
      <template #name><AudienceUidCopy :name="replyName" :user-id="replyIsMystery ? undefined : event.payload?.replyUid"/></template>
    </i18n-t>
    <InlineEmoticons :content="content" :emoticons="event.payload?.emoticons" :session-id="sessionId"
                     :sequence="event.sequence" :sticker="event.payload?.isEmoticon === true"/>
  </div>
</template>

<script setup lang="ts">
import {useI18n} from 'vue-i18n'
import {computed} from 'vue'
import type {RecordedEvent} from '@/models/media'
import {textValue} from '@/utilities/eventPresentation'
import InlineEmoticons from '@/components/events/InlineEmoticons.vue'
import AudienceUidCopy from '@/components/common/AudienceUidCopy.vue'

const {t} = useI18n()
const props = defineProps<{ event: RecordedEvent; sessionId?: string }>()
const replyIsMystery = computed(() => props.event.payload?.replyIsMystery === true)
const replyName = computed(() => replyIsMystery.value ? t('components.events.mystery') : textValue(props.event.payload?.replyUserName))
const content = computed(() => textValue(props.event.payload?.content) || props.event.text)
</script>

<style scoped>
.message-text {
  white-space: pre-wrap;
  overflow-wrap: anywhere;
}

.reply-name {
  color: rgb(var(--v-theme-secondary));
}
</style>
