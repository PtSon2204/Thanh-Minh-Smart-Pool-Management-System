import { useState } from 'react';
import { Modal, Alert, Form, Input, Button, Tag, Spin, Divider, Space, message } from 'antd';
import { SendOutlined, CheckCircleOutlined, ClockCircleOutlined, MailOutlined } from '@ant-design/icons';
import { notificationService } from '../services/notificationService';

const { TextArea } = Input;

function formatTimestamp(value) {
  if (!value) return '—';
  const parsed = new Date(value);
  return Number.isNaN(parsed.getTime()) ? '—' : parsed.toLocaleString('vi-VN');
}

export default function CustomerContactModal({
  open,
  contact,
  loadingDetail = false,
  onClose,
  onReplied,
}) {
  const [form] = Form.useForm();
  const [submitting, setSubmitting] = useState(false);
  const [extraReplyContactId, setExtraReplyContactId] = useState(null);

  const contactId = contact?.id;
  const isReplied = Boolean(contact?.isReplied);
  const subjectLabel = contact?.subjectLabel;
  const showReplyForm = !isReplied || extraReplyContactId === contactId;
  const defaultSubject = `[Thanh Minh Smart Pool] Phản hồi liên hệ: ${subjectLabel || 'Tư vấn khách hàng'}`;

  const handleClose = () => {
    setExtraReplyContactId(null);
    onClose();
  };

  const handleSubmit = async (values) => {
    if (!contact?.id) return;
    try {
      setSubmitting(true);
      const res = await notificationService.replyCustomerContact(contact.id, {
        subject: values.subject,
        replyMessage: values.replyMessage,
      });

      if (res?.success) {
        message.success(res.message || 'Đã gửi email phản hồi thành công!');
        form.resetFields();
        const updatedContact = res.contact || {
          ...contact,
          isReplied: true,
          replyMessage: values.replyMessage,
          repliedAt: new Date().toISOString(),
        };
        if (onReplied) {
          await onReplied(updatedContact);
        }
        handleClose();
      } else {
        message.error(res?.message || 'Gửi email phản hồi thất bại');
      }
    } catch (error) {
      message.error(
        error?.response?.data?.message || error?.message || 'Gửi email phản hồi thất bại'
      );
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <Modal
      title={
        <Space size={8} wrap>
          <MailOutlined style={{ color: '#0284c7' }} />
          <span>{isReplied ? 'Chi tiết liên hệ & Phản hồi đã gửi' : 'Chi tiết liên hệ & Phản hồi Email'}</span>
          {contact && (
            isReplied ? (
              <Tag icon={<CheckCircleOutlined />} color="green">
                Đã phản hồi
              </Tag>
            ) : (
              <Tag icon={<ClockCircleOutlined />} color="orange">
                Chờ phản hồi
              </Tag>
            )
          )}
        </Space>
      }
      open={open}
      onCancel={handleClose}
      footer={null}
      width={620}
      destroyOnClose
    >
      <Spin spinning={loadingDetail}>
        {contact && (
          <div>
            <Alert
              type="info"
              style={{ marginBottom: 16 }}
              message={
                <div style={{ display: 'flex', flexDirection: 'column', gap: 6 }}>
                  <div>
                    <strong>Người gửi:</strong> {contact.name || 'Khách hàng'}
                    {contact.email ? ` (${contact.email})` : ''}
                    {contact.phone ? ` · SĐT: ${contact.phone}` : ''}
                  </div>
                  <div>
                    <strong>Thời gian gửi:</strong> {formatTimestamp(contact.createdAt)}
                  </div>
                  <div>
                    <strong>Chủ đề:</strong>{' '}
                    <Tag color="blue" style={{ marginInlineStart: 4 }}>
                      {contact.subjectLabel || 'Liên hệ'}
                    </Tag>
                  </div>
                </div>
              }
            />

            <div style={{ marginBottom: 16 }}>
              <div style={{ fontWeight: 600, color: '#0f172a', marginBottom: 6 }}>
                Nội dung tin nhắn khách hàng
              </div>
              <div
                style={{
                  background: '#f8fafc',
                  border: '1px solid #e2e8f0',
                  borderRadius: 8,
                  padding: '12px 14px',
                  whiteSpace: 'pre-wrap',
                  wordBreak: 'break-word',
                  color: '#1e293b',
                  lineHeight: 1.6,
                }}
              >
                {contact.message || '(Không có nội dung tin nhắn)'}
              </div>
            </div>

            {isReplied && (
              <div style={{ marginBottom: 16 }}>
                <div style={{ fontWeight: 600, color: '#15803d', marginBottom: 6 }}>
                  Nội dung Ban quản lý đã phản hồi
                </div>
                <div
                  style={{
                    background: '#f0fdf4',
                    border: '1px solid #bbf7d0',
                    borderRadius: 8,
                    padding: '12px 14px',
                    whiteSpace: 'pre-wrap',
                    wordBreak: 'break-word',
                    color: '#14532d',
                    lineHeight: 1.6,
                  }}
                >
                  {contact.replyMessage || 'Đã gửi phản hồi qua email cho khách hàng.'}
                </div>
                <div style={{ fontSize: 12, color: '#64748b', marginTop: 6 }}>
                  Người phản hồi: <strong>{contact.repliedBy || 'Ban quản lý'}</strong>
                  {contact.repliedAt ? ` · Lúc ${formatTimestamp(contact.repliedAt)}` : ''}
                </div>
              </div>
            )}

            {showReplyForm ? (
              <>
                <Divider style={{ margin: '14px 0' }} />
                <Form
                  key={`${contactId || 'contact'}-${defaultSubject}`}
                  form={form}
                  layout="vertical"
                  onFinish={handleSubmit}
                  initialValues={{ subject: defaultSubject, replyMessage: '' }}
                >
                  <Form.Item
                    name="subject"
                    label="Tiêu đề email phản hồi"
                    rules={[{ required: true, message: 'Vui lòng nhập tiêu đề email!' }]}
                  >
                    <Input placeholder="Tiêu đề email..." />
                  </Form.Item>
                  <Form.Item
                    name="replyMessage"
                    label="Nội dung phản hồi tới khách hàng"
                    rules={[
                      { required: true, message: 'Vui lòng nhập nội dung phản hồi!' },
                      { max: 2000, message: 'Nội dung tối đa 2000 ký tự!' },
                    ]}
                  >
                    <TextArea rows={4} placeholder="Nhập nội dung giải đáp cho khách hàng..." />
                  </Form.Item>
                  <div style={{ display: 'flex', justifyContent: 'flex-end', gap: 8 }}>
                    <Button
                      onClick={() => {
                        if (isReplied) {
                          setExtraReplyContactId(null);
                        } else {
                          handleClose();
                        }
                      }}
                    >
                      {isReplied ? 'Ẩn form' : 'Đóng'}
                    </Button>
                    <Button type="primary" htmlType="submit" icon={<SendOutlined />} loading={submitting}>
                      Gửi email phản hồi
                    </Button>
                  </div>
                </Form>
              </>
            ) : (
              <div style={{ display: 'flex', justifyContent: 'flex-end', gap: 8, marginTop: 12 }}>
                <Button onClick={handleClose}>Đóng</Button>
                {contact.email && (
                  <Button type="primary" ghost onClick={() => setExtraReplyContactId(contactId)}>
                    Gửi phản hồi bổ sung
                  </Button>
                )}
              </div>
            )}
          </div>
        )}
      </Spin>
    </Modal>
  );
}
