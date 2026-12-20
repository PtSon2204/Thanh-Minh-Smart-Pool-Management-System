import test from 'node:test';
import assert from 'node:assert/strict';
import {
  isCustomerContactNotification,
  parseContactDisplayContent,
  formatContactNotificationSummary,
} from './contactNotificationHelper.js';

test('isCustomerContactNotification identifies CUSTOMER_CONTACT and CUSTOMER_CONTACT_REPLIED case-insensitively', () => {
  assert.equal(isCustomerContactNotification('CUSTOMER_CONTACT'), true);
  assert.equal(isCustomerContactNotification('customer_contact_replied'), true);
  assert.equal(isCustomerContactNotification('WATER_QUALITY_ALERT'), false);
  assert.equal(isCustomerContactNotification('SYSTEM'), false);
});

test('parseContactDisplayContent parses legacy pipe format without losing message or contact fields', () => {
  const parsed = parseContactDisplayContent({
    id: 'contact-1',
    type: 'CUSTOMER_CONTACT',
    title: '[Liên hệ] Đặt vé bơi / Mua vé tháng - Ha Tuan Phong',
    content:
      'Khách hàng: Ha Tuan Phong (hatuanphong2907@gmail.com) | Chủ đề: Đặt vé bơi / Mua vé tháng Nội dung: huhu',
    createdAt: '2026-12-19T15:37:50Z',
  });

  assert.equal(parsed.name, 'Ha Tuan Phong');
  assert.equal(parsed.email, 'hatuanphong2907@gmail.com');
  assert.equal(parsed.subjectLabel, 'Đặt vé bơi / Mua vé tháng');
  assert.equal(parsed.message, 'huhu');
  assert.equal(parsed.isReplied, false);
});

test('parseContactDisplayContent parses multiline format including phone and admin reply', () => {
  const parsed = parseContactDisplayContent({
    id: 'contact-2',
    type: 'CUSTOMER_CONTACT_REPLIED',
    title: '[Liên hệ] Đăng ký lớp học bơi - Nguyễn Văn A',
    content:
      'Khách hàng: Nguyễn Văn A (a@gmail.com - 0901234567)\nChủ đề: Đăng ký lớp học bơi\nNội dung: Cho hỏi lịch học tối\nBể mở 19h\nPhản hồi (admin01): Lớp mở thứ 2-4-6 lúc 18h30 bạn nhé.',
  });

  assert.equal(parsed.name, 'Nguyễn Văn A');
  assert.equal(parsed.email, 'a@gmail.com');
  assert.equal(parsed.phone, '0901234567');
  assert.equal(parsed.subjectLabel, 'Đăng ký lớp học bơi');
  assert.equal(parsed.message, 'Cho hỏi lịch học tối\nBể mở 19h');
  assert.equal(parsed.repliedBy, 'admin01');
  assert.equal(parsed.replyMessage, 'Lớp mở thứ 2-4-6 lúc 18h30 bạn nhé.');
  assert.equal(parsed.isReplied, true);
});

test('formatContactNotificationSummary hides raw customer message and admin reply from table rows', () => {
  const pendingSummary = formatContactNotificationSummary({
    type: 'CUSTOMER_CONTACT',
    content:
      'Khách hàng: Ha Tuan Phong (hatuanphong2907@gmail.com) | Chủ đề: Đặt vé bơi / Mua vé tháng Nội dung: tin nhắn bí mật cần ẩn',
  });
  assert.match(pendingSummary, /Ha Tuan Phong/);
  assert.match(pendingSummary, /Đặt vé bơi \/ Mua vé tháng/);
  assert.doesNotMatch(pendingSummary, /tin nhắn bí mật/);

  const repliedSummary = formatContactNotificationSummary({
    type: 'CUSTOMER_CONTACT_REPLIED',
    content:
      'Khách hàng: Ha Tuan Phong (hatuanphong2907@gmail.com)\nChủ đề: Góp ý\nNội dung: chi tiết lỗi\nPhản hồi (admin): đã xử lý xong',
  });
  assert.match(repliedSummary, /Đã phản hồi/);
  assert.doesNotMatch(repliedSummary, /chi tiết lỗi/);
  assert.doesNotMatch(repliedSummary, /đã xử lý xong/);

  const regularSummary = formatContactNotificationSummary({
    type: 'SYSTEM',
    content: 'Thông báo bảo trì định kỳ lúc 13:00',
  });
  assert.equal(regularSummary, 'Thông báo bảo trì định kỳ lúc 13:00');
});
