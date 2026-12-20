import { useState, useEffect, useCallback } from 'react';
import { Table, Button, Space, Tag, Popconfirm, message } from 'antd';
import { CheckOutlined, ReloadOutlined, EyeOutlined, MessageOutlined } from '@ant-design/icons';
import { notificationService } from '../services/notificationService';
import { startSignalRConnection, onReceiveNotification } from '../../../services/signalrClient';
import CustomerContactModal from './CustomerContactModal';
import { useCustomerContactModal } from '../hooks/useCustomerContactModal';
import { formatContactNotificationSummary } from '../utils/contactNotificationHelper';

export default function NotificationList() {
  const [loading, setLoading] = useState(false);
  const [data, setData] = useState([]);

  const handleContactReplied = useCallback((updatedContact) => {
    if (!updatedContact?.id) return;
    setData((prev) =>
      prev.map((item) =>
        item.id === updatedContact.id
          ? {
              ...item,
              type: 'CUSTOMER_CONTACT_REPLIED',
              isRead: true,
              contact: updatedContact,
            }
          : item
      )
    );
  }, []);

  const {
    modalOpen: contactModalOpen,
    selectedContact,
    loadingDetail: loadingContactDetail,
    openContactModal,
    closeContactModal,
    handleReplied: handleModalReplied,
  } = useCustomerContactModal(handleContactReplied);

  useEffect(() => {
    let ignore = false;
    notificationService.getNotifications()
      .then((res) => {
        if (!ignore) setData(res?.items || []);
      })
      .catch((error) => {
        if (!ignore) message.error(error?.message || 'Không thể tải danh sách thông báo');
      })
      .finally(() => {
        if (!ignore) setLoading(false);
      });

    startSignalRConnection();
    const unsub = onReceiveNotification((newNotif) => {
      if (ignore) return;
      setData((prev) => {
        if (prev.some((item) => item.id === newNotif.id)) return prev;
        return [
          {
            id: newNotif.id || `rt-${Date.now()}`,
            title: newNotif.title,
            content: newNotif.content,
            type: newNotif.type || 'SYSTEM',
            isRead: false,
            createdAt: newNotif.createdAt || new Date().toISOString(),
            contact: newNotif.contact || undefined,
          },
          ...prev,
        ];
      });
    });

    return () => {
      ignore = true;
      unsub();
    };
  }, []);

  const handleReload = async () => {
    setLoading(true);
    try {
      const res = await notificationService.getNotifications();
      setData(res?.items || []);
    } catch (error) {
      message.error(error?.message || 'Không thể tải danh sách thông báo');
    } finally {
      setLoading(false);
    }
  };

  const handleMarkAsRead = async (id) => {
    try {
      await notificationService.markAsRead(id);
      message.success('Đã đánh dấu đã đọc thông báo');
      const res = await notificationService.getNotifications();
      setData(res?.items || []);
    } catch (error) {
      message.error(error?.message || 'Thao tác thất bại');
    }
  };

  const typeMetaMap = {
    CUSTOMER_CONTACT: { color: 'cyan', label: 'Liên hệ' },
    CUSTOMER_CONTACT_REPLIED: { color: 'green', label: 'Đã phản hồi' },
    WATER_QUALITY_ALERT: { color: 'red', label: 'Cảnh báo' },
    INCIDENT: { color: 'red', label: 'Sự cố' },
    STAFF_TASK: { color: 'orange', label: 'Công việc' },
    WATER_QUALITY_TREND_DUTY: { color: 'orange', label: 'Công việc' },
    MAINTENANCE_ALERT: { color: 'volcano', label: 'Bảo trì' },
    TICKET_PURCHASED: { color: 'blue', label: 'Đơn hàng' },
  };

  const columns = [
    {
      title: 'Thời gian',
      dataIndex: 'createdAt',
      key: 'createdAt',
      width: 155,
      render: (val) => (val ? new Date(val).toLocaleString('vi-VN') : '—'),
    },
    {
      title: 'Loại',
      dataIndex: 'type',
      key: 'type',
      width: 120,
      render: (type) => {
        const meta = typeMetaMap[type] || { color: 'default', label: 'Hệ thống' };
        return <Tag color={meta.color}>{meta.label}</Tag>;
      },
    },
    {
      title: 'Tiêu đề',
      dataIndex: 'title',
      key: 'title',
      width: 240,
      render: (title, record) => (
        <span style={{ fontWeight: record.isRead ? 400 : 600 }}>{title}</span>
      ),
    },
    {
      title: 'Nội dung',
      dataIndex: 'content',
      key: 'content',
      render: (_, record) => (
        <div style={{ whiteSpace: 'pre-line', lineHeight: 1.5 }}>
          {formatContactNotificationSummary(record)}
        </div>
      ),
    },
    {
      title: 'Trạng thái',
      dataIndex: 'isRead',
      key: 'isRead',
      width: 110,
      render: (isRead) => (
        <Tag color={isRead ? 'default' : 'processing'}>
          {isRead ? 'Đã đọc' : 'Chưa đọc'}
        </Tag>
      ),
    },
    {
      title: 'Thao tác',
      key: 'action',
      width: 220,
      render: (_, record) => {
        const typeUpper = String(record.type || '').toUpperCase();
        return (
          <Space size="small" wrap>
            {typeUpper === 'CUSTOMER_CONTACT' && (
              <Button
                type="primary"
                size="small"
                icon={<MessageOutlined />}
                onClick={() => openContactModal(record)}
              >
                Xem &amp; Phản hồi
              </Button>
            )}
            {typeUpper === 'CUSTOMER_CONTACT_REPLIED' && (
              <Button
                size="small"
                icon={<EyeOutlined />}
                onClick={() => openContactModal(record)}
              >
                Xem phản hồi
              </Button>
            )}
            {!record.isRead && (
              <Popconfirm
                title="Đánh dấu đã đọc thông báo này?"
                onConfirm={() => handleMarkAsRead(record.id)}
                okText="Đồng ý"
                cancelText="Hủy"
              >
                <Button
                  type="link"
                  size="small"
                  icon={<CheckOutlined />}
                  style={{ paddingInline: 4 }}
                >
                  Đánh dấu đã đọc
                </Button>
              </Popconfirm>
            )}
          </Space>
        );
      },
    },
  ];

  return (
    <div style={{ background: '#fff', padding: 24, borderRadius: 8 }}>
      <div style={{ marginBottom: 16, display: 'flex', justifyContent: 'flex-end' }}>
        <Button icon={<ReloadOutlined />} onClick={handleReload} loading={loading}>
          Làm mới
        </Button>
      </div>
      <Table
        rowKey="id"
        scroll={{ x: 720 }}
        columns={columns}
        dataSource={data}
        loading={loading}
        pagination={{ pageSize: 10 }}
      />
      <CustomerContactModal
        open={contactModalOpen}
        contact={selectedContact}
        loadingDetail={loadingContactDetail}
        onClose={closeContactModal}
        onReplied={handleModalReplied}
      />
    </div>
  );
}
