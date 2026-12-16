# Corra Intelligence operations (generated)

Contract `corra-intelligence-2026-12-16.yaml`; 65 operations; 64 available, 1 planned.

| Operation | HTTP | Availability | Paginator | Retry-safe | Idempotency-Key | Waiters |
|---|---|---|---|---|---|---|
| `GetCallerIdentityAsync` | GET `/caller-identity` | available |  | yes |  |  |
| `GetCurrentPrincipalAsync` | GET `/auth/me` | available |  | yes |  |  |
| `ListWorkspacesAsync` | GET `/auth/workspaces` | planned | yes | yes |  |  |
| `ListDashboardsAsync` | GET `/dashboards` | available | yes | yes |  |  |
| `GetDashboardAsync` | GET `/dashboards/{dashboard_id}` | available |  | yes |  |  |
| `ListDashboardPagesAsync` | GET `/dashboards/{dashboard_id}/pages` | available | yes | yes |  |  |
| `GetDashboardGlobalFiltersAsync` | GET `/dashboards/{dashboard_id}/global-filters` | available |  | yes |  |  |
| `ListChartsAsync` | GET `/charts` | available | yes | yes |  |  |
| `GetChartAsync` | GET `/charts/{chart_id}` | available |  | yes |  |  |
| `GetChartDataAsync` | GET `/charts/{chart_id}/data` | available |  | yes |  |  |
| `QueryChartDataAsync` | POST `/charts/{chart_id}/preview` | available |  | yes |  |  |
| `ListChartTimeGrainsAsync` | GET `/charts/{chart_id}/time-grains` | available |  | yes |  |  |
| `DrillChartAsync` | POST `/charts/{chart_id}/drill` | available |  | yes |  |  |
| `ValidateQueryAsync` | POST `/query/validate` | available |  | yes |  |  |
| `ExecuteQueryAsync` | POST `/query/execute` | available |  | yes |  |  |
| `AskInsightsAgentAsync` | POST `/ai/chat` | available |  |  | yes |  |
| `GetAnswerInsightsAsync` | GET `/ai/chat/messages/{message_id}/insights` | available |  | yes |  | `WaitUntilAnswerInsightsReadyAsync` |
| `ListConversationsAsync` | GET `/ai/chats` | available | yes | yes |  |  |
| `GetConversationAsync` | GET `/ai/chats/{chat_id}` | available |  | yes |  |  |
| `GetAnswerChartDataAsync` | GET `/ai/sessions/{session_id}/charts/{chart_index}/data` | available |  | yes |  |  |
| `SaveAnswerChartAsync` | POST `/ai/chart/save` | available |  |  | yes |  |
| `ListAgentRunsAsync` | GET `/ai/runs` | available | yes | yes |  |  |
| `GetChartAnalysisAsync` | GET `/analysis/chart/{chart_id}` | available |  | yes |  |  |
| `StartChartAnalysisAsync` | POST `/analysis/chart/{chart_id}` | available |  | yes | yes |  |
| `GetDashboardAnalysisAsync` | GET `/analysis/dashboard/{dashboard_id}` | available |  | yes |  |  |
| `StartDashboardAnalysisAsync` | POST `/analysis/dashboard/{dashboard_id}` | available |  | yes | yes |  |
| `GetAnalysisRunAsync` | GET `/analysis/run/{run_id}` | available |  | yes |  | `WaitUntilAnalysisRunCompleteAsync` |
| `CancelAnalysisRunAsync` | POST `/analysis/run/{run_id}/cancel` | available |  | yes |  |  |
| `ListScheduledAnalysesAsync` | GET `/ai/schedules` | available | yes | yes |  |  |
| `CreateScheduledAnalysisAsync` | POST `/ai/schedules` | available |  |  | yes |  |
| `PreviewScheduleAsync` | POST `/ai/schedules/preview` | available |  | yes |  |  |
| `GetScheduledAnalysisAsync` | GET `/ai/schedules/{schedule_id}` | available |  | yes |  |  |
| `UpdateScheduledAnalysisAsync` | PATCH `/ai/schedules/{schedule_id}` | available |  |  |  |  |
| `DeleteScheduledAnalysisAsync` | DELETE `/ai/schedules/{schedule_id}` | available |  | yes |  |  |
| `PauseScheduledAnalysisAsync` | POST `/ai/schedules/{schedule_id}/pause` | available |  | yes |  |  |
| `ResumeScheduledAnalysisAsync` | POST `/ai/schedules/{schedule_id}/resume` | available |  | yes |  |  |
| `RunScheduledAnalysisAsync` | POST `/ai/schedules/{schedule_id}/run` | available |  |  | yes |  |
| `ListScheduledAnalysisRunsAsync` | GET `/ai/schedules/{schedule_id}/runs` | available | yes | yes |  |  |
| `GetScheduledAnalysisRunAsync` | GET `/ai/schedules/{schedule_id}/runs/{run_id}` | available |  | yes |  | `WaitUntilScheduledAnalysisRunCompleteAsync` |
| `ListUsableDataSourcesAsync` | GET `/data-sources/usable` | available | yes | yes |  |  |
| `ListDataSourcesAsync` | GET `/data-sources` | available | yes | yes |  |  |
| `GetDataSourceAsync` | GET `/data-sources/{data_source_id}` | available |  | yes |  |  |
| `EstimateRediscoveryAsync` | POST `/data-sources/{data_source_id}/rediscover/estimate` | available |  | yes |  |  |
| `StartRediscoveryAsync` | POST `/data-sources/{data_source_id}/rediscover` | available |  |  | yes |  |
| `ListDiscoveryRunsAsync` | GET `/data-sources/{data_source_id}/discoveries` | available | yes | yes |  |  |
| `GetDiscoveryRunAsync` | GET `/data-sources/{data_source_id}/discoveries/{run_id}` | available |  | yes |  | `WaitUntilDiscoveryRunCompleteAsync` |
| `CancelDataSourceRunAsync` | POST `/data-sources/{data_source_id}/runs/{run_id}/cancel` | available |  | yes |  |  |
| `ListChangeReportsAsync` | GET `/data-sources/{data_source_id}/change-reports` | available | yes | yes |  |  |
| `GetChangeReportAsync` | GET `/data-sources/{data_source_id}/change-reports/{report_id}` | available |  | yes |  |  |
| `ListSemanticModelsAsync` | GET `/data-sources/{data_source_id}/models` | available | yes | yes |  |  |
| `GetSemanticModelAsync` | GET `/data-sources/{data_source_id}/models/{model_id}` | available |  | yes |  |  |
| `GetPredictiveSummaryAsync` | GET `/data-sources/{data_source_id}/predictive` | available |  | yes |  |  |
| `ListForecastsAsync` | GET `/data-sources/{data_source_id}/forecasts` | available |  | yes |  |  |
| `GetForecastAsync` | GET `/data-sources/{data_source_id}/forecasts/{metric_key}` | available |  | yes |  |  |
| `EstimatePredictiveRunAsync` | POST `/data-sources/{data_source_id}/predictive-runs/estimate` | available |  | yes |  |  |
| `StartPredictiveRunAsync` | POST `/data-sources/{data_source_id}/predictive-runs` | available |  |  | yes |  |
| `RefreshStaleForecastsAsync` | POST `/data-sources/{data_source_id}/predictive-runs/stale-refresh` | available |  |  | yes |  |
| `ListSegmentsAsync` | GET `/segments` | available | yes | yes |  |  |
| `GetSegmentAsync` | GET `/segments/{segment_id}` | available |  | yes |  |  |
| `GetSegmentInsightsAsync` | GET `/segments/{segment_id}/insights` | available |  | yes |  |  |
| `ListSegmentRunsAsync` | GET `/segments/{segment_id}/runs` | available | yes | yes |  |  |
| `GetSegmentRunAsync` | GET `/segments/{segment_id}/runs/{run_id}` | available |  | yes |  |  |
| `ListSegmentExportsAsync` | GET `/segments/{segment_id}/exports` | available | yes | yes |  |  |
| `ListUploadJobsAsync` | GET `/uploads/jobs` | available | yes | yes |  |  |
| `GetUploadJobAsync` | GET `/uploads/job/{job_id}` | available |  | yes |  |  |
