<template>
  <ContentCard :title="t('agentChat.share')">
    <form :id="formId" class="form-stack" @submit.prevent="publish">
      <template v-if="eligible.length">
        <v-select v-model="through" :items="eligible" item-title="question" item-value="id" :label="t('agentChat.shareThrough')"
                  :disabled="busy" hide-details/>
        <v-checkbox v-model="allowUnprivilegedView" :label="t('agentChat.allowUnprivilegedView')" :disabled="busy"
                    :hint="t('agentChat.unprivilegedViewHint')" persistent-hint/>
      </template>
      <p v-else class="text-body-2 muted" role="status">{{ t('agentChat.shareWaitForTurn') }}</p>
      <v-alert v-if="error" type="error" density="compact">{{ error }}</v-alert>
    </form>
    <ContentLoadError v-if="loadError" :message="loadError" @retry="loadLinks"/>
    <ContentLoading v-if="loading"/>
    <ul v-if="links.length" class="share-links">
      <li v-for="link in links" :key="link.id">
        <p class="share-link-question">{{ t('agentChat.linkThrough', {question: link.throughQuestion}) }}</p>
        <p class="text-body-2 muted"><time :datetime="link.publishedAtUtc">{{ formatDate(link.publishedAtUtc) }}</time> ·
          {{ t(link.allowUnprivilegedView ? 'agentChat.allowUnprivilegedView' : 'agentChat.privilegedViewOnly') }}</p>
        <ShareLinkField :link="linkUrl(link.token)"/>
        <div class="share-link-actions">
          <v-btn variant="text" size="small" :disabled="busy || loading" @click="revoke(link.id)">{{ t('sharing.revoke') }}</v-btn>
          <v-btn variant="tonal" size="small" prepend-icon="mdi-content-copy" :disabled="busy" @click="copy(link)">{{ t('sharing.copy') }}</v-btn>
        </div>
      </li>
    </ul>
    <p v-if="notice" class="text-body-2 mt-2" role="status">{{ notice }}</p>
    <template #actions>
      <v-btn variant="text" :disabled="busy" @click="emit('close')">{{ t('agentChat.close') }}</v-btn>
      <v-btn :form="formId" type="submit" color="primary" :loading="busy" :disabled="busy || loading || !through">{{ t('sharing.create') }}</v-btn>
    </template>
  </ContentCard>
</template>

<script setup lang="ts">
import {computed, onMounted, onScopeDispose, ref, useId, watch} from 'vue'
import {useI18n} from 'vue-i18n'
import {useRouter} from 'vue-router'
import {AgentAPI} from '@/apis/AgentAPI'
import ContentCard from '@/components/common/ContentCard.vue'
import ContentLoadError from '@/components/common/ContentLoadError.vue'
import ContentLoading from '@/components/common/ContentLoading.vue'
import ShareLinkField from '@/components/common/ShareLinkField.vue'
import {useAction} from '@/composables/useAction'
import {agentTurnActive, createAgentRequestId, type AgentShareLink, type AgentTurn} from '@/models/agentChat'
import {formatDate} from '@/utilities/format'
import {absoluteShareLink, copyShareLink} from '@/utilities/shareLinks'

const props = defineProps<{conversationId: string; turns: AgentTurn[]}>()
const emit = defineEmits<{close: []; busy: [value: boolean]}>()
const {t} = useI18n()
const router = useRouter()
const formId = useId()
const eligible = computed(() => {
  const firstActive = props.turns.findIndex(turn => agentTurnActive(turn.state))
  return props.turns.slice(0, firstActive < 0 ? undefined : firstActive).reverse()
})
const through = ref<string>()
const allowUnprivilegedView = ref(false)
const links = ref<AgentShareLink[]>([])
const {busy, error, run} = useAction()
const loading = ref(false), loadError = ref(''), notice = ref('')
const controller = new AbortController()
let clientId: string | undefined

watch(eligible, turns => {
  if (!turns.some(turn => turn.id === through.value)) { through.value = turns[0]?.id }
}, {immediate:true, flush:'sync'})
watch(busy, value => emit('busy', value), {flush:'sync'})
watch([through, allowUnprivilegedView], () => { clientId = undefined }, {flush:'sync'})
onMounted(loadLinks)
onScopeDispose(() => { controller.abort(); emit('busy', false) })

async function loadLinks() {
  if (loading.value || busy.value) { return }
  loading.value = true
  loadError.value = ''
  try {
    const result = await AgentAPI.managedShares(props.conversationId, controller.signal)
    if (!controller.signal.aborted) { links.value = result }
  } catch (cause) {
    if (!controller.signal.aborted) { loadError.value = (cause as Error).message }
  } finally { loading.value = false }
}

async function publish() {
  const turnId = through.value
  if (loading.value || busy.value || !turnId) { return }
  notice.value = ''
  await run(async () => {
    clientId ??= createAgentRequestId()
    const link = await AgentAPI.publishShare(props.conversationId, turnId, allowUnprivilegedView.value, clientId)
    links.value = [link, ...links.value.filter(item => item.id !== link.id)]
    clientId = undefined
    notice.value = t('agentChat.linkCreated')
  })
}

async function revoke(id: string) {
  if (loading.value || busy.value) { return }
  notice.value = ''
  await run(async () => {
    await AgentAPI.revokeShare(props.conversationId, id)
    links.value = links.value.filter(item => item.id !== id)
    notice.value = t('agentChat.revoked')
  })
}

function linkUrl(token: string): string {
  return absoluteShareLink(router.resolve({name: 'shared-agent', params: {token}}).href)
}

async function copy(link: AgentShareLink) {
  const copied = await copyShareLink(linkUrl(link.token))
  if (links.value.some(item => item.id === link.id)) {
    notice.value = t(copied ? 'sharing.copied' : 'sharing.manualCopy')
  }
}
</script>

<style scoped>
.share-links { display: grid; margin-top: var(--ui-form-gap); padding: 0; list-style: none; }
.share-links li { display: grid; gap: 6px; min-width: 0; padding-block: 12px; border-top: 1px solid rgba(var(--v-theme-on-surface), .12); }
.share-link-question { overflow-wrap: anywhere; font-weight: 600; }
.share-link-actions { display: flex; justify-content: flex-end; flex-wrap: wrap; gap: 8px; }
</style>
