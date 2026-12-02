import type { MessageSchema } from '../types'

export const operationsPreferencesZh = {
  title: 'AI 偏好分析',
  workUnavailable: '当前没有可执行偏好分析的运营分析 Worker。',
  samplesMissing: '本报告引用的依据均为统计数据。',
  refresh: '刷新 AI 状态',
  findings: '偏好发现',
  limitations: '分析限制',
  evidence: '证据 {count} 条',
  categories: {
    Room: '直播间偏好',
    Time: '互动时段',
    Monetary: '付费方式',
    Topic: '内容偏好',
  },
}

export const operationsPreferencesEn: MessageSchema<typeof operationsPreferencesZh> = {
  title: 'AI audience preferences',
  workUnavailable: 'No analytics worker is available for audience preferences.',
  samplesMissing: 'This report cites statistics as evidence.',
  refresh: 'Refresh AI status',
  findings: 'Findings',
  limitations: 'Limitations',
  evidence: '{count} evidence items',
  categories: {
    Room: 'Room preferences',
    Time: 'Interaction times',
    Monetary: 'Payment types',
    Topic: 'Topic preferences',
  },
}

export const operationsPreferencesJa: MessageSchema<typeof operationsPreferencesZh> = {
  title: 'AI 視聴傾向分析',
  workUnavailable: '視聴傾向分析を行える 運営分析 Worker が接続されていません。',
  samplesMissing: 'このレポートでは、集計データを根拠として引用しています。',
  refresh: 'AI の状態を更新',
  findings: '視聴傾向',
  limitations: '分析の制約',
  evidence: '根拠 {count} 件',
  categories: {
    Room: 'ルームの傾向',
    Time: '参加時間帯',
    Monetary: '支払いの傾向',
    Topic: 'トピックの傾向',
  },
}
