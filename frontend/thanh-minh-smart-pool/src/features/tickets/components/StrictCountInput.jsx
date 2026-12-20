import { useState } from 'react'
import { Input } from 'antd'

const BLOCKED_KEYS = new Set([' ', 'e', 'E', '+', '-', '.', ','])

/**
 * Ô nhập số nguyên dương nghiêm ngặt (chặn khoảng trắng, ký tự không phải số, không cho về 0/trống).
 */
export default function StrictCountInput({
  value,
  min = 1,
  max = 60,
  onChange,
  size = 'small',
  style,
  ariaLabel,
}) {
  const safeValue = Math.min(max, Math.max(min, Number.parseInt(value, 10) || min))
  const [draft, setDraft] = useState(null)

  const displayValue = draft !== null ? draft : String(safeValue)

  const handleKeyDown = (e) => {
    if (BLOCKED_KEYS.has(e.key)) {
      e.preventDefault()
    }
  }

  const handleChange = (e) => {
    const digits = e.target.value.replace(/[^\d]/g, '')
    if (digits === '') {
      setDraft('')
      return
    }
    const parsed = Number.parseInt(digits, 10)
    if (!Number.isFinite(parsed) || parsed < min) {
      setDraft('')
      return
    }
    const clamped = Math.min(max, parsed)
    setDraft(null)
    onChange?.(clamped)
  }

  const handleBlur = () => {
    if (draft === '') {
      setDraft(null)
      onChange?.(safeValue)
    } else if (draft !== null) {
      const parsed = Number.parseInt(draft, 10)
      const clamped = Number.isFinite(parsed) && parsed >= min ? Math.min(max, parsed) : safeValue
      setDraft(null)
      onChange?.(clamped)
    }
  }

  return (
    <Input
      size={size}
      inputMode="numeric"
      aria-label={ariaLabel}
      value={displayValue}
      status={draft === '' ? 'error' : undefined}
      onKeyDown={handleKeyDown}
      onChange={handleChange}
      onBlur={handleBlur}
      style={{ textAlign: 'center', ...style }}
    />
  )
}
