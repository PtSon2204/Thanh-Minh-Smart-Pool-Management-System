# Safety Monitoring Acceptance Test Report

Current audit evidence is separate from historical runs. Human acceptance sign-off remains empty.

| ID | Use case | Scenario | Current result | Evidence |
|---|---|---|---|---|
| RT-AT-002-01-01 | SC-64 | SafetyOperator_ReviewsEscalatedLiveAlert_CreatesOneIncidentAndAnnouncement | Passed | artifacts/safety-audit-2026-12-11/round-1/20261211T034852006909Z/acceptance-SmartPool.IntegrationTests.trx |
| RT-AT-002-01-02 | SC-66 | Lifeguard_CancelsManualRescueConfirmation_SendsNoActivation | Passed | artifacts/safety-audit-2026-12-11/round-1/20261211T034852006909Z/acceptance-SmartPool.IntegrationTests.trx |
| RT-AT-002-01-03 | SC-66 | Lifeguard_ConfirmsAndStopsManualRescue_KeepsIncidentPending | Passed | artifacts/safety-audit-2026-12-11/round-1/20261211T034852006909Z/acceptance-SmartPool.IntegrationTests.trx |
| RT-AT-001-01-01 | SC-64 | LiveRisk_OperatorAndNonOperatorSessions_ReceiveOnlyAuthorizedPopups | Passed | artifacts/safety-audit-2026-12-11/round-1/20261211T034852006909Z/acceptance-SmartPool.IntegrationTests.trx |
| RT-AT-001-01-10 | SC-66 | ManualRescue_NetworkUnavailable_ShowsUnsavedAlarmAndAllowsStop | Passed | artifacts/safety-audit-2026-12-11/round-1/20261211T034852006909Z/acceptance-SmartPool.IntegrationTests.trx |
| SC65-AT-001 | SC-65 | Operator_ReviewsActiveWarning_AcknowledgesIt_AndSeesReceivedStatusAfterReload | Passed | artifacts/safety-audit-2026-12-11/round-2/20261211T173500622920Z/acceptance-SmartPool.IntegrationTests.trx |
| SC67-AT-001 | SC-67 | Operator_FindsHistoricalIncident_ByLocationAndSource_AndInspectsDetails | Passed | artifacts/safety-audit-2026-12-11/round-3/20261211T173146622904Z/acceptance-SmartPool.IntegrationTests.trx |
| SC68-AT-001 | SC-68 | Administrator_SavesThresholds_SeesValidationError_AndReloadsApprovedSettings | Passed | artifacts/safety-audit-2026-12-11/round-3/20261211T173158649704Z/acceptance-SmartPool.IntegrationTests.trx |
| SC68-AT-002 | SC-68 | Administrator_ChangesConfidence_AndObservesMonitoringUseTheSavedThreshold | Passed | artifacts/safety-audit-2026-12-11/round-3/20261211T211413299363Z/acceptance-SmartPool.IntegrationTests.trx |
