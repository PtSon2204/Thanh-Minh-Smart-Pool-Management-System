# Rà soát test giám sát an toàn — 09/12/2026

## Cách phân tầng

Chạy theo thứ tự unit → integration → system → acceptance. Các system/acceptance test
vẫn nằm trong project `SmartPool.IntegrationTests` để dùng chung fixture PostgreSQL,
API và SignalR; tên project không quyết định cấp kiểm thử.

| Tầng | Phạm vi và bằng chứng |
|---|---|
| Unit | Engine theo timestamp nguồn, validation, lifecycle service với mock, queue, overlay, frontend state/SignalR lifecycle |
| Integration | PostgreSQL và migration thật, transaction/locking, snapshot outbox, HTTP authorization và filter, cấu hình ngưỡng |
| System | Native Python/ONNX/FFmpeg và worker recovery; WebSocket thật; luồng engine → DB → HTTP ACK → Incident history |
| Acceptance | Chrome + frontend + HTTP/JWT + Hub + PostgreSQL, popup, modal, ACK/CANCEL, lời đọc, đổi tài khoản, WebRTC |

## Khoảng trống đã bổ sung

| Khoảng trống | Test/assertion bổ sung |
|---|---|
| Tỷ lệ WARNING/CRITICAL đúng sát ngưỡng | `Observe_WarningRatioBoundary_RequiresInclusiveThreshold`, `Observe_CriticalRatioBoundary_RequiresInclusiveThresholdForEntireHold`: dưới/bằng/trên ngưỡng, cùng tỷ lệ 0.5 |
| Test khóa episode cũ chỉ ghi camera ID vào mock, không quan sát prefix | `RecordAsync_DifferentIdentities_UsesSeparateEpisodePrefixes` kiểm tra prefix thực tế, thay riêng camera/track/episode. Đây là contract prefix, không phải bằng chứng PostgreSQL dùng ba advisory lock độc lập; repository khóa theo camera |
| ID snapshot đã được dùng bởi cảnh báo cũ | `PrepareSnapshotAsync_NewAlert_PreservesReservedIdUnlessAlreadyUsed` giữ ID reserve mới, tạo ID khác khi ID đã dùng, không ghi DB/phát event |
| Phát `alert_updated` lỗi sau ACK | `HandleAsync_UpdatePublicationFails_StillPublishesIncidentAndReturnsCommittedResult` vẫn trả ACK và thử phát `incident_created` |
| Card và modal cùng xem camera | Frontend test `card and modal share one subscription and closing either keeps the other receiving frames`: một join cho hai listener, đóng card không leave group, modal vẫn nhận frame, listener đã đóng không nhận lại |
| INSERT Incident bị DB từ chối | `Acknowledgement_IncidentInsertFails_RollsBackWarningAndAllowsSafeRetry`: constraint thật, context mới kiểm tra rollback Warning/Incident, không event thành công, retry tạo đúng một Incident |
| Cập nhật snapshot liên kết bị lỗi lưu Warning | `SnapshotCompletion_WarningUpdateFails_RollsBackLinkedIncidentImage`: rollback cả UPDATE Incident thực thi trực tiếp lẫn Warning, retry đồng bộ hai ảnh |
| Từng chặng đã có test nhưng thiếu một hành trình có engine + socket + HTTP ACK | `SafetySystem_EngineEscalation_RequiresReviewedHttpAcknowledgement_AndPublishesCommittedIncident`: chứng cứ yếu, WARNING → CRITICAL cùng ID, ACK mức cũ 409, ACK đúng mức, socket và lịch sử đọc dữ liệu đã commit, ACK lặp 409, frame sau không tạo Incident mới |
| Acceptance nói Huỷ không gửi request nhưng chỉ kiểm tra overlay | Đếm POST kích hoạt: Huỷ = 0, confirm + Stop = 1; kiểm tra Incident thủ công vẫn `Pending` trong DB |
| Đổi role mới chỉ kiểm tra đóng popup hiện tại | Sau chuyển CUSTOMER: API đọc alerts trả 403, sự kiện AI mới không mở popup và không tạo thêm lời đọc |

## Test thừa đã loại bỏ

- Xóa `WarningAcknowledgement_DoesNotCreateIncident` (1 theory row): đã được
  `HandleAsync_PendingAlert_UpdatesAuditAndCreatesOnlyApplicableIncident`, nhánh L26,
  kiểm tra đầy đủ audit, Incident null và đúng danh sách event.
- Xóa `MissingOrUntrustedImage_CannotStartAnAlertWrite` (3 theory rows): đã được
  `RecordAsync_UntrustedImage_RejectsBeforeRepository`, L15/L18/L19, kiểm tra cùng
  loại lỗi và không gọi repository/notification; ma trận còn có URL relative và userinfo.
- Xóa assertion `SnapshotStatus == COMPLETED` lặp trong cùng test escalation.
- Giữ các test khác tầng dù cùng nhắc ACK/dedup: unit chứng minh quyết định,
  integration chứng minh locking/atomicity thật, system chứng minh transport,
  acceptance chứng minh thao tác người dùng. Giữ test stale severity và test ACK lặp
  của service vì có kiểm tra không commit và chuỗi thao tác liên tiếp riêng.

## Lỗi được test phát hiện

Lần chạy frontend đầu có 88 pass / 2 fail. Đã sửa hai lỗi runtime trong workspace:
`withAutmaoticReconnect` → `withAutomaticReconnect`; khôi phục các lời gọi
`toLowerCase`, `subscribers.get`, `cameraDiagnostics.record` trong handler
`camera_analysis`. Chạy lại nhóm frontend mở rộng: 105 pass / 0 fail.

Lượt system đầu gặp lỗi bind RTP/HTTP 500: dải test cũ `52000–52127` chồng lên
UDP exclusion `51981–52080` của Windows trên máy hiện tại. Runner mới thử bind
toàn bộ 128 cổng loopback trước khi chọn một dải test (55000/56000/57000/58000),
vẫn tôn trọng override do người chạy cung cấp. Không sửa exclusion hệ điều hành
hay cổng WebRTC production. Bằng chứng lỗi ban đầu được giữ trong thư mục
`20261209T133206395`, các ca bị ảnh hưởng phải có lượt chạy lại riêng.

## Chạy lại

Chuẩn bị PostgreSQL test loopback. Đặt `ConnectionStrings__DefaultConnection` bằng
connection riêng của test; fixture chỉ chấp nhận host `localhost` và database
`smartpool_test` hoặc `smartpool_test_<32 hex>`. Không nạp `.env` vận hành.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File backend/tests/run-safety-tests.ps1 -Level All
```

Có thể chọn `Unit`, `Integration`, `System`, `Acceptance`. Runner dừng khi một tầng
thất bại; mỗi lần tạo thư mục timestamp riêng trong `artifacts/safety-monitoring-audit`.
Đọc skipped trong TRX; exit code 0 không đồng nghĩa mọi dependency đã được kiểm tra.
System/acceptance dùng dependency đã cài: Python/ONNX, FFmpeg/FFprobe, model,
MediaMTX cho nguồn RTSP fixture, Chrome/Vite/Playwright. Hai bài simulator tổng hợp
cần biến opt-in riêng như hướng dẫn sẵn trong `tools/testing/README.md`.

Acceptance chính dùng script được lưu cùng source ở
`SmartPool.IntegrationTests/SafetyMonitoring/Browser/safety-browser-acceptance.mjs`.
Các bài browser edge dùng script cùng thư mục `Browser/safety-browser-edges.mjs`.
Hai harness được đưa cùng source test để các sửa đổi có thể review/commit dù
workspace đang bỏ qua `tools/testing` trong `.gitignore`.

## Giới hạn

- URL ảnh HTTPS fixture không chứng minh Cloudinary có ảnh thật. Test Cloudinary
  thật chỉ chạy khi có bộ credential test riêng.
- Acceptance inject quyết định rủi ro qua route chỉ có ở test host; lời đọc/audio
  được stub. Native system test có model thật nhưng không đo accuracy của model.
- Không kết luận đạt 100% code coverage hay nghiệm thu nghiệp vụ bởi con người.
- Các thay đổi có sẵn trong workspace được giữ, ngoại trừ hai lỗi runtime đã nêu.

## Kết quả thực thi

Unit backend: 234 passed, 0 failed, 0 skipped (`unit/unit-final.trx`).
Unit frontend: 106 passed, 0 failed, 0 skipped (`unit/frontend.tap`).
Các đường dẫn bằng chứng tính từ `artifacts/safety-monitoring-audit/`.

Integration ban đầu: 99 passed, 0 failed, 12 skipped, khoảng 25 phút
(`integration/integration.trx`). Trong skipped có 9 method native/camera chuyển
sang lượt system và 3 method Cloudinary chưa có credential test.
Lượt bổ sung transaction: 2 passed (`integration/transaction-final.trx`), trong đó
test lỗi INSERT Incident đã chạy ở lượt đầu. Tổng integration không tính trùng:
100 ca passed. Fixture tạo và migrate một database riêng cho từng ca.

Hai ca WebRTC/pipeline bị lỗi cổng đã pass khi chạy lại ở dải `55000–55127`
(`system-retry/system-webrtc-retry.trx`). Báo cáo native được giữ tại
`system-retry/native-pipeline.json`: 175 frame AI, 2 track; không có nhánh
CRITICAL acknowledgement/cancellation được kích hoạt bởi clip này. Những nhánh
đó được kiểm tra bằng quyết định rủi ro điều khiển được trong system/acceptance,
không được coi là đã chứng minh model tự tạo được cảnh báo cứu hộ.

System: 15 ca có kết quả pass sau xử lý môi trường. Lượt đầu
`20261209T133206395/system.trx` có 13 passed / 2 failed / 0 skipped; hai lỗi bind
UDP được chạy lại và pass trong `system-retry/system-webrtc-retry.trx`. Không
chạy lại các ca đã pass. Bài browser ba camera đã pass trong lượt đầu.
Runner chọn thành công `55000–55127` khi bắt đầu lượt acceptance.

Acceptance phát hiện script danh sách cũ tìm nút `Đóng` không tồn tại ở popup.
Kịch bản được sửa theo UI hiện tại: `Xem chi tiết` → `Đóng` modal, rồi kiểm tra
popup đã biến mất, cảnh báo vẫn PENDING, subscription của danh sách còn hoạt động
và ACK/CANCEL chỉ còn khi đúng track/episode đang rủi ro. Không thêm nút vào sản
phẩm để khớp script cũ, không bỏ các assertion về DB/subscription.

Acceptance: 4 ca có kết quả pass. Lượt đầu
`20261209T133911067/acceptance.trx` có 3 passed / 1 failed / 0 skipped;
`acceptance-retry/acceptance-list-retry.trx` có 1 passed / 0 failed.
Các nhánh không thay đổi và đã pass không chạy lại.

| Tầng | Passed không tính trùng | Chưa được thực thi |
|---|---:|---|
| Unit backend | 234 | 0 |
| Unit frontend | 106 | 0 |
| Integration | 100 | 3 bài Cloudinary |
| System | 15 | 0 trong nhóm đã chọn |
| Acceptance | 4 | 0 trong nhóm đã chọn |

Tổng 459 ca khác nhau có bằng chứng pass, 3 bài Cloudinary chưa có credential.
Đây là tổng hợp các lượt chạy, không phải một lượt runner sạch từ đầu: lỗi UDP
và script UI ban đầu vẫn được giữ nguyên trong TRX. Không tính test rollback
INSERT lặp ở hai lượt integration thành hai ca. Không tính native skip ở lượt
integration là thiếu kiểm thử sau khi các ca đó đã pass ở system.
