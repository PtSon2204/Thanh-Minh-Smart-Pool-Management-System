"""Record the explicit equivalence decisions reviewed during this refactor.

This is source-equivalence evidence, never a manual acceptance signature.
Fingerprints bind the decisions to the actual old/new assertion sets.
"""
import hashlib,json,re
from catalog import HERE,load,save
reasons={
 'CancelFromStaleWarningPopup_RequiresReviewOfEscalatedCritical':'The three HTTP outcomes remain 400/409/200 in independently seeded methods. The response variable is named response rather than an inline call; pending is renamed warning. PENDING/CRITICAL and zero incidents remain checked.',
 'AcknowledgeCriticalLive_PersistsInIncidentHistory_AndCannotCreateDuplicate':'The second ACK is now the Act of its own case; duplicate.StatusCode is 409 and the linked Incident count remains one for each original role.',
 'WarningPopupEscalatedBeforeClick_RequiresReviewInsteadOfCreatingAnIncident':'missing/stale/accepted response variables become response in separate cases. Missing severity is 400, stale severity is 409 with current CRITICAL payload and unchanged pending warning, reviewed severity is 200 with one linked Incident. db becomes a fresh verify context.',
 'SafetyOperatorCanViewAlertDetailsAndUnknownAlertReturnsNotFound':'The GETs are unchanged; independent cases bind their response and assert 404 or 401. The unauthenticated case still creates a real known WARNING before issuing its GET.',
 'SafetyOperatorCanReadIncidentDetailsByIdAndUnknownIncidentReturnsNotFound':'Unknown ID remains GET /api/safety-alerts/incidents/{Guid.NewGuid()} as LIFEGUARD with 404. SALES still requests a seeded incident and receives 403. Rich successful detail/profile/image assertions remain in the happy case.',
 'LifeguardCanActivateRescueAlertAndInvalidOrUnauthorizedRequestsAreRejected':'Independent POST cases retain 401 for no JWT, 403 for SALES and 400 for blank zone. Blank-zone input now carries the otherwise-valid optional description. Real DB zero-side-effect assertions were added; successful saved fields remain unchanged.',
 'CameraSearch_MatchesOnlyNameOrLocationIgnoringCaseAndWhitespace':'Four independent input rows retain both successful name/location searches and both empty searches. expected is 1 or 0 from InlineData; Items.Count and TotalCount are checked, and expected==0 also asserts empty Items.',
 'HttpEndpoints_EnforceRoles_JwtAndQueryValidation':'The same route/role pairs become theory rows. Each row issues one real request and compares its status. The optional UI process check moved to its own opt-in acceptance Fact, never silently counted as an executed branch.',
 'ThresholdsEndpoint_ReadsForOperators_WritesForAdmins_AndHotReloads':'Independent GET cases retain anonymous 401, LIFEGUARD 200 and SALES 403. The full original LIFEGUARD PUT payload remains a 403 case. Administrator version, provider hot reload and GET read-back assertions remain together as one committed-save behavior.',
 'RealBrowser_UsesRealHttpHubAndDatabase_ForPopupLifecycleAcknowledgementAndManualRescue':'The aggregate count two represented two unrelated journeys. The AI journey now checks exactly one linked Incident; the confirmed manual journey checks exactly one manual Pending Incident. Cancel and identity-switch journeys check no incidents. Mixed AI/manual history coexistence remains separately covered by IncidentReport_ReflectsManualAndAcknowledgedAiRows_ButNotCancelledWarning.',
 'SimulatorRetry_IsFast_AndPhysicalCameraKeepsConfiguredDelay':'The 100ms and 2s assertions use expected values 100/2000 in independently executable boundary rows with configured inputs 0/60000. A separate default-options Fact retains the original implicit 250ms default assertion, and physical delay remains seven seconds.',
 'LiveStaging_ReusesRenderedPixels_AndRecoveryPrioritisesLiveCritical':'Invalid rendered JPEG is now rejected by a newly constructed queue using the same files/options and source bytes. recovered was also a newly constructed Queue(); StageAsync validates the rendered bytes before any disk-capacity/state access. The renderer guard, ArgumentException and [1,2,3,4] bytes are unchanged. Recovery pixel/priority assertions remain in their own journey.'}
rows=load(HERE/'reports/assertion-equivalence-review.json');decisions=[]
for row in rows:
    name=row['old_method']
    if name not in reasons:raise SystemExit('Unreviewed assertion group: '+name)
    normalized=lambda a:re.sub(r'\s+','',a)
    proof='\n'.join(normalized(a) for a in row['old_assertions_requiring_equivalence_review'])+'\n→\n'+'\n'.join(sorted(normalized(a) for a in row['new_assertions']))
    decisions.append(dict(old_method=name,decision='Equivalent behavior retained',reason=reasons[name],sha256=hashlib.sha256(proof.encode()).hexdigest()))
save(HERE/'assertion-equivalence-decisions.json',dict(review_kind='Source equivalence review; not manual acceptance sign-off',decisions=decisions))
print(f'Recorded {len(decisions)} reviewed source equivalences.')
