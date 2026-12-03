export type GuardMembershipStatus = 'Unavailable' | 'NotListed' | 'Observed' | 'Stale' | 'Purged'

export interface GuardMembership
{
  roomId: string
  snapshotId?: string | null
  observedAtUtc?: string | null
  guardLevel?: number | null
  accompanyDays?: number | null
  status: GuardMembershipStatus
  guardCount: number
  guardAmount: number
}

export interface GuardMembershipGroup
{
  guardLevel?: number | null
  interactionUsers: number
  payingUsers: number
  payingRate: number | null
  guardCount: number
  guardAmount: number
}

export interface GuardMembershipRoom
{
  roomId: string
  snapshotId?: string | null
  observedAtUtc?: string | null
  status: Exclude<GuardMembershipStatus, 'NotListed'>
  coveredUsers: number
  groups: GuardMembershipGroup[]
}

export interface GuardMembershipPage
{
  asOfUtc: string
  items: GuardMembershipRoom[]
  page: number
  pageSize: number
  total: number
  nextPage?: number | null
}
