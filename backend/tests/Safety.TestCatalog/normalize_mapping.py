"""Retain baseline business/row IDs, not temporary IDs from intermediate refactors."""
import json,re
from catalog import ROOT,HERE,ART,load,save,traits
d=load(HERE/'catalog.json');source=load(ART/'stamped.json');by_method={(m['file'],m['name']):m for m in source['methods']}
aliases={
 'diagnostics environment:':'enabled only in a dev build with the flag set',
 'diagnostics authorization:':'ADMIN role gate is case-insensitive and covers the roles array',
 'download refuses an unauthenticated session':'download refuses when diagnostics are disabled, even for an ADMIN',
 'download validates camera id:':'download validates the camera id before any request is made',
 'camera search accepts name or location':'camera search ignores whitespace and accepts Vietnamese names and locations',
 'camera search normalization removes embedded whitespace':'camera search ignores whitespace and accepts Vietnamese names and locations',
 'camera search rejects short or punctuation input':'single characters and punctuation do not count toward the minimum search length',
 'camera search requires a nonblank submission':'empty and whitespace-only submissions require a camera name or location',
 'camera search normalization removes whitespace-only input':'empty and whitespace-only submissions require a camera name or location',
 'camera search accepts 200 characters':'the 200-character limit excludes whitespace',
 'camera search rejects 201 characters':'the 200-character limit excludes whitespace'}
old_node=[json.loads(s) for s in __import__('catalog').read(ART/'node-before.jsonl').splitlines() if s.startswith('{')]
for c in d['cases']:
 if c['framework']=='node':
  for prefix,old in aliases.items():
   if c['method'].startswith(prefix):
    assert any(r['name']==old and r['file'].replace('\\','/').endswith('/'+c['file']) for r in old_node),old
    c['original_method']=old;c['original_ids']=[c['file']+':'+old]
 if c['framework']=='xunit':
  c['original_ids']=[old for old in c['original_ids'] if not re.search(r'-(?:UT|IT|ST|AT)-\d{3}-\d{2}$',old)]
  if c.get('browser_scenario'):
   c['original_ids']=traits(by_method[(c['file'],c['method'])],'PlanId')+[c['class_name']+'.'+c['original_method']]
  if c['original_method']=='RecordAsync_ExistingEpisode_AppliesLifecycleMatrix':c['expected_parameters']=['action']
  if not c['original_ids']:c['original_ids']=[c['class_name']+'.'+c['original_method']]
save(HERE/'catalog.json',d)
