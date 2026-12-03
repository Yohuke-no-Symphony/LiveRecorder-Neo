<template>
  <section class="video-comments" :class="{ 'thread-replies': rootRpid }" :aria-busy="loading" :aria-label="t('archiveData.comments.tab')">
    <ContentLoadError v-if="error" :message="error" @retry="load(requestedPage)"/>
    <template v-if="loading && !page">
      <div v-if="!rootRpid" class="comment-meta text-body-2" aria-hidden="true">
        <SkeletonBlock width="6ch"/><SkeletonBlock width="10ch"/>
      </div>
      <ul class="comment-list" aria-hidden="true">
        <li v-for="width in rootRpid ? ['48%', '64%'] : ['72%', '48%', '64%']" :key="width">
          <div class="comment-meta">
            <SkeletonBlock width="28px" height="28px" rounded="50%"/>
            <SkeletonBlock width="8ch"/><SkeletonBlock width="15ch"/>
          </div>
          <div class="comment-text"><SkeletonBlock :width="width"/></div>
        </li>
      </ul>
    </template>
    <v-progress-linear v-else-if="loading" indeterminate :aria-label="t('archiveData.comments.tab')"/>
    <template v-if="page">
      <div v-if="!rootRpid" class="comment-meta text-body-2 text-medium-emphasis" role="status">
        <span>{{ t('archiveData.comments.coverage.' + page.coverage) }}</span>
        <span v-if="page.archivedCount || page.coverage === 'Complete'">{{ t('archiveData.comments.count', { count: formatNumber(page.archivedCount) }) }}</span>
      </div>
      <ul v-if="page.items.length" class="comment-list">
        <li v-for="item in page.items" :key="item.rpid">
          <p v-if="item.isClearedParent" class="text-body-2 text-medium-emphasis">{{ t('archiveData.comments.clearedParent') }}</p>
          <div v-else class="comment-meta">
            <AnalyticsUserIdentity :user-id="item.uid" :user-name="item.name ?? ''" hide-uid-copy/>
            <time class="text-caption text-medium-emphasis" :datetime="item.publishedAtUtc">{{ formatDate(item.publishedAtUtc) }}</time>
          </div>
          <p v-if="!item.isClearedParent" class="comment-text">
            <InlineEmoticons :content="item.text" :emoticons="item.emoticons" :resolve-source="commentEmoticonSource"/>
          </p>
          <div class="comment-meta">
            <span v-if="item.likes != null" class="text-caption text-medium-emphasis">
              <v-icon icon="mdi-thumb-up-outline" size="small" :aria-label="t('archiveData.metrics.likes')" role="img"/>
              {{ formatNumber(item.likes) }}
            </span>
            <v-btn v-if="!rootRpid && (page.archivedReplies[item.rpid] || item.replyCount)" size="small" variant="text"
                   :aria-expanded="expanded === item.rpid" @click="expanded = expanded === item.rpid ? undefined : item.rpid">
              {{ t(expanded === item.rpid ? 'archiveData.comments.collapse' : 'archiveData.comments.expand') }}
              <span v-if="page.archivedReplies[item.rpid]" class="ms-1">{{ formatNumber(page.archivedReplies[item.rpid]!) }}</span>
            </v-btn>
          </div>
          <ArchiveVideoComments v-if="!rootRpid && expanded === item.rpid" :streamer-id="streamerId" :bvid="bvid" :root-rpid="item.rpid"/>
        </li>
      </ul>
      <p v-else-if="rootRpid" class="text-caption text-medium-emphasis">{{ t('archiveData.comments.empty') }}</p>
      <nav v-if="page.page > 1 || page.nextPage != null" class="comment-pagination" :aria-label="t('archiveData.comments.tab')">
        <v-btn icon="mdi-chevron-left" variant="text" size="small" :disabled="loading || page.page <= 1"
               :aria-label="t('operationsAnalytics.previousPage')" @click="load(page.page - 1)"/>
        <span>{{ page.page }}</span>
        <v-btn icon="mdi-chevron-right" variant="text" size="small" :disabled="loading || page.nextPage == null"
               :aria-label="t('operationsAnalytics.nextPage')" @click="load(page.nextPage ?? page.page)"/>
      </nav>
    </template>
  </section>
</template>

<script setup lang="ts">
import { onScopeDispose, ref, shallowRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { ArchiveSnapshotsAPI } from '@/apis/ArchiveSnapshotsAPI'
import AnalyticsUserIdentity from '@/components/analytics/AnalyticsUserIdentity.vue'
import ContentLoadError from '@/components/common/ContentLoadError.vue'
import SkeletonBlock from '@/components/common/SkeletonBlock.vue'
import InlineEmoticons from '@/components/events/InlineEmoticons.vue'
import type { ArchiveVideoCommentPage } from '@/models/archiveSnapshots'
import { formatDate, formatNumber } from '@/utilities/format'

const props = defineProps<{ streamerId: string; bvid: string; rootRpid?: string }>()
const { t } = useI18n()
const page = shallowRef<ArchiveVideoCommentPage>()
const expanded = ref<string>()
const requestedPage = ref(1)
const loading = ref(false)
const error = ref('')
let controller: AbortController | undefined

function commentEmoticonSource(value: string): string | undefined
{
  try
  {
    const url = new URL(value)
    if (url.protocol === 'https:' && url.hostname.endsWith('.hdslb.com') && !url.port && !url.username && !url.password)
    {
      return url.href
    }
  }
  catch { return undefined }
}

async function load(number: number): Promise<void>
{
  controller?.abort()
  controller = new AbortController()
  const { signal } = controller
  requestedPage.value = number
  expanded.value = undefined
  loading.value = true
  error.value = ''
  try
  {
    const result = await ArchiveSnapshotsAPI.comments(props.streamerId, props.bvid, number, props.rootRpid, signal)
    if (!signal.aborted) { page.value = result }
  }
  catch (cause)
  {
    if (!signal.aborted) { error.value = cause instanceof Error ? cause.message : t('components.common.operationFailed') }
  }
  finally { if (!signal.aborted) { loading.value = false } }
}
watch(() => [props.streamerId, props.bvid, props.rootRpid], () => { page.value = undefined; void load(1) }, { immediate: true })
onScopeDispose(() => controller?.abort())
</script>

<style scoped>
.video-comments { padding: var(--ui-card-padding); }
.thread-replies { margin-block-start: 8px; border-inline-start: 2px solid rgba(var(--v-theme-on-surface), .12); padding-block: 0; }
.comment-list { list-style: none; padding: 0; }
.comment-list > li { padding-block: 12px; }
.comment-list > li + li { border-block-start: 1px solid rgba(var(--v-theme-on-surface), .12); }
.comment-meta, .comment-pagination { display: flex; flex-wrap: wrap; align-items: center; gap: 4px 12px; }
.comment-pagination { justify-content: flex-end; }
.comment-text { margin: 6px 0; white-space: pre-wrap; overflow-wrap: anywhere; }
</style>
