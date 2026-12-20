import test from 'node:test'
import assert from 'node:assert/strict'
import {
  normalizePhone,
  validateContactField,
  validateContactForm,
} from './contactValidation.js'

test('validateContactField validates Vietnamese full names properly', () => {
  assert.equal(validateContactField('name', ''), 'Vui lòng nhập họ và tên.')
  assert.equal(validateContactField('name', 'A'), 'Họ và tên không hợp lệ.')
  assert.equal(validateContactField('name', '12345'), 'Họ và tên không hợp lệ.')
  assert.equal(validateContactField('name', 'Nguyễn Văn A <script>'), 'Họ và tên không hợp lệ.')
  assert.equal(validateContactField('name', 'Nguyễn Văn Ánh'), '')
  assert.equal(validateContactField('name', 'Trần Minh-Anh'), '')
})

test('validateContactField validates strict email format', () => {
  assert.equal(validateContactField('email', '   '), 'Vui lòng nhập email.')
  assert.equal(validateContactField('email', 'invalid-email'), 'Email không hợp lệ.')
  assert.equal(validateContactField('email', 'a..b@gmail.com'), 'Email không hợp lệ.')
  assert.equal(validateContactField('email', 'user @gmail.com'), 'Email không hợp lệ.')
  assert.equal(validateContactField('email', 'hatuanphong2907@gmail.com'), '')
})

test('validateContactField treats phone as optional but enforces Vietnamese mobile format when entered', () => {
  assert.equal(validateContactField('phone', ''), '')
  assert.equal(validateContactField('phone', '   '), '')
  assert.equal(validateContactField('phone', '0901 234 567'), '')
  assert.equal(validateContactField('phone', '+84901234567'), '')
  assert.equal(normalizePhone(' 0901 234 567 '), '0901234567')
  assert.equal(validateContactField('phone', '0123456789'), 'Số điện thoại không hợp lệ.')
  assert.equal(validateContactField('phone', '090123'), 'Số điện thoại không hợp lệ.')
  assert.equal(validateContactField('phone', 'abc1234567'), 'Số điện thoại không hợp lệ.')
})

test('validateContactField enforces message min/max lengths and valid subjects', () => {
  assert.equal(validateContactField('message', ''), 'Vui lòng nhập nội dung tin nhắn.')
  assert.equal(validateContactField('message', 'Ngắn'), 'Nội dung tin nhắn không hợp lệ.')
  assert.equal(validateContactField('message', 'Hỏi giá vé'), '')
  assert.equal(validateContactField('message', 'x'.repeat(2001)), 'Nội dung tin nhắn không hợp lệ.')
  assert.equal(validateContactField('subject', 'dat-ve'), '')
  assert.equal(validateContactField('subject', 'invalid-topic'), 'Chủ đề không hợp lệ.')
})

test('validateContactForm validates complete form object cleanly', () => {
  const invalidErrors = validateContactForm({
    name: '',
    email: 'bad',
    phone: '123',
    subject: 'bad',
    message: 'ngắn',
  })
  assert.ok(invalidErrors.name)
  assert.ok(invalidErrors.email)
  assert.ok(invalidErrors.phone)
  assert.ok(invalidErrors.subject)
  assert.ok(invalidErrors.message)

  const validErrors = validateContactForm({
    name: 'Hà Tuấn Phong',
    email: 'hatuanphong2907@gmail.com',
    phone: '0901 234 567',
    subject: 'dat-ve',
    message: 'Tôi muốn hỏi giá vé tháng cho người lớn.',
  })
  assert.deepEqual(validErrors, {})
})
