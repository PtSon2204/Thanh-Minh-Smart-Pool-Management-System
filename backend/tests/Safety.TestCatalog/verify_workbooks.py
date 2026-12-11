"""Read-only XLSX reconciliation against current executable/evidence records."""
from collections import Counter
import json
from pathlib import Path
import xml.etree.ElementTree as ET
from zipfile import ZipFile
from audit_workflow import ROOT, HERE, ART, load, save

NS={'s':'http://schemas.openxmlformats.org/spreadsheetml/2006/main'}
data=load(HERE/'audit/report-data.json')
results=[]
for level in ('Unit','Integration','System','Acceptance'):
    file=ROOT/f'outputs/safety-audit-2026-12-11/SmartPool_{level}_Test_Safety.xlsx'
    expected={c['id']:c for c in data['cases'] if c['level']==level}
    with ZipFile(file) as archive:
        workbook=ET.fromstring(archive.read('xl/workbook.xml'))
        sheets=workbook.findall('s:sheets/s:sheet',NS)
        assert len(sheets)==7, (level,'sheets')
        strings=[]
        if 'xl/sharedStrings.xml' in archive.namelist():
            for item in ET.fromstring(archive.read('xl/sharedStrings.xml')).findall('s:si',NS):
                strings.append(''.join(t.text or '' for t in item.findall('.//s:t',NS)))
        def value(cell):
            if cell is None: return ''
            if cell.get('t')=='inlineStr': return ''.join(t.text or '' for t in cell.findall('.//s:t',NS))
            v=cell.find('s:v',NS)
            if v is None: return ''
            return strings[int(v.text)] if cell.get('t')=='s' else v.text or ''
        main=ET.fromstring(archive.read('xl/worksheets/sheet1.xml'))
        cells={c.get('r'):c for c in main.findall('.//s:c',NS)}
        found=[]
        for row in main.findall('s:sheetData/s:row',NS):
            n=row.get('r'); case_id=value(cells.get('A'+n))
            if case_id not in expected: continue
            found.append(case_id); case=expected[case_id]
            for letter in ('B','C','D','E','F'):
                assert value(cells.get(letter+n)).strip(),(level,case_id,'empty mandatory narrative',letter)
            for letter in ('B','D','E','F'):
                assert not __import__('re').search(r'Assert\.|assert\.|Mock\.Setup|DisposeAsync',value(cells.get(letter+n))),(level,case_id,'raw implementation in primary narrative',letter)
            assert value(cells.get('M'+n))==case['latest'],(level,case_id,'current')
            for letter,round_ in [('G','1'),('I','2'),('K','3')]:
                attempts=case['execution_rounds'][round_]
                status=attempts[-1]['status'] if attempts else 'Not Executed'
                assert value(cells.get(letter+n))==status,(level,case_id,'round',round_)
            if level=='Acceptance': assert not value(cells.get('U'+n)),(case_id,'human signature')
        assert Counter(found)==Counter(expected.keys()),(level,'case identities')
        assert int(float(value(cells['A5'])))==len(expected),(level,'summary formula count')
        assert cells['A5'].find('s:f',NS) is not None,(level,'missing formula')
        errors=[]
        for name in archive.namelist():
            if name.startswith('xl/worksheets/sheet') and name.endswith('.xml'):
                tree=ET.fromstring(archive.read(name))
                errors.extend((name,c.get('r'),value(c)) for c in tree.findall('.//s:c',NS) if c.get('t')=='e')
        assert not errors,(level,errors)
        styles=archive.read('xl/styles.xml').decode()
        assert '71803B' in styles.upper() and 'DDF3F4' in styles.upper(),(level,'required palette')
        mapping=ET.fromstring(archive.read('xl/worksheets/sheet3.xml'))
        mapping_headers=[value(c) for c in mapping.findall('s:sheetData/s:row',NS)[0].findall('s:c',NS)]
        for header in ('ID','Legacy ID','Current level','Source','Method','Exact code snippet','Framework','Single-case run command','Source URL / working-tree caveat','Primary scenario and criterion references','Secondary scenarios'):
            assert header in mapping_headers,(level,'missing mapping field',header)
        results.append(dict(level=level,cases=len(found),counts=dict(Counter(c['latest'] for c in expected.values())),
            sheets=[s.get('name') for s in sheets],formula_errors=errors,sign_off='Empty; no human acceptance claimed',
            file=file.relative_to(ROOT).as_posix(),bytes=file.stat().st_size))
save(ART/'workbook-previews/xlsx-validation.json',results)
print(json.dumps(results,indent=2))
