import fs from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { createHash } from 'node:crypto';
import { createRequire } from 'node:module';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '../../..');
// Resolve only the bundled artifact runtime through its existing junction.
const artifactRequire = createRequire(path.join(root, 'backend/tests/support/safety-testing/artifact-runtime.cjs'));
const { Workbook, SpreadsheetFile } = await import(pathToFileURL(artifactRequire.resolve('@oai/artifact-tool')).href);
const data = JSON.parse(await fs.readFile(path.join(root, 'backend/tests/Safety.TestCatalog/audit/report-data.json'), 'utf8'));
const gaps = JSON.parse(await fs.readFile(path.join(root, 'backend/tests/Safety.TestCatalog/audit/requirement-gaps.json'), 'utf8'));
const defects = JSON.parse(await fs.readFile(path.join(root, 'backend/tests/Safety.TestCatalog/audit/production-defects.json'), 'utf8'));
const procedures = JSON.parse(await fs.readFile(path.join(root, 'backend/tests/Safety.TestCatalog/acceptance-procedures.json'), 'utf8'));
const requirements = JSON.parse(await fs.readFile(path.join(root, 'backend/tests/Safety.TestCatalog/audit/requirements-coverage-matrix.json'), 'utf8'));
const specifications = JSON.parse(await fs.readFile(path.join(root, 'backend/tests/Safety.TestCatalog/audit/readable-case-specifications.json'), 'utf8'));
const output = path.join(root, 'outputs/safety-audit-2026-12-11');
const previews = path.join(root, 'artifacts/safety-audit-2026-12-11/workbook-previews');
await fs.mkdir(output, { recursive: true });
await fs.mkdir(previews, { recursive: true });
const olive = '#71803B', cyan = '#DDF3F4', ink = '#243028';
const font = { name: 'Arial', size: 10, color: ink };
const col = n => { let s = ''; while (n) { n--; s = String.fromCharCode(65+n%26)+s; n = Math.floor(n/26); } return s; };
const concise = (value, limit = 1000) => {
  const text = String(value ?? '').replace(/\r/g, '');
  return text.length > limit ? text.slice(0, limit)+'\n[Continued in Test Data lookup / raw evidence]' : text;
};
const human = s => s.replace(/_/g, ' ').replace(/([a-z])([A-Z])/g, '$1 $2');
const stringify = value => typeof value === 'string' ? value : JSON.stringify(value);
const safe = value => typeof value === 'string' && value.startsWith('=') ? "'"+value : value;
const validations = [];
function mainText(value,width){
  const lines=String(value??'').split('\n'),kept=[];let used=0;
  for(const line of lines){const cost=Math.max(1,Math.ceil(line.length/(width*.95)));
    if(used+cost>24){kept.push('[Full readable specification continues in Test Data lookup]');break;}
    kept.push(line);used+=cost;
  }
  return kept.join('\n');
}

function style(sheet, rows, columns, widths, header = 1) {
  sheet.showGridLines = false;
  const grid = sheet.getRangeByIndexes(0, 0, rows, columns);
  grid.format.font = font; grid.format.wrapText = true; grid.format.verticalAlignment = 'top';
  grid.format.rowHeight = 62;
  grid.format.borders = { preset: 'all', style: 'thin', color: '#D7DFD9' };
  for (let c = 0; c < columns; c++) sheet.getRangeByIndexes(0, c, rows, 1).format.columnWidth = widths[c] || 35;
  sheet.getRangeByIndexes(header-1, 0, 1, columns).format = {
    fill: olive, font: { ...font, bold: true, color: '#FFFFFF' }, rowHeight: 38,
    horizontalAlignment: 'center', verticalAlignment: 'center', wrapText: true,
  };
  if (rows > header+7) sheet.freezePanes.freezeRows(header);
}

function gridSheet(workbook, name, headers, rows, widths) {
  const sheet = workbook.worksheets.add(name);
  const values = [headers, ...(rows.length ? rows : [headers.map((_, i) => i ? '' : 'No applicable records')])];
  sheet.getRangeByIndexes(0, 0, values.length, headers.length).values = values.map(row => row.map(safe));
  style(sheet, values.length, headers.length, widths);
  for (let i = 1; i < values.length; i++) {
    const lines = Math.max(...values[i].map((value, c) => String(value ?? '').split('\n').reduce((sum, line) => sum+Math.max(1, Math.ceil(line.length/((widths[c] || 35)*.95))), 0)));
    sheet.getRangeByIndexes(i, 0, 1, headers.length).format.rowHeight = Math.min(409, Math.max(26, lines*13+10));
  }
  return sheet;
}

for (const level of ['Unit', 'Integration', 'System', 'Acceptance']) {
  const cases = data.cases.filter(c => c.level === level).sort((a, b) => a.primary_use_case.localeCompare(b.primary_use_case) || specifications[a.id].subgroup.localeCompare(specifications[b.id].subgroup) || a.id.localeCompare(b.id));
  const wb = Workbook.create();
  const main = wb.worksheets.add('Test Cases');
  main.getRange('A2:F2').merge(); main.getRange('A3:F3').merge();
  const headers = ['Test Case ID', 'Test Case Description', 'Test Data', 'Test Case Procedure', 'Expected Results', 'Pre-conditions',
    'Round 1', 'Execution metadata R1', 'Round 2', 'Execution metadata R2', 'Round 3', 'Execution metadata R3', 'Current result', 'Defect ID', 'Notes'];
  if (level === 'Acceptance') headers.push('Actor', 'Business Scenario', 'Expected Business Outcome', 'Acceptance Criteria', 'Evidence', 'Signed Off By');
  main.getRange('A2').values = [[`SmartPool — Safety Monitoring ${level} Tests`]];
  const generated = new Intl.DateTimeFormat('en-GB', { dateStyle: 'medium', timeStyle: 'short', timeZone: 'Asia/Ho_Chi_Minh' }).format(new Date(data.summary.generated_utc));
  main.getRange('A3').values = [[`Audit started 11 December 2026; generated ${generated} (Vietnam time). Proposed SC identifiers; human sign-off is not supplied.`]];
  main.getRange('A4:F4').values = [['Automated cases', 'Passed', 'Failed', 'Skipped', 'Not Executed', 'Current evidence only']];
  main.getRange('A7:F7').values = [['Round', 'Passed', 'Failed', 'Skipped', 'Not Executed', 'All real attempts are retained on Evidence']];
  main.getRangeByIndexes(8, 0, 1, headers.length).values = [headers];
  const rows = [], sections = [], caseRows = [];
  let previous = '', previousGroup = '';
  for (const c of cases) {
    if (previous !== c.primary_use_case) {
      const index = 10+rows.length;
      rows.push([`${c.primary_use_case} — ${data.use_cases[c.primary_use_case]}`, ...Array(headers.length-1).fill('')]);
      sections.push(index); previous = c.primary_use_case;
      previousGroup = '';
    }
    const spec = specifications[c.id];
    if (previousGroup !== spec.subgroup && cases.length > 30) {
      const index=10+rows.length;
      rows.push([`Functional group: ${spec.subgroup}`, ...Array(headers.length-1).fill('')]);
      sections.push(index); previousGroup=spec.subgroup;
    }
    const parameters = Object.entries(c.source.parameters).filter(([key]) => !['testCaseId','utcId'].includes(key));
    const declarations = c.source.declarations.filter(d => !/expected|result|response|handler|service|query/i.test(d.name));
    const inputs = [...parameters.map(([key, value]) => `${key} = ${stringify(value)}`), ...declarations.slice(0, 7).map(d => `${d.name} = ${d.value ?? d.expression ?? ''}`)].join('\n');
    const business = c.acceptance;
    const scenario = c.source.declarations.find(d => d.name === 'browser scenario')?.value;
    const operations = c.source.browser_steps?.length ? c.source.browser_steps.map(s => `${s.guards?.length ? 'Conditional ('+s.guards.join('; ')+'): ' : ''}${s.code}`)
      : c.source.requests.length ? c.source.requests : c.source.operations || [];
    const steps = scenario && procedures[scenario] ? procedures[scenario] : operations.length
      ? operations.slice(0,7).map((operation, i) => `${i+1}. ${operation.replace(/\s+/g,' ')}`)
      : [`Execute the source fixture for ${c.method}; the complete helper and conditional assertions are listed in Test Data lookup.`];
    const expected = business ? business.outcome : c.source.expected.length
      ? c.source.expected.join('\n') : c.source.browser_assertions.map(a => `${a.guards?.length ? 'Conditional ('+a.guards.join('; ')+'): ' : ''}${a.code}`).join('\n');
    const row = [c.id, spec.description, mainText(spec.test_data,55), mainText(spec.procedure.map((step,i)=>`${i+1}. ${step}`).join('\n'),58),
      mainText(spec.expected,66), spec.preconditions];
    for (const r of ['1', '2', '3']) {
      const attempts = c.execution_rounds[r];
      const last = attempts.at(-1);
      row.push(last?.status || 'Not Executed', last ? `${last.timestamp}\n${last.file}\nAttempts in round: ${attempts.length}` : '');
    }
    const defect = (c.known_defects || []).join(', ');
    const notes = [c.legacy_ids?.length && c.id.split('-').includes('UT') && level !== 'Unit' ? 'Legacy ID retained after level reclassification.' : '',
      c.classification_reason, 'Full input, assertion and fixture evidence: Test Data lookup; source hashes and run configurations: Evidence.',
      c.source.browser_assertions.length ? 'AI boundary is controlled; browser speech/audio are test doubles. No claim of real-model video-to-alert coverage.' : '',
      level === 'System' && c.capabilities.includes('simulator') ? 'Native pipeline measurements are observations, not approved performance SLOs. Conditional alert branches are reported separately.' : '',
    ].filter(Boolean).join('\n');
    row.push(c.latest, defect, concise(notes));
    if (level === 'Acceptance') row.push(business?.actor || '', business?.objective || '', business?.outcome || '', business?.criteria || '', c.attempts.at(-1)?.file || 'Not Executed', '');
    rows.push(row.map(safe)); caseRows.push(9+rows.length);
  }
  const last = 9+rows.length;
  if (rows.length) main.getRangeByIndexes(9, 0, rows.length, headers.length).values = rows;
  const widths = [22, 46, 55, 58, 66, 43, 16, 45, 16, 45, 16, 45, 18, 24, 60, 24, 45, 60, 60, 45, 25];
  style(main, Math.max(last, 12), headers.length, widths, 9);
  main.getRange('A2').format.font = { ...font, size: 14, bold: true };
  main.getRange('A2:F2').format.rowHeight = 28;
  main.getRange('A3:F3').format.rowHeight = 32;
  main.getRange('A4:F4').format = { fill: olive, font: { ...font, bold: true, color: '#FFFFFF' }, rowHeight: 28 };
  main.getRange('A7:F7').format = { fill: olive, font: { ...font, bold: true, color: '#FFFFFF' }, rowHeight: 28 };
  // Sections have no current-result value: COUNTIF excludes them by construction.
  main.getRange('A5').formulas = [[`=COUNTIF(M10:M${last},"Passed")+COUNTIF(M10:M${last},"Failed")+COUNTIF(M10:M${last},"Skipped")+COUNTIF(M10:M${last},"Not Executed")`]];
  for (let i = 0; i < 4; i++) main.getRange(`${col(i+2)}5`).formulas = [[`=COUNTIF(M10:M${last},"${['Passed','Failed','Skipped','Not Executed'][i]}")`]];
  main.getRange('A8:E8').values = [['Round 1', ...['Passed','Failed','Skipped','Not Executed'].map(s => cases.filter(c => (c.execution_rounds['1'].at(-1)?.status || 'Not Executed') === s).length)]];
  main.getRange('G2:L2').values=[['Recorded round','Passed','Failed','Skipped','Not Executed','Evidence convention']];
  main.getRange('G2:L2').format={fill:olive,font:{...font,bold:true,color:'#FFFFFF'},rowHeight:28,wrapText:true};
  for(const [i,letter] of ['G','I','K'].entries()){
    const row=i+3;
    main.getRange(`G${row}`).values=[[`Round ${i+1}`]];
    for(const [j,status] of ['Passed','Failed','Skipped','Not Executed'].entries())
      main.getRange(`${col(j+8)}${row}`).formulas=[[`=COUNTIF(${letter}10:${letter}${last},"${status}")`]];
    main.getRange(`L${row}`).values=[['Latest actual attempt within this round; earlier attempts remain in Evidence.']];
  }
  main.getRange('A6:E6').values = [['Real rounds recorded', 'Round 1 / 2 / 3 use actual attempts only', '', '', '']];
  for (const row of sections) {
    const band = main.getRange(`A${row}:${col(headers.length)}${row}`);
    band.format = { fill: cyan, font: { ...font, bold: true }, rowHeight: 26 };
    main.getRange(`A${row}:F${row}`).merge();
    main.getRange(`A${row}`).values = [[rows[row-10][0]]];
  }
  for (const row of caseRows) {
    const values = rows[row-10];
    const lines = Math.max(...values.map((value, c) => String(value ?? '').split('\n').reduce((sum, line) => sum+Math.max(1, Math.ceil(line.length/(widths[c]*.95))), 0)));
    main.getRange(`A${row}:${col(headers.length)}${row}`).format.rowHeight = Math.min(409, Math.max(76, lines*13+12));
  }
  main.freezePanes.freezeRows(9); main.freezePanes.freezeColumns(1);
  for (const letter of ['G','I','K','M']) {
    const range = main.getRange(`${letter}10:${letter}${last}`);
    for (const [status, fill] of [['Passed','#EAF3E4'],['Failed','#FCE2DF'],['Skipped','#FFF2D5'],['Not Executed','#F1F1F1']])
      range.conditionalFormats.add('cellIs', { operator: 'equal', formula: `"${status}"`, format: { fill } });
  }
  const setupRows = [
    ['Scope', `${level}: Safety Monitoring only; proposed scenario IDs SC-64…SC-68.`],
    ['Classification', 'The test object and objective determine the level. Native dependencies do not imply System; real disk/worker interaction is Integration. Legacy ID tokens remain stable.'],
    ['Isolated database', 'localhost:55439; database smartpool_test; the fixture creates and drops smartpool_test_<32 hex>. Never supply operational connection strings.'],
    ['Run this level', `powershell -NoProfile -ExecutionPolicy Bypass -File backend/tests/run-safety-tests.ps1 -Level ${level} -Round 1`],
    ['Run one case', `powershell -NoProfile -ExecutionPolicy Bypass -File backend/tests/run-safety-tests.ps1 -CaseId ${cases[0]?.id || '<ID>'} -Round 1`],
    ['Discovery', 'powershell -NoProfile -ExecutionPolicy Bypass -File backend/tests/run-safety-tests.ps1 -Level All -ListTests'],
    ['Retry', 'Use -RetryFromTrx <failed.trx> -Level <level> -Round 2. The runner selects exactly the actual failed IDs.'],
    ['Native setup', 'Capability metadata prepares FFmpeg, FFprobe, Python and a free loopback WebRTC range before any level that needs them, including Integration.'],
    ['Evidence convention', 'Current result is the latest actual attempt; all failed, skipped and successful attempts remain in Evidence. Absent rounds are Not Executed. Historical results do not become current passes.'],
    ['ISTQB source', 'ISTQB CTFL v4.0.1, section 2.2.1. Integration here groups component integration and system integration into the requested four-report structure. https://www.istqb.org/wp-content/uploads/2024/11/ISTQB_CTFL_Syllabus_v4.0.1.pdf'],
    ...gaps.map(g => [g.id, `${g.issue}\n${g.consequence}`]),
    ...defects.map(d => [d.id, `${d.status}. ${d.expected} Original reproduction: ${d.actual} Production fix applied: ${d.production_fix_applied}. ${d.fix || ''}`]),
  ];
  gridSheet(wb, 'Setup and Run', ['Topic', 'Instructions / limitations'], setupRows, [30, 115]);
  const mapping=[];
  for(const c of cases){
    const lines=c.source.code.split('\n'),parts=[];let pending=[];
    for(const line of lines){
      if(pending.length && (pending.length>=12 || pending.join('\n').length+line.length>1200)){parts.push(pending.join('\n'));pending=[];}
      pending.push(line);
    }
    if(pending.length)parts.push(pending.join('\n'));
    for(const [i,snippet] of parts.entries())mapping.push([c.id,(c.legacy_ids||[]).join(', '),c.level,`${c.file}:${c.source.line}`,c.method,
      `Part ${i+1}/${parts.length}\n${snippet}`,c.framework,
      `powershell -NoProfile -ExecutionPolicy Bypass -File backend/tests/run-safety-tests.ps1 -CaseId ${c.id} -Round 3`,
      specifications[c.id].source_url,
      `${c.primary_use_case}; ${(c.requirement_refs||[]).join(', ')}`,c.secondary_use_cases.join(', '),c.classification_reason]);
  }
  gridSheet(wb, 'Code and Mapping', ['ID', 'Legacy ID', 'Current level', 'Source', 'Method', 'Exact code snippet', 'Framework', 'Single-case run command', 'Source URL / working-tree caveat', 'Primary scenario and criterion references', 'Secondary scenarios', 'Classification rationale'],mapping,
    [24,24,18,80,75,130,18,95,110,65,28,90]);
  const lookup = [], fixtures = new Map();
  const appendLookup = (id, kind, name, value) => {
    const text = stringify(value ?? '');
    const parts = []; let pending = '', lines = 0;
    for (const line of text.match(/[^\n]*\n|[^\n]+$/g) || ['']) {
      for (const piece of line.match(/[\s\S]{1,400}/g) || ['']) {
        const used = Math.max(1, Math.ceil(piece.replace(/\n$/, '').length/110));
        if (pending && (lines+used > 4 || pending.length+piece.length > 500)) { parts.push(pending); pending = ''; lines = 0; }
        pending += piece; lines += used;
      }
    }
    if (pending || !parts.length) parts.push(pending);
    for (const [i, part] of parts.entries()) lookup.push([id, kind, name+(parts.length > 1 ? ` (${i+1}/${parts.length})` : ''), part]);
  };
  for (const c of cases) {
    for(const field of ['description','test_data','preconditions','procedure','expected']) appendLookup(c.id,'Readable case specification',field,
      Array.isArray(specifications[c.id][field]) ? specifications[c.id][field].map((s,i)=>`${i+1}. ${s}`).join('\n') : specifications[c.id][field]);
    for (const [key, value] of Object.entries(c.source.parameters)) appendLookup(c.id,'Parameter',key,value);
    for (const item of c.source.declarations) appendLookup(c.id,'Input / fixture',item.name,item.value ?? item.expression ?? '');
    for (const assertion of c.source.assertions) appendLookup(c.id,'Asserted outcome','Executable assertion',assertion);
    for (const operation of c.source.operations || []) appendLookup(c.id,'Procedure operation','Exact invocation',operation);
    for (const step of c.source.browser_steps || []) appendLookup(c.id,'Browser procedure',step.guards?.join('; ') || 'Selected scenario',step.code);
    for (const assertion of c.source.helper_assertions || []) appendLookup(c.id,'Conditional helper assertion',assertion.context,assertion.code);
    for (const assertion of c.source.browser_assertions) appendLookup(c.id,'Browser assertion',assertion.guards?.join('; ') || 'Selected scenario',assertion.code);
    const audit = data.audit.find(a => a.existing_id === c.id);
    const sourceFixtures = [...c.source.helpers, ...(audit?.real_dependencies_and_doubles?.fixture_source || [])];
    for (const source of new Set(sourceFixtures)) {
      const id = 'FIXTURE-'+createHash('sha256').update(source).digest('hex').slice(0,12);
      fixtures.set(id, source);
      appendLookup(c.id, 'Shared fixture reference', id, 'Exact fixture source appears below under '+id);
    }
    if (!c.source.assertions.length && !c.source.browser_assertions.length) appendLookup(c.id,'Procedure / helper','Source',c.source.code);
  }
  for (const [id, source] of fixtures) appendLookup(id,'Shared fixture source','Exact source',source);
  gridSheet(wb, 'Test Data lookup', ['ID', 'Kind', 'Name / condition', 'Exact source value or assertion'], lookup, [24,25,40,130]);
  gridSheet(wb, 'Use-case index', ['Scenario', 'Business objective', 'Identity status', 'Cases in this workbook', 'System coverage', 'Acceptance coverage'],
    data.traceability.map(t => [t.id,t.name,t.identity_status,cases.filter(c=>c.primary_use_case===t.id).length,t.by_level.System.join(', ') || 'Gap — see requirement gaps',t.by_level.Acceptance.join(', ') || 'Gap — see requirement gaps']),
    [22,50,70,22,85,85]);
  const auditRows = data.audit.filter(a => cases.some(c => c.id === a.existing_id));
  const auditValues = auditRows.map(a => [a.existing_id,a.existing_level,`${a.source_file}\n${a.method}\nTheory row: ${a.row}`,
      concise(stringify(a.actual_object),600),concise(stringify(a.actual_inputs),600),
      concise(typeof a.real_dependencies_and_doubles === 'object' ? stringify(a.real_dependencies_and_doubles.capabilities)+'; exact fixtures in Test Data lookup' : a.real_dependencies_and_doubles,500),
      concise(stringify(a.actual_assertions),700),a.primary_use_case+'; secondary: '+a.secondary_use_cases.join(', '),a.proposed_level,a.decision,a.reason,
      stringify(a.missing_assertions_or_coverage),a.replacement_ids.join(', ')]);
  for (const r of requirements) auditValues.push([r.id,'Requirement criterion',r.source,r.description,
    r.automated_cases.filter(c=>c.level===level).map(c=>c.id).join(', ') || 'No direct case at this level',
    'See linked executable source and declared boundaries',r.coverage_status,r.use_case,'',r.gap ? 'GAP / PARTIAL' : 'MAPPED',
    r.gap || 'Executable evidence exists; human acceptance remains pending.',r.gap,r.automated_cases.map(c=>`${c.id} (${c.level})`).join(', ')]);
  gridSheet(wb, 'Audit and Traceability', ['Original ID / criterion', 'Existing level', 'Source and method / row', 'Actual test object / requirement', 'Actual input data / supporting IDs', 'Real dependencies and doubles', 'Actual assertions / coverage', 'Business traceability', 'Proposed level', 'Decision', 'Reason', 'Missing assertions / coverage', 'Replacement IDs / all linked cases'], auditValues,
    [24,20,90,80,85,70,100,35,20,18,100,70,40]);
  const evidenceRows = [];
  for (const c of cases) for (const attempt of c.attempts)
    evidenceRows.push([c.id,'Current audit',attempt.round,attempt.status,attempt.timestamp,attempt.file,attempt.manifest,concise(String(attempt.reason).replace(/\s+/g,' '),450)]);
  for (const c of cases) for (const attempt of c.historical_attempts || [])
    evidenceRows.push([c.id,'Historical — not current','',attempt.status,attempt.timestamp,attempt.file,'Original source / classification',concise(String(attempt.reason).replace(/\s+/g,' '),450)]);
  for (const c of cases) if (!c.attempts.length) evidenceRows.push([c.id,'Current audit','', 'Not Executed','','','','No current execution evidence.']);
  evidenceRows.push(['','Historical baseline','','Reference only','','artifacts/safety-audit-2026-12-11/baseline-identity.json','','Original source hashes, commit and prior reports are preserved. Historical outcomes are not promoted to current results.']);
  gridSheet(wb, 'Evidence', ['ID', 'Evidence scope', 'Round', 'Result', 'Timestamp UTC', 'Evidence path', 'Run manifest', 'Failure / skip / notes'], evidenceRows, [24,24,12,20,34,110,110,130]);
  wb.recalculate();
  const total = main.getRange('A5').values[0][0];
  if (total !== cases.length) throw new Error(`${level}: count includes a section or excludes a case: ${total} != ${cases.length}`);
  const sheetNames = ['Test Cases','Setup and Run','Code and Mapping','Test Data lookup','Use-case index','Audit and Traceability','Evidence'];
  for (const name of sheetNames) {
    const sheet = wb.worksheets.getItem(name);
    const range = sheet.name === 'Test Cases' ? 'A1:F12' : sheet.name === 'Test Data lookup' ? 'A1:D5' : 'A1:D5';
    const preview = await wb.render({ sheetName: sheet.name, range, scale: 1, format: 'png' });
    await fs.writeFile(path.join(previews, `${level}-${sheet.name.replaceAll(' ','-')}.png`), new Uint8Array(await preview.arrayBuffer()));
  }
  for (const [name, range] of [['Execution-columns','G9:O12'], ...(level === 'Acceptance' ? [['Acceptance-columns','P9:U12']] : [])]) {
    const preview = await wb.render({ sheetName: 'Test Cases', range, scale: 1, format: 'png' });
    await fs.writeFile(path.join(previews, `${level}-${name}.png`), new Uint8Array(await preview.arrayBuffer()));
  }
  for(const id of ['FE-UT-046-01','AUTH-ST-001-01','SC67-ST-001','SC68-ST-001','CAM-ST-022-01','SC68-AT-002']){
    const index=cases.findIndex(c=>c.id===id);if(index<0)continue;
    const row=caseRows[index];
    const preview=await wb.render({sheetName:'Test Cases',range:`A${row}:F${row}`,scale:1,format:'png'});
    await fs.writeFile(path.join(previews,`${id}-review.png`),new Uint8Array(await preview.arrayBuffer()));
  }
  const mappingPreview=await wb.render({sheetName:'Code and Mapping',range:'E1:I4',scale:1,format:'png'});
  await fs.writeFile(path.join(previews,`${level}-Mapping-details.png`),new Uint8Array(await mappingPreview.arrayBuffer()));
  const errors = await wb.inspect({ kind: 'match', searchTerm: '#REF!|#DIV/0!|#VALUE!|#NAME\\?|#N/A|#NUM!|#NULL!|#SPILL!|#CALC!', options: { useRegex: true, maxResults: 50 }, summary: `${level} formula check` });
  await fs.writeFile(path.join(previews, `${level}-inspect.ndjson`), errors.ndjson);
  const filename = `SmartPool_${level}_Test_Safety.xlsx`;
  await (await SpreadsheetFile.exportXlsx(wb)).save(path.join(output, filename));
  validations.push({ level, filename, cases: cases.length, formulaCountResult: total, sheets: sheetNames, signedOffByEmpty: true });
  console.log('Exported', filename, cases.length, 'cases');
}
await fs.writeFile(path.join(previews, 'verification.json'), JSON.stringify(validations, null, 2));
