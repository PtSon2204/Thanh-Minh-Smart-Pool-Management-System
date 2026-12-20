export const CONTACT_LIMITS = {
  nameMin: 2,
  nameMax: 100,
  emailMax: 150,
  phoneMax: 25,
  messageMin: 10,
  messageMax: 2000,
}

export const ALLOWED_SUBJECTS = ['dat-ve', 'hoc-boi', 'gop-y', 'khac']

const EMAIL_PATTERN =
  /^[A-Za-z0-9](?:[A-Za-z0-9._%+-]*[A-Za-z0-9])?@[A-Za-z0-9](?:[A-Za-z0-9-]*[A-Za-z0-9])?(?:\.[A-Za-z0-9](?:[A-Za-z0-9-]*[A-Za-z0-9])?)+$/

const VN_MOBILE_PATTERN = /^(?:0|\+84)[35789]\d{8}$/
const NAME_CHARS_PATTERN = /^[\p{L}\s.'-]+$/u
const HAS_LETTER_PATTERN = /\p{L}/u

export function normalizePhone(rawPhone) {
  return String(rawPhone ?? '').trim().replace(/\s+/g, '')
}

export function validateContactField(fieldName, value) {
  const raw = String(value ?? '')
  const trimmed = raw.trim()

  switch (fieldName) {
    case 'name': {
      if (!trimmed) return 'Vui lòng nhập họ và tên.'
      if (
        trimmed.length < CONTACT_LIMITS.nameMin ||
        trimmed.length > CONTACT_LIMITS.nameMax ||
        !NAME_CHARS_PATTERN.test(trimmed) ||
        !HAS_LETTER_PATTERN.test(trimmed)
      ) {
        return 'Họ và tên không hợp lệ.'
      }
      return ''
    }

    case 'email': {
      if (!trimmed) return 'Vui lòng nhập email.'
      if (
        trimmed.length > CONTACT_LIMITS.emailMax ||
        !EMAIL_PATTERN.test(trimmed) ||
        trimmed.includes('..')
      ) {
        return 'Email không hợp lệ.'
      }
      return ''
    }

    case 'phone': {
      if (!trimmed) return ''
      const normalized = normalizePhone(trimmed)
      if (trimmed.length > CONTACT_LIMITS.phoneMax || !VN_MOBILE_PATTERN.test(normalized)) {
        return 'Số điện thoại không hợp lệ.'
      }
      return ''
    }

    case 'subject': {
      if (trimmed && !ALLOWED_SUBJECTS.includes(trimmed)) {
        return 'Chủ đề không hợp lệ.'
      }
      return ''
    }

    case 'message': {
      if (!trimmed) return 'Vui lòng nhập nội dung tin nhắn.'
      if (
        trimmed.length < CONTACT_LIMITS.messageMin ||
        trimmed.length > CONTACT_LIMITS.messageMax
      ) {
        return 'Nội dung tin nhắn không hợp lệ.'
      }
      return ''
    }

    default:
      return ''
  }
}

export function validateContactForm(form) {
  const fields = ['name', 'email', 'phone', 'subject', 'message']
  const errors = {}

  for (const field of fields) {
    const error = validateContactField(field, form?.[field])
    if (error) {
      errors[field] = error
    }
  }

  return errors
}
