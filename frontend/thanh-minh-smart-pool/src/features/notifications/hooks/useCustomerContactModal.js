import { useState, useRef, useCallback } from 'react';
import { notificationService } from '../services/notificationService';
import { parseContactDisplayContent } from '../utils/contactNotificationHelper';

/**
 * Shared state/loader for inspecting and replying to customer contact notifications
 * from general notification tables without rendering full message bodies inline.
 */
export function useCustomerContactModal(onRepliedSuccess) {
  const [modalOpen, setModalOpen] = useState(false);
  const [selectedContact, setSelectedContact] = useState(null);
  const [loadingDetail, setLoadingDetail] = useState(false);
  const requestIdRef = useRef(0);

  const openContactModal = useCallback(async (record) => {
    if (!record) return;
    const reqId = ++requestIdRef.current;
    const initialParsed = parseContactDisplayContent(record);

    setSelectedContact(initialParsed);
    setModalOpen(true);

    if (!record.id) return;

    setLoadingDetail(true);
    try {
      const res = await notificationService.getCustomerContacts({ page: 1, pageSize: 100 });
      if (requestIdRef.current !== reqId) return;
      const matched = (res?.items || []).find((item) => item.id === record.id);
      if (matched) {
        setSelectedContact(matched);
      }
    } catch {
      // Keep parsed fallback from notification record if fetching full list fails
    } finally {
      if (requestIdRef.current === reqId) {
        setLoadingDetail(false);
      }
    }
  }, []);

  const closeContactModal = useCallback(() => {
    requestIdRef.current += 1;
    setModalOpen(false);
    setSelectedContact(null);
    setLoadingDetail(false);
  }, []);

  const handleReplied = useCallback(
    async (updatedContact) => {
      if (onRepliedSuccess) {
        await onRepliedSuccess(updatedContact);
      }
    },
    [onRepliedSuccess]
  );

  return {
    modalOpen,
    selectedContact,
    loadingDetail,
    openContactModal,
    closeContactModal,
    handleReplied,
  };
}
