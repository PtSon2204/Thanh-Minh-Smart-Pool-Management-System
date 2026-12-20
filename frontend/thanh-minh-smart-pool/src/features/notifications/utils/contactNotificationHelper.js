export function isCustomerContactNotification(type) {
  const normalized = String(type || '').toUpperCase();
  return normalized === 'CUSTOMER_CONTACT' || normalized === 'CUSTOMER_CONTACT_REPLIED';
}

function parseTitleFallback(title) {
  const rawTitle = String(title || '').trim();
  if (!rawTitle) return { subjectLabel: '', name: '' };

  const cleaned = rawTitle.replace(/^\[Liên hệ\]\s*/i, '').trim();
  const sepIndex = cleaned.lastIndexOf(' - ');
  if (sepIndex > 0) {
    return {
      subjectLabel: cleaned.slice(0, sepIndex).trim(),
      name: cleaned.slice(sepIndex + 3).trim(),
    };
  }
  return { subjectLabel: cleaned, name: '' };
}

function parseContactIdentity(rawIdentity) {
  const text = String(rawIdentity || '').trim();
  if (!text) return { name: '', email: '', phone: '' };

  const parenMatch = text.match(/^(.*?)\s*\(([^()]*@[^()]*)\)\s*$/);
  if (!parenMatch) {
    return { name: text, email: '', phone: '' };
  }

  const name = parenMatch[1].trim();
  const inside = parenMatch[2].trim();
  const parts = inside.split(' - ');
  return {
    name,
    email: (parts[0] || '').trim(),
    phone: parts.slice(1).join(' - ').trim(),
  };
}

/**
 * Extracts structured customer contact info from either an attached DTO (`record.contact`)
 * or a formatted Notification record (`title` + `content`).
 */
export function parseContactDisplayContent(record) {
  const attached = record?.contact || {};
  const raw = String(record?.content || '');
  const titleFallback = parseTitleFallback(record?.title);

  const contactMatch = raw.match(
    /Khách hàng:\s*(.+?)(?=\s*\|\s*Chủ đề:|\r?\nChủ đề:|\r?\n|$)/
  );
  const parsedIdentity = parseContactIdentity(contactMatch?.[1]);

  const subjectMatch = raw.match(
    /(?:\|\s*|\r?\n|^)Chủ đề:\s*(.+?)(?=\s*\|\s*Nội dung:|\s+Nội dung:|\r?\nNội dung:|\r?\n|$)/
  );
  const messageMatch = raw.match(
    /(?:\|\s*|\s+|\r?\n|^)Nội dung:\s*([\s\S]*?)(?=\r?\nPhản hồi \(|\s*\|\s*Phản hồi \(|$)/
  );
  const replyMatch = raw.match(
    /(?:\|\s*|\r?\n|^)Phản hồi \(([^)]+)\):\s*([\s\S]*)$/
  );

  const isRepliedType = String(record?.type || '').toUpperCase() === 'CUSTOMER_CONTACT_REPLIED';
  const replyMessage = attached.replyMessage ?? (replyMatch?.[2] || '').trim();

  return {
    id: attached.id || record?.id,
    name: attached.name || parsedIdentity.name || titleFallback.name || 'Khách hàng',
    email: attached.email || parsedIdentity.email || '',
    phone: attached.phone || parsedIdentity.phone || '',
    subjectCode: attached.subjectCode || '',
    subjectLabel:
      attached.subjectLabel ||
      (subjectMatch?.[1] || '').trim() ||
      titleFallback.subjectLabel ||
      'Liên hệ',
    message: attached.message ?? (messageMatch?.[1] || '').trim(),
    isReplied: Boolean(attached.isReplied ?? (isRepliedType || replyMessage)),
    replyMessage,
    repliedBy: attached.repliedBy || (replyMatch?.[1] || '').trim(),
    repliedAt: attached.repliedAt || null,
    createdAt: attached.createdAt || record?.createdAt || null,
  };
}

/**
 * Formats a concise, single-line summary for notification tables so raw customer messages
 * and admin reply bodies remain hidden inside the detail modal.
 */
export function formatContactNotificationSummary(record) {
  if (!isCustomerContactNotification(record?.type)) {
    return record?.content || '';
  }

  const parsed = parseContactDisplayContent(record);
  const customerLabel = parsed.email ? `${parsed.name} (${parsed.email})` : parsed.name;
  const subjectSuffix = parsed.subjectLabel ? ` (${parsed.subjectLabel})` : '';

  if (parsed.isReplied) {
    return `Đã phản hồi email tới ${customerLabel}${subjectSuffix}.`;
  }

  return `Khách hàng ${customerLabel} vừa gửi yêu cầu liên hệ${subjectSuffix}.`;
}
