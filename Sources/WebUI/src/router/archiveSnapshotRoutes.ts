import type {RouteRecordRaw} from 'vue-router'
import { PERMISSIONS } from '@/models/auth'
import { routePage } from './routePage'

export const archiveSnapshotRoutes: RouteRecordRaw[] = [
  { path: 'audience', name: 'archive-streamer-audience', props: true,
    component: routePage(() => import('@/components/archives/ArchiveAudienceSnapshots.vue')),
    meta: { permissions: [PERMISSIONS.viewArchiveSnapshots], breadcrumbs: [{ titleKey: 'archives.title', to: '/archives' }, { titleKey: 'archives.audience' }] } },
  { path: 'guards', name: 'archive-streamer-guards', props: true,
    component: routePage(() => import('@/components/archives/ArchiveGuardSnapshots.vue')),
    meta: { permissions: [PERMISSIONS.viewArchiveSnapshots], breadcrumbs: [{ titleKey: 'archives.title', to: '/archives' }, { titleKey: 'archives.guards' }] } },
  { path: 'videos', name: 'archive-streamer-videos', props: true,
    component: routePage(() => import('@/components/archives/ArchiveVideoSnapshots.vue')),
    meta: { permissions: [PERMISSIONS.viewArchiveSnapshots], breadcrumbs: [{ titleKey: 'archives.title', to: '/archives' }, { titleKey: 'archives.videos' }] } },
]
