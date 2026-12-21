"""Summarize audited current evidence; --legacy retains the historical handoff."""
import sys
if '--legacy' not in sys.argv:
    from audit_workflow import HERE, load
    import json
    print(json.dumps(load(HERE/'audit/current-execution.json'), ensure_ascii=False, indent=2))
    raise SystemExit(0)
import collections, subprocess
from catalog import ROOT,HERE,ART,load,read

out=HERE/'reports'; s=load(out/'execution-summary.json'); catalog=load(HERE/'catalog.json')['cases']
lines=['# Kết quả chuẩn hóa Safety Monitoring','',
 'Phạm vi: camera và streaming, AI/tracking/risk, cảnh báo và cứu hộ, snapshot/outbox, SignalR, incident, thresholds, quyền truy cập và frontend Safety Monitoring. Không thay đổi business logic.',
 '',f"Số case theo dữ liệu đầu vào có thể được runner phát hiện: **{s['before_cases']} → {s['after_cases']}**. Số method xUnit: **{s['before_xunit_methods']} → {s['after_xunit_methods']}**. {s['split_methods']} method gốc được tách thành {s['split_children']} method cuối. Các test cũ có nhiều scenario nên số trước refactor không có nghĩa là đã có từng đó scenario nghiệp vụ độc lập.",
 '', '| Cấp | Tổng | Passed | Failed | Skipped | Not Executed |','|---|---:|---:|---:|---:|---:|']
for level,counts in s['counts'].items():
    lines.append('| '+level+' | '+str(sum(counts.values()))+' | '+' | '.join(str(counts.get(k,0)) for k in ['Passed','Failed','Skipped','Not Executed'])+' |')
lines+=['','Unit gồm 303 xUnit + 130 Node + 16 Python tracking. Integration dùng PostgreSQL test thật. System gồm cả native RTSP/WebRTC/FFmpeg, real-model simulator và các fault/detection worker được kiểm soát. Acceptance gồm 16 browser journey của repository và một harness bên ngoài có điều kiện bật.',
 '', '## Kết quả theo lượt','', '| Round | Passed | Failed | Skipped | Không chạy |','|---|---:|---:|---:|---:|']
for n in ['1','2','3']:
    counts=collections.Counter()
    for c in s['cases']:
        attempts=c['rounds'][n]
        status=next((k for k in ['Failed','Blocked','Skipped','Passed'] if any(a['status']==k for a in attempts)),'Not Executed')
        counts[status]+=1
    lines.append('| '+n+' | '+' | '.join(str(counts[k]) for k in ['Passed','Failed','Skipped','Not Executed'])+' |')
lines+=['','Lượt không có evidence được ghi Not Executed. Bảng tổng dùng kết quả ở round mới nhất có thực thi cho từng ID; vẫn giữ lỗi ở round trước.',
 '', '## Sự cố và giới hạn','',
 '- **ENV-PG-01:** 18 system case lỗi kết nối PostgreSQL test ở round 1. Sau khi khởi động lại dependency, chỉ 18 ID lỗi được chạy lại ở round 2 và đều pass. 25 ca system đã pass không chạy lặp.',
 '- Runner Python ban đầu coi stderr tiến độ của unittest là lỗi PowerShell. Đã chuyển stream ra stdout, giữ exit code thật và chạy lại thành công; không biến lỗi wrapper thành lỗi nghiệp vụ.',
 '- Model thật nhận 167 frame / 2 track, không sinh alert từ clip hiện có. Các cờ criticalAcknowledgementTested, cancellationTested, cloudinarySuccessTested và browserPopupAndTtsTested đều false trong evidence model; những nhánh này không được nhận là đã pass nhờ model run.',
 '- Browser acceptance dùng HTTP, JWT, PostgreSQL và SignalR thật với detection fixture; speech API được quan sát/stub theo harness. Chưa có nghiệm thu thủ công hoặc chữ ký ADMIN/LIFEGUARD.',
 '', '## Chưa chạy được / chưa có implementation','', '| ID | Trạng thái mới nhất | Nguyên nhân |','|---|---|---|']
for c in s['cases']:
    if c['latest'] not in ['Passed','Failed']:
        attempts=next((c['rounds'][n] for n in ['3','2','1'] if c['rounds'][n]),[])
        reason='; '.join(a.get('reason','') for a in attempts) or 'Không có execution evidence.'
        lines.append('| '+c['id']+' | '+c['latest']+' | '+reason.replace('|','\\|').replace('\n','<br>')+' |')
lines+=['','Mọi ID trong catalog có implementation tương ứng. Harness UI bên ngoài chưa được cung cấp; không tính UI script chưa có hoặc manual sign-off như một test tự động đã thực thi. Các giới hạn real-model nêu trên là coverage gap của dữ liệu clip, không phải kết quả Passed cho ACK/CANCEL/Cloudinary.',
 '', '## Test đã tách','', '| Original method | New IDs |','|---|---|']
baseline={m['name'] for m in load(HERE/'baseline.json')['methods']}; splits=load(HERE/'scenario-splits.json')
for name in sorted({r['original_method'] for r in splits}&baseline):
    ids=[c['id'] for c in catalog if c['original_method']==name]
    lines.append('| `'+name+'` | '+', '.join(ids)+' |')
lines+=['','Mapping đầy đủ từng ID, bao gồm MSA/CAM/RISK/RT/SC và các mã audit hiện hữu: [TEST_CASE_MAPPING.md](TEST_CASE_MAPPING.md). Method chưa có ID cũ được truy vết bằng tên đầy đủ, không tự gán mã nghiệp vụ lịch sử.',
 '', 'Các method tổng hợp đã được thay thế bằng scenario độc lập; setup dùng helper chung. Không xóa test chỉ vì trùng vài assertion: assertion khác lớp (unit/integration/system/browser) bảo vệ những đường tích hợp khác nhau. Không loại bỏ hành vi đã kiểm chứng để giảm số lượng.',
 '', '## Kiểm chứng và tài liệu','',
 '- Build test projects thành công; test discovery được đối chiếu theo 515 ID xUnit. Node/Python có 146 ID riêng.',
 '- Đã xác minh filter độc lập cho Fact, theory row, Node và Python. Theory dùng DisplayName chứa row ID; Fact dùng TestCaseId trait.',
 '- validation.json kiểm tra uniqueness, row mapping, report headings, discovery và 12 nhóm assertion tương đương có fingerprint.',
 '- [Unit](UNIT_TEST_REPORT.md), [Integration](INTEGRATION_TEST_REPORT.md), [System](SYSTEM_TEST_REPORT.md), [Acceptance](ACCEPTANCE_TEST_REPORT.md). Từng case có dữ liệu source, helper/seed, assertion, command và evidence round 1–3.',
 '- [Danh sách file](CHANGED_FILES.md); [hướng dẫn chạy lại](../README.md). Không commit hoặc thay đổi staged state của người dùng.',
 '', '## TRX và execution log','', 'Các đường dẫn dưới đây tính từ repository root. Raw evidence nằm trong artifacts và cần được lưu cùng báo cáo khi chuyển giao.','']
paths=[]
for c in s['cases']:
    for attempts in c['rounds'].values():paths += [a['file'] for a in attempts]
for path in sorted(set(paths)):
    lines.append('- `'+path+'`')
    p=ROOT/path
    if p.suffix=='.trx' and p.with_suffix('.log').exists():lines.append('  Log: `'+p.with_suffix('.log').relative_to(ROOT).as_posix()+'`')
lines+=['','Build cuối: `artifacts/safety-test-standardization/build-integration-final.log` và `build-unit-final.log` (exit 0, còn warnings được giữ nguyên trong log). Discovery cuối: `artifacts/safety-test-standardization/round-1/20261210T023754984/*-list.txt`. Kiểm tra whitespace: `artifacts/safety-test-standardization/diff-check.log`.',
 '', 'Real model observations: `artifacts/safety-test-standardization/round-2/20261210T022933456/real-model-observations.json`. Native browser observations: cùng thư mục, `live-browser-observations.json`. Lỗi wrapper trước khi test khởi chạy nằm ở log cấp runner, không bị ghi thành test pass.']
(out/'REFACTOR_SUMMARY.md').write_text('\n'.join(lines)+'\n',encoding='utf-8')

tracked=subprocess.check_output(['git','diff','HEAD','--name-only'],cwd=ROOT,text=True,stderr=subprocess.DEVNULL).splitlines()
untracked=subprocess.check_output(['git','ls-files','--others','--exclude-standard','backend/tests/Safety.TestCatalog'],cwd=ROOT,text=True).splitlines()
files=sorted(set(tracked+untracked+[(out/'CHANGED_FILES.md').relative_to(ROOT).as_posix()]))
(out/'CHANGED_FILES.md').write_text('# File thay đổi trong task chuẩn hóa\n\nDanh sách lấy từ diff HEAD và các file mới của Safety.TestCatalog; giữ nguyên index hiện có. Các tài liệu audit đã tồn tại trước task không được tính vào danh sách này.\n\n'+'\n'.join('- `'+f+'`' for f in files)+'\n',encoding='utf-8')
print('Wrote REFACTOR_SUMMARY.md and CHANGED_FILES.md')
