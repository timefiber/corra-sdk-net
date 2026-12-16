# Corra Data Warehouse operations (generated)

Contract `corra-datawarehouse-2026-12-16.yaml`; 18 operations; 18 available, 0 planned.

| Operation | HTTP | Availability | Paginator | Retry-safe | Idempotency-Key | Waiters |
|---|---|---|---|---|---|---|
| `GetCallerIdentityAsync` | GET `/dw/v1/caller-identity` | available |  | yes |  |  |
| `ListDropFoldersAsync` | GET `/dw/v1/drop-folders` | available | yes | yes |  |  |
| `ListUploadsAsync` | GET `/dw/v1/uploads` | available | yes | yes |  |  |
| `CreateUploadAsync` | POST `/dw/v1/uploads` | available |  |  | yes |  |
| `GetUploadAsync` | GET `/dw/v1/uploads/{upload_id}` | available |  | yes |  | `WaitUntilUploadLoadedAsync`, `WaitUntilUploadCompletedAsync` |
| `UploadPartAsync` | PUT `/dw/v1/uploads/{upload_id}/parts/{part_number}` | available |  | yes |  |  |
| `CompleteUploadAsync` | POST `/dw/v1/uploads/{upload_id}/complete` | available |  |  | yes |  |
| `AbortUploadAsync` | POST `/dw/v1/uploads/{upload_id}/abort` | available |  |  | yes |  |
| `ListFilesAsync` | GET `/dw/v1/drop-folders/{folder}/files` | available | yes | yes |  |  |
| `GetFileAsync` | GET `/dw/v1/drop-folders/{folder}/files/{file_name}` | available |  | yes |  |  |
| `ListSourcesAsync` | GET `/dw/v1/sources` | available | yes | yes |  |  |
| `GetSourceAsync` | GET `/dw/v1/sources/{source_id}` | available |  | yes |  |  |
| `ListMartsAsync` | GET `/dw/v1/marts` | available | yes | yes |  |  |
| `ListPipelinesAsync` | GET `/dw/v1/pipelines` | available | yes | yes |  |  |
| `ListPipelineRunsAsync` | GET `/dw/v1/pipelines/{pipeline_id}/runs` | available | yes | yes |  |  |
| `StartPipelineRunAsync` | POST `/dw/v1/pipelines/{pipeline_id}/runs` | available |  |  | yes |  |
| `GetPipelineRunAsync` | GET `/dw/v1/pipelines/{pipeline_id}/runs/{run_id}` | available |  | yes |  | `WaitUntilPipelineRunCompleteAsync` |
| `GetPipelineOperationAsync` | GET `/dw/v1/pipeline-operations/{operation_id}` | available |  | yes |  |  |
