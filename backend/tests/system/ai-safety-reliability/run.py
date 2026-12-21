"""Execute SRS 2.5 verifications using owned test infrastructure and original evidence."""
import argparse,datetime,hashlib,json,os,subprocess,sys
from pathlib import Path
ROOT=Path(__file__).resolve().parents[4]
def main():
 p=argparse.ArgumentParser();p.add_argument('--output',default='outputs/ai-safety-reliability/current');p.add_argument('--report-only',action='store_true');p.add_argument('--audit-only',action='store_true');a=p.parse_args();out=(ROOT/a.output).resolve();assert out.is_relative_to(ROOT/'outputs');out.mkdir(parents=True,exist_ok=True)
 if not a.report_only and not a.audit_only and (out/'aisr-runtime.trx').exists():p.error('Preserved execution already exists. Use --output outputs/ai-safety-reliability/<new-run> for independent execution; --report-only only regenerates reports.')
 startedUtc=datetime.datetime.now(datetime.timezone.utc).isoformat()
 if not a.report_only:
  from investigate import investigate
  investigate(out)
  # Import the existing ownership/database guards; do not print child credentials.
  sys.path.insert(0,str(ROOT/'backend/tests/system/ai-nfr'))
  from run import safe_run,test_environment
  env=test_environment(out);env.update(SMARTPOOL_AISR_OUTPUT=str(out),SMARTPOOL_SAFETY_REPORT_BROWSER='1',SMARTPOOL_SAFETY_REPORT_ARTIFACTS=str(out/'browser'))
  commands=[]
  if not a.audit_only:
   commands.append(safe_run(['dotnet','build','backend/tests/SmartPool.IntegrationTests/SmartPool.IntegrationTests.csproj','--no-restore','--verbosity','quiet'],out,'build',env,180))
   if commands[-1]['exitCode']==0:
    wanted='AISR=true|FullyQualifiedName~SafetyOperator_ReviewsEscalatedLiveAlert_CreatesOneIncidentAndAnnouncement|FullyQualifiedName~Operator_ReviewsActiveWarning_AcknowledgesIt_AndSeesReceivedStatusAfterReload|FullyQualifiedName~Lifeguard_ConfirmsAndStopsManualRescue_KeepsIncidentPending|FullyQualifiedName~SafetyOperator_SwitchesToCustomer_CannotReceiveOrReadAiAlerts|FullyQualifiedName~Lifeguard_ActivatesRescue_OperatorReceivesNotification_AndIncidentRemainsReadable|FullyQualifiedName~SafetySystem_EngineEscalation_RequiresReviewedHttpAcknowledgement_AndPublishesCommittedIncident'
    commands.append(safe_run(['dotnet','test','backend/tests/SmartPool.IntegrationTests/SmartPool.IntegrationTests.csproj','--no-build','--no-restore','--filter',wanted,'--logger','trx;LogFileName=aisr-runtime.trx','--results-directory',str(out),'--verbosity','normal'],out,'runtime',env,1200))
  if not a.audit_only:(out/'execution-commands.json').write_text(json.dumps({'startedUtc':startedUtc,'completedUtc':datetime.datetime.now(datetime.timezone.utc).isoformat(),'commands':commands},indent=2),encoding='utf-8')
 from aisr_report import generate
 generate(out)
if __name__=='__main__':main()
