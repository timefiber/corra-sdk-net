# Corra DBaaS operations (generated)

Contract `corra-dbaas-2026-12-16.yaml`; 114 operations; 114 available, 0 planned.

| Operation | HTTP | Availability | Paginator | Retry-safe | Idempotency-Key | Waiters |
|---|---|---|---|---|---|---|
| `GetCallerIdentityAsync` | GET `/v1/caller-identity` | available |  | yes |  |  |
| `GetMyPermissionsAsync` | GET `/v1/me/permissions` | available |  | yes |  |  |
| `GetCapabilitiesAsync` | GET `/v1/capabilities` | available |  | yes |  |  |
| `ListRegionsAsync` | GET `/v1/regions` | available |  | yes |  |  |
| `ListSitesAsync` | GET `/v1/sites` | available |  | yes |  |  |
| `GetSiteAsync` | GET `/v1/sites/{site_id}` | available |  | yes |  |  |
| `ListEnginesAsync` | GET `/v1/catalogue/engines` | available |  | yes |  |  |
| `GetEngineAsync` | GET `/v1/catalogue/engines/{engine}` | available |  | yes |  |  |
| `ListEngineVersionsAsync` | GET `/v1/catalogue/engines/{engine}/versions` | available |  | yes |  |  |
| `ListEngineExtensionsAsync` | GET `/v1/catalogue/engines/{engine}/extensions` | available |  | yes |  |  |
| `ListDeploymentModesAsync` | GET `/v1/catalogue/deployment-modes` | available |  | yes |  |  |
| `ListInstanceTypesAsync` | GET `/v1/catalogue/instance-types` | available |  | yes |  |  |
| `ListStorageProfilesAsync` | GET `/v1/catalogue/storage-profiles` | available |  | yes |  |  |
| `ListRecoveryTiersAsync` | GET `/v1/catalogue/recovery-tiers` | available |  | yes |  |  |
| `GetConnectionPoolDefaultsAsync` | GET `/v1/catalogue/connection-pool-defaults` | available |  | yes |  |  |
| `ListServicePlansAsync` | GET `/v1/service-plans` | available |  | yes |  |  |
| `QuotePriceAsync` | POST `/v1/pricing/quote` | available |  | yes |  |  |
| `ListProjectsAsync` | GET `/v1/projects` | available | yes | yes |  |  |
| `CreateProjectAsync` | POST `/v1/projects` | available |  |  | yes |  |
| `GetProjectAsync` | GET `/v1/projects/{project_id}` | available |  | yes |  |  |
| `UpdateProjectAsync` | PATCH `/v1/projects/{project_id}` | available |  |  | yes |  |
| `DeleteProjectAsync` | DELETE `/v1/projects/{project_id}` | available |  | yes | yes |  |
| `CreateEnvironmentAsync` | POST `/v1/projects/{project_id}/environments` | available |  |  | yes |  |
| `ListEnvironmentsAsync` | GET `/v1/environments` | available | yes | yes |  |  |
| `GetEnvironmentAsync` | GET `/v1/environments/{environment_id}` | available |  | yes |  |  |
| `UpdateEnvironmentAsync` | PATCH `/v1/environments/{environment_id}` | available |  |  | yes |  |
| `DeleteEnvironmentAsync` | DELETE `/v1/environments/{environment_id}` | available |  | yes | yes |  |
| `ListDatabasesAsync` | GET `/v1/databases` | available | yes | yes |  |  |
| `CreateDatabaseAsync` | POST `/v1/databases` | available |  |  | yes |  |
| `PlanDatabaseAsync` | POST `/v1/databases/plan` | available |  | yes |  |  |
| `CheckDatabaseNameAsync` | GET `/v1/databases/name-availability` | available |  | yes |  |  |
| `GetDatabaseAsync` | GET `/v1/databases/{database_id}` | available |  | yes |  | `WaitUntilDatabaseAvailableAsync`, `WaitUntilDatabaseStoppedAsync` |
| `UpdateDatabaseAsync` | PATCH `/v1/databases/{database_id}` | available |  |  | yes |  |
| `ScaleDatabaseAsync` | POST `/v1/databases/{database_id}/scale` | available |  |  | yes |  |
| `RestartDatabaseAsync` | POST `/v1/databases/{database_id}/restart` | available |  |  | yes |  |
| `StopDatabaseAsync` | POST `/v1/databases/{database_id}/stop` | available |  |  | yes |  |
| `StartDatabaseAsync` | POST `/v1/databases/{database_id}/start` | available |  |  | yes |  |
| `UpgradeDatabaseAsync` | POST `/v1/databases/{database_id}/upgrade` | available |  |  | yes |  |
| `SwitchoverDatabaseAsync` | POST `/v1/databases/{database_id}/switchover` | available |  |  | yes |  |
| `RotateDatabaseCredentialsAsync` | POST `/v1/databases/{database_id}/rotate-credentials` | available |  |  | yes |  |
| `GetDatabaseActionImpactAsync` | GET `/v1/databases/{database_id}/impact` | available |  | yes |  |  |
| `GetDatabaseTopologyAsync` | GET `/v1/databases/{database_id}/topology` | available |  | yes |  |  |
| `GetDatabaseReplicationAsync` | GET `/v1/databases/{database_id}/replication` | available |  | yes |  |  |
| `GetDatabaseConfigurationAsync` | GET `/v1/databases/{database_id}/configuration` | available |  | yes |  |  |
| `UpdateDatabaseConfigurationAsync` | PATCH `/v1/databases/{database_id}/configuration` | available |  |  | yes |  |
| `GetDatabaseMaintenanceAsync` | GET `/v1/databases/{database_id}/maintenance` | available |  | yes |  |  |
| `UpdateDatabaseMaintenanceAsync` | PATCH `/v1/databases/{database_id}/maintenance` | available |  |  | yes |  |
| `ListMaintenanceEventsAsync` | GET `/v1/maintenance/events` | available | yes | yes |  |  |
| `DeferMaintenanceAsync` | POST `/v1/maintenance/{maintenance_event_id}/defer` | available |  |  | yes |  |
| `GetDatabaseConnectionInfoAsync` | GET `/v1/databases/{database_id}/connection` | available |  | yes |  |  |
| `ListDatabaseEndpointsAsync` | GET `/v1/databases/{database_id}/endpoints` | available |  | yes |  |  |
| `GetDatabaseCaCertificateAsync` | GET `/v1/databases/{database_id}/ca-certificate` | available |  | yes |  |  |
| `TestDatabaseConnectivityAsync` | POST `/v1/databases/{database_id}/connectivity-tests` | available |  |  | yes |  |
| `ListDatabaseUsersAsync` | GET `/v1/databases/{database_id}/users` | available | yes | yes |  |  |
| `CreateDatabaseUserAsync` | POST `/v1/databases/{database_id}/users` | available |  |  | yes |  |
| `GetDatabaseUserAsync` | GET `/v1/databases/{database_id}/users/{username}` | available |  | yes |  |  |
| `UpdateDatabaseUserAsync` | PATCH `/v1/databases/{database_id}/users/{username}` | available |  |  | yes |  |
| `DeleteDatabaseUserAsync` | DELETE `/v1/databases/{database_id}/users/{username}` | available |  | yes | yes |  |
| `RotateDatabaseUserCredentialsAsync` | POST `/v1/databases/{database_id}/users/{username}/rotate-credentials` | available |  |  | yes |  |
| `DeliverDatabaseUserCredentialAsync` | POST `/v1/databases/{database_id}/users/{username}/credential-delivery` | available |  |  | yes |  |
| `ListOrganisationDatabaseUsersAsync` | GET `/v1/database-users` | available | yes | yes |  |  |
| `ListReplicasAsync` | GET `/v1/databases/{database_id}/replicas` | available |  | yes |  |  |
| `CreateReplicaAsync` | POST `/v1/databases/{database_id}/replicas` | available |  |  | yes |  |
| `GetReplicaAsync` | GET `/v1/databases/{database_id}/replicas/{replica_id}` | available |  | yes |  | `WaitUntilReplicaAvailableAsync` |
| `DeleteReplicaAsync` | DELETE `/v1/databases/{database_id}/replicas/{replica_id}` | available |  | yes | yes |  |
| `PromoteReplicaAsync` | POST `/v1/databases/{database_id}/replicas/{replica_id}/promote` | available |  |  | yes |  |
| `ListOperationsAsync` | GET `/v1/operations` | available | yes | yes |  |  |
| `GetOperationAsync` | GET `/v1/operations/{operation_id}` | available |  | yes |  | `WaitUntilOperationCompletedAsync` |
| `ListOperationEventsAsync` | GET `/v1/operations/{operation_id}/events` | available | yes | yes |  |  |
| `RetryOperationAsync` | POST `/v1/operations/{operation_id}/retry` | available |  |  | yes |  |
| `CancelOperationAsync` | POST `/v1/operations/{operation_id}/cancel` | available |  |  | yes |  |
| `GetBackupOperationAsync` | GET `/v1/backup-operations/{operation_id}` | available |  | yes |  |  |
| `ListBackupsAsync` | GET `/v1/databases/{database_id}/backups` | available | yes | yes |  |  |
| `CreateBackupAsync` | POST `/v1/databases/{database_id}/backups` | available |  |  | yes |  |
| `GetBackupAsync` | GET `/v1/databases/{database_id}/backups/{backup_id}` | available |  | yes |  | `WaitUntilBackupCompletedAsync` |
| `VerifyBackupAsync` | POST `/v1/databases/{database_id}/backups/{backup_id}/verify` | available |  |  | yes |  |
| `GetRecoveryPointsAsync` | GET `/v1/databases/{database_id}/recovery-points` | available |  | yes |  |  |
| `PlanRestoreAsync` | POST `/v1/databases/{database_id}/restore-plans` | available |  | yes |  |  |
| `RestoreDatabaseAsync` | POST `/v1/databases/{database_id}/restore` | available |  |  | yes |  |
| `CloneDatabaseAsync` | POST `/v1/databases/{database_id}/clone` | available |  |  | yes |  |
| `ExportDatabaseDumpAsync` | POST `/v1/databases/{database_id}/exports` | available |  |  | yes |  |
| `ListBackupPoliciesAsync` | GET `/v1/backup-policies` | available | yes | yes |  |  |
| `CreateBackupPolicyAsync` | POST `/v1/backup-policies` | available |  |  | yes |  |
| `PlanBackupPolicyChangeAsync` | POST `/v1/backup-policies/plan` | available |  | yes |  |  |
| `GetBackupPolicyAsync` | GET `/v1/backup-policies/{backup_policy_id}` | available |  | yes |  |  |
| `UpdateBackupPolicyAsync` | PATCH `/v1/backup-policies/{backup_policy_id}` | available |  |  | yes |  |
| `DeleteBackupPolicyAsync` | DELETE `/v1/backup-policies/{backup_policy_id}` | available |  | yes | yes |  |
| `GetDatabaseMetricsAsync` | GET `/v1/databases/{database_id}/metrics` | available |  | yes |  |  |
| `GetDatabaseMetricSummaryAsync` | GET `/v1/databases/{database_id}/metrics/summary` | available |  | yes |  |  |
| `GetMetricCatalogueAsync` | GET `/v1/metrics/catalogue` | available |  | yes |  |  |
| `GetFleetMetricsAsync` | GET `/v1/metrics/fleet` | available |  | yes |  |  |
| `GetDatabaseStorageForecastAsync` | GET `/v1/databases/{database_id}/forecasts/storage` | available |  | yes |  |  |
| `ListDatabaseLogsAsync` | GET `/v1/databases/{database_id}/logs` | available | yes | yes |  |  |
| `ListAlertsAsync` | GET `/v1/alerts` | available | yes | yes |  |  |
| `GetAlertAsync` | GET `/v1/alerts/{alert_id}` | available |  | yes |  |  |
| `AcknowledgeAlertAsync` | POST `/v1/alerts/{alert_id}/acknowledge` | available |  |  | yes |  |
| `GetDatabaseNetworkAsync` | GET `/v1/databases/{database_id}/network` | available |  | yes |  |  |
| `UpdateDatabaseNetworkAsync` | PATCH `/v1/databases/{database_id}/network` | available |  |  | yes |  |
| `ListIpAccessRulesAsync` | GET `/v1/ip-access-rules` | available | yes | yes |  |  |
| `CreateIpAccessRuleAsync` | POST `/v1/ip-access-rules` | available |  |  | yes |  |
| `DeleteIpAccessRuleAsync` | DELETE `/v1/ip-access-rules/{ip_access_rule_id}` | available |  | yes | yes |  |
| `ListEndpointsAsync` | GET `/v1/endpoints` | available | yes | yes |  |  |
| `GetEndpointAsync` | GET `/v1/endpoints/{endpoint_id}` | available |  | yes |  |  |
| `UpdateEndpointAsync` | PATCH `/v1/endpoints/{endpoint_id}` | available |  |  | yes |  |
| `ListConnectionPoolsAsync` | GET `/v1/connection-pools` | available | yes | yes |  |  |
| `UpdateConnectionPoolAsync` | PATCH `/v1/connection-pools/{connection_pool_id}` | available |  |  | yes |  |
| `ListPrivateNetworksAsync` | GET `/v1/private-networks` | available | yes | yes |  |  |
| `GetPrivateNetworkAsync` | GET `/v1/private-networks/{private_network_id}` | available |  | yes |  |  |
| `ListApprovalsAsync` | GET `/v1/approvals` | available | yes | yes |  |  |
| `GetApprovalAsync` | GET `/v1/approvals/{approval_id}` | available |  | yes |  | `WaitUntilApprovalDecidedAsync`, `WaitUntilApprovalExecutedAsync` |
| `CancelApprovalAsync` | POST `/v1/approvals/{approval_id}/cancel` | available |  |  | yes |  |
| `ListCloudAccountsAsync` | GET `/v1/cloud-accounts` | available | yes | yes |  |  |
| `GetCloudAccountAsync` | GET `/v1/cloud-accounts/{cloud_account_id}` | available |  | yes |  |  |
| `GetCloudAccountCapacityAsync` | GET `/v1/cloud-accounts/{cloud_account_id}/capacity` | available |  | yes |  |  |
