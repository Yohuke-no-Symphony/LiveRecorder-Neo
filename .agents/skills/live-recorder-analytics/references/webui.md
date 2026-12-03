# WebUI and Data Controls

## Load reports and retain the selected range

- Stream analytics uses [ArchiveSessionAnalytics](../../../../Sources/WebUI/src/components/archives/ArchiveSessionAnalytics.vue) and [MediaAPI](../../../../Sources/WebUI/src/apis/MediaAPI.ts) for session and range data. Charts and timelines emit the same recording offset range. Statistics and exports use the applied range. Abort the older request when switching sessions or ranges and use the request generation to discard late results. Keep the last valid statistics and their range if the next range request fails. Continue revenue detail pages with [useAnalyticsContributions](../../../../Sources/WebUI/src/composables/useAnalyticsContributions.ts).
- Operations analytics uses [OperationsAnalyticsView](../../../../Sources/WebUI/src/views/OperationsAnalyticsView.vue), [useOperationsAnalytics](../../../../Sources/WebUI/src/composables/useOperationsAnalytics.ts), and [OperationsAnalyticsAPI](../../../../Sources/WebUI/src/apis/OperationsAnalyticsAPI.ts). Open a historical report with `?report=` and use its saved rooms, dates, and calculation parameters. Changes to filters or presets in the generation form are inputs for a new report. Cancel older requests and reset user and chart state when switching reports. Report-wide statistics in ranking responses come from the report snapshot. Sorting, thresholds, and pagination update the ranking rows.
- Format actual timestamps in the report's time zone. Use [reportDisplay](../../../../Sources/WebUI/src/components/operationsAnalytics/reportDisplay.ts) for operating-day labels, ratios, observation periods, and room legends. Preserve the operating date assigned by the server when rendering daily labels. Reuse existing formatters for counts and CNY amounts.

## Users and rooms

- Validate canonical decimal UIDs with [eventAssets](../../../../Sources/WebUI/src/utilities/eventAssets.ts) and preserve exact strings beyond JavaScript's safe integer range. Use [AnalyticsUserIdentity](../../../../Sources/WebUI/src/components/analytics/AnalyticsUserIdentity.vue) and [EventAvatar](../../../../Sources/WebUI/src/components/events/EventAvatar.vue) for nicknames and avatars. If an avatar fails to load, show the nickname's initial. Allow copying valid UIDs and offer the selectable original value if clipboard access fails.
- Stream analytics user tables link to Bilibili profiles by default. Operations rankings use `asButton` to open the shared bottom [OperationsUserLookup](../../../../Sources/WebUI/src/components/operationsAnalytics/OperationsUserLookup.vue) panel. Keep copying and opening details as separate actions. Restore focus to the trigger when the panel closes. Individual AI views reuse the identity component.
- `interactionsByHour` in user details groups interactions by hour of day. For a trend by operating date, use daily user aggregates and handle historical snapshots that lack the field.
- Use `roomIdentity` from the report or room directory and [OperationsRoomBadge](../../../../Sources/WebUI/src/components/operationsAnalytics/OperationsRoomBadge.vue) for streamer display. Show avatars and nicknames in tables and legends. Use room IDs for reads, deduplication, and comparisons.

## Data controls

| Scenario | Shared component | What to verify |
| --- | --- | --- |
| Rankings, user tables, and details | [AnalyticsTable](../../../../Sources/WebUI/src/components/analytics/AnalyticsTable.vue), [OperationsDataTable](../../../../Sources/WebUI/src/components/operationsAnalytics/OperationsDataTable.vue) | Preserve native row and column headers, one keyboard-scrollable region, numeric alignment, and the optional Vuetify fixed header. The entire fixed header covers scrolling content. Check fractional-pixel scrolling and horizontal scrolling on narrow screens. |
| Section navigation and positioning | [AnalyticsContents](../../../../Sources/WebUI/src/components/analytics/AnalyticsContents.vue) | Use stable IDs for triggers and focusable sections. Include the actual height of fixed bars in scroll offsets. Use the section selector on narrow screens. |
| Charts and their data tables | [EChartSurface](../../../../Sources/WebUI/src/components/analytics/EChartSurface.vue), [OperationsChartCard](../../../../Sources/WebUI/src/components/operationsAnalytics/OperationsChartCard.vue) | Reuse container sizing, resize handling, teardown, and theme behavior. Lay out ticks and labels based on the chart container. Make the data table expandable by keyboard. |
| Hover, tap, and chart styling | [analyticsChartTooltip](../../../../Sources/WebUI/src/components/analytics/analyticsChartTooltip.ts), [`sankeyPaths`](../../../../Sources/WebUI/src/components/operationsAnalytics/sankeyPaths.ts) | Use a structured title and metric rows. Allow long nicknames to wrap. Sankey diagrams follow actual upstream and downstream contributions. Reuse hover, tap, background-tap reset, and data table behavior. |
| Linked stream timelines | [RelationshipCharts](../../../../Sources/WebUI/src/components/analytics/RelationshipCharts.vue), [relationshipData](../../../../Sources/WebUI/src/components/analytics/relationshipData.ts) | Use the same pointer timestamp on all three timelines. At a sample boundary, read the new interval. Display genuine zero as `0` and missing samples as `—`. |

Use the same values and denominators in each card's chart, tooltip, and data table. Show `—` for an undefined share. Use i18n for user-facing labels in Chinese, English, and Japanese. Display avatars and nicknames from the archived or directory identity.

## Frontend verification

Choose affected tests from `Sources/WebUI`.

- Session ranges, UID actions, historical snapshots, rankings, and the bottom lookup panel use `Tests/analytics.test.ts`, `Tests/operationsAnalytics.test.ts`, and `Tests/eventMessages.test.ts`.
- Timelines, chart sizing, and tooltips use `Tests/chartAlignment.test.ts`, `Tests/relationshipData.test.ts`, and `Tests/operationsChartLayout.test.ts`.
- Sankey diagrams, report-wide statistics, and denominators use `Tests/operationsSankeyFlow.test.ts` and `Tests/operationsValueInsights.test.ts`. For copy changes, include `Tests/localization.test.ts`.
- Run `pnpm type-check` and `pnpm build` after WebUI code changes. For headers or label layouts, check both themes and a narrow viewport. A width of 390px works for regression checks. Verify the affected scrolling headers, long nicknames, keyboard access to data tables, and focus restoration.
