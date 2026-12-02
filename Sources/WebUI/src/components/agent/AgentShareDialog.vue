<template>
  <ContentCard :title="t('agentChat.share')">
    <template v-if="links.length" #header-actions>
      <v-btn variant="text" size="small" :disabled="busy || loading"
             @click="selectedLinkId = activeLink ? undefined : links[0]?.id">
        {{ t(activeLink ? 'agentChat.newShareLink' : 'agentChat.savedShareLinks') }}
      </v-btn>
    </template>
    <div v-if="activeLink" class="form-stack">
      <v-select v-if="links.length > 1" v-model="selectedLinkId" :items="links" item-title="throughQuestion" item-value="id"
                :label="t('agentChat.savedShareLinks')" :disabled="busy || loading" hide-details>
        <template #item="{item, props: itemProps}">
          <v-list-item v-bind="itemProps" role="option" :subtitle="shareLinkDetails(item)"/>
        </template>
      </v-select>
      <v-text-field v-else :model-value="activeLink.throughQuestion" :label="t('agentChat.shareThrough')" readonly hide-details/>
      <v-checkbox :model-value="activeLink.allowUnprivilegedView" :label="t('agentChat.allowUnprivilegedView')"
                  aria-readonly="true" readonly hide-details/>
      <ShareLinkField :link="linkUrl(activeLink.token)"/>
      <p v-if="manualCopy" class="text-body-2" role="status">{{ t('sharing.manualCopy') }}</p>
    </div>
    <form v-else :id="formId" class="form-stack" @submit.prevent="publish">
      <template v-if="eligible.length">
        <v-select v-model="through" :items="eligible" item-title="question" item-value="id" :label="t('agentChat.shareThrough')"
                  :disabled="busy" hide-details/>
        <v-checkbox v-model="allowUnprivilegedView" :label="t('agentChat.allowUnprivilegedView')" :disabled="busy"
                    :hint="t('agentChat.unprivilegedViewHint')" persistent-hint/>
      </template>
      <p v-else class="text-body-2 muted" role="status">{{ t('agentChat.shareWaitForTurn') }}</p>
    </form>
    <v-alert v-if="error" class="mt-3" type="error" density="compact">{{ error }}</v-alert>
    <ContentLoadError v-if="loadError" class="mt-3" :message="loadError" @retry="loadLinks"/>
    <ContentLoading v-if="loading" class="mt-3"/>
    <v-snackbar :model-value="!!notice" location="bottom center" color="surface-variant"
                style="--v-layout-left: 0px; --v-layout-right: 0px" min-width="min(344px, 100%)" _disable-global-stack
                @update:model-value="notice = ''">
      <div class="text-center">{{ notice }}</div>
    </v-snackbar>
    <template #actions>
      <v-btn variant="text" :disabled="busy" @click="emit('close')">{{ t('agentChat.close') }}</v-btn>
      <v-btn v-if="activeLink" variant="text" color="error" :loading="busy" :disabled="busy || loading"
             @click="revoke(activeLink.id)">{{ t('sharing.revoke') }}</v-btn>
      <v-btn :form="activeLink ? undefined : formId" :type="activeLink ? 'button' : 'submit'" color="primary"
             :prepend-icon="activeLink ? 'mdi-content-copy' : undefined" :loading="!activeLink && busy"
             :disabled="busy || loading || (!activeLink && !through)" @click="activeLink && copy(activeLink)">
        {{ t(activeLink ? 'sharing.copy' : 'sharing.create') }}
      </v-btn>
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
const selectedLinkId = ref<string>()
const activeLink = computed(() => links.value.find(link => link.id === selectedLinkId.value))
const {busy, error, run} = useAction()
const loading = ref(false), loadError = ref(''), notice = ref('')
const manualCopy = ref(false)
const controller = new AbortController()
let clientId: string | undefined

watch(eligible, turns => {
  if (!turns.some(turn => turn.id === through.value)) { through.value = turns[0]?.id }
}, {immediate:true, flush:'sync'})
watch(busy, value => emit('busy', value), {flush:'sync'})
watch([through, allowUnprivilegedView], () => { clientId = undefined }, {flush:'sync'})
watch(selectedLinkId, () => {
  error.value = ''
  notice.value = ''
  manualCopy.value = false
}, {flush:'sync'})
onMounted(loadLinks)
onScopeDispose(() => { controller.abort(); emit('busy', false) })

async function loadLinks() {
  if (loading.value || busy.value) { return }
  loading.value = true
  loadError.value = ''
  try {
    const result = await AgentAPI.managedShares(props.conversationId, controller.signal)
    if (!controller.signal.aborted) {
      if (!links.value.length || (selectedLinkId.value && !result.some(link => link.id === selectedLinkId.value))) {
        selectedLinkId.value = result[0]?.id
      }
      links.value = result
    }
  } catch (cause) {
    if (!controller.signal.aborted) { loadError.value = (cause as Error).message }
  } finally { loading.value = false }
}

async function publish() {
  const turnId = through.value
  if (loading.value || busy.value || activeLink.value || !turnId) { return }
  notice.value = ''
  await run(async () => {
    clientId ??= createAgentRequestId()
    const link = await AgentAPI.publishShare(props.conversationId, turnId, allowUnprivilegedView.value, clientId)
    links.value = [link, ...links.value.filter(item => item.id !== link.id)]
    selectedLinkId.value = link.id
    clientId = undefined
  })
}

async function revoke(id: string) {
  if (loading.value || busy.value) { return }
  notice.value = ''
  await run(async () => {
    await AgentAPI.revokeShare(props.conversationId, id)
    links.value = links.value.filter(item => item.id !== id)
    selectedLinkId.value = links.value[0]?.id
    notice.value = t('agentChat.revoked')
  })
}

function linkUrl(token: string): string {
  return absoluteShareLink(router.resolve({name: 'shared-agent', params: {token}}).href)
}

function shareLinkDetails(link: AgentShareLink): string {
  const access = t(link.allowUnprivilegedView ? 'agentChat.allowUnprivilegedView' : 'agentChat.privilegedViewOnly')
  return `${formatDate(link.publishedAtUtc)} · ${access}`
}

async function copy(link: AgentShareLink) {
  const copied = await copyShareLink(linkUrl(link.token))
  if (activeLink.value?.id === link.id && !busy.value) {
    manualCopy.value = !copied
    notice.value = copied ? t('sharing.copied') : ''
  }
}
</script>
