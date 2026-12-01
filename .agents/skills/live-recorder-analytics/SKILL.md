---
name: live-recorder-analytics
description: Develop or review archive reads, audience UIDs, nicknames and avatars, metric definitions, tables, and charts for Stream analytics and Operations analytics in Yohuke Live Recorder. Use for session ranges, historical multi-room snapshots, rankings, UID lookup, and AI evidence reads.
---

# Stream and Operations Analytics

Start with the page and endpoint that own the data scope. Stream analytics uses the session and recording offsets. Operations analytics uses the report ID and the query parameters, time zone, and source versions captured when the report was generated.

## Read data and resolve audience identities

- Both features share archive event projection and revenue calculations. Reuse source selection after merges or splits, clipping, event deduplication, live translation rules, and amount definitions. Before changing a metric, identify the scope and denominators for interactions, distinct users, and paying users.
- Use half-open ranges `[start, end)` for recording offsets and UTC report bounds. Calculate the selected operating days using the report time zone and its operating-day start. Use the same range and source versions for nickname, evidence, and detail reads.
- Preserve Bilibili UIDs as strings in APIs, UI state, lookup keys, avatar URLs, and clipboard actions. Nicknames are display data from the archive. Use the identity component's fallback for missing nicknames or avatars and preserve the statistics and actions for that UID.
- Check current permissions and session visibility or report ownership before reading. Use the published artifact for historical report summaries, details, and rankings. Ranking filters and pagination apply to ranking rows.
- Read [Data access and audience identity](references/data-access.md) when changing endpoints, archive reads, reports, nickname resolution, or AI evidence.

## Build data controls

- Reuse `AnalyticsTable`, `AnalyticsUserIdentity`, `AnalyticsContents`, `EChartSurface`, and `analyticsChartTooltip`. Use `OperationsDataTable`, `OperationsChartCard`, and `OperationsRoomBadge` for operations reports.
- Use the same data and denominators in tables and charts. Follow the product's terminology for revenue, Super Chat, gifts, memberships, red packets, and live translation. Distinguish actual zero, missing observations, unknown amounts, and undefined shares.
- Read [WebUI and data controls](references/webui.md) when changing page data loading, identity interactions, tables, or charts. Follow [live-recorder-ui-design](../live-recorder-ui-design/SKILL.md) for cards, dialogs, and layouts.

Select regression tests from the relevant reference. For a new metric, compare the summary, paginated details, and charts using the same fixture, including range boundaries and missing data that could change the result.
