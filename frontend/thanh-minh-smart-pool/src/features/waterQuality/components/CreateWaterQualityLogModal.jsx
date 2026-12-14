import { useState, useEffect, useRef } from 'react';
import {
  Modal,
  Form,
  InputNumber,
  Radio,
  Input,
  Tag,
  Space,
  Typography,
  message,
  Alert,
  Descriptions,
  Button,
} from 'antd';
import {
  ExperimentOutlined,
  CheckCircleOutlined,
  CloseCircleOutlined,
  MedicineBoxOutlined,
  ClockCircleOutlined,
} from '@ant-design/icons';
import dayjs from 'dayjs';
import { waterQualityService } from '../services/waterQualityService';
import ChemicalDosagePlan from './ChemicalDosagePlan';

const { Text, Paragraph } = Typography;

export default function CreateWaterQualityLogModal({ visible, onCancel, onSuccess, operationalTaskId, taskType, adminTaskExecution = null }) {
  const [form] = Form.useForm();
  const [submitting, setSubmitting] = useState(false);
  const [currentTime, setCurrentTime] = useState(() => dayjs());
  const [confirmation, setConfirmation] = useState(null);
  const [submitError, setSubmitError] = useState(null);
  const [savedResult, setSavedResult] = useState(null);
  const submitLock = useRef(false);
  const [executionContext] = useState(adminTaskExecution);

  // Đồng hồ thời gian thực tự động nhảy giây khi mở modal
  useEffect(() => {
    if (!visible || savedResult) return undefined;
    const interval = setInterval(() => setCurrentTime(dayjs()), 1000);
    return () => clearInterval(interval);
  }, [visible, savedResult]);

  const handleModalAfterClose = () => {
    form.resetFields();
    setConfirmation(null);
    setSubmitError(null);
    setSavedResult(null);
  };

  const executeSubmit = async (payload) => {
    if (submitLock.current) return;
    submitLock.current = true;
    setSubmitting(true);
    setSubmitError(null);
    try {
      const res = await waterQualityService.createLog(payload);
      message.success('Đã ghi nhận phiếu đo chất lượng nước thành công!');

      if (res.status === 'Danger' || res.status === 'Warning') {
        message.error(
          'CHÚ Ý: Chỉ số đo vượt ngưỡng an toàn! Hệ thống đã gửi cảnh báo tới Ban quản trị và kích hoạt xử lý chất lượng nước ngay trong ngày hôm nay.',
        );
      } else if (res.threeDayTrendDetected && res.generatedNextDayDutyId) {
        const nextDateText = res.generatedNextDayDutyDate
          ? dayjs(res.generatedNextDayDutyDate).format('DD/MM/YYYY')
          : 'ngày mai';
        message.warning(
          `Phát hiện nước đi xuống 3 ngày gần nhất (vẫn trong ngưỡng an toàn)! Hệ thống đã tự tạo Lịch trực bể ngày ${nextDateText} chờ Admin phân công kèm nội dung kiểm tra đề xuất.`,
        );
      }

      setConfirmation(null);
      setSavedResult(res);
      onSuccess(res);
    } catch (error) {
      setSubmitError(error?.response?.data?.message || 'Có lỗi xảy ra khi lưu phiếu đo. Dữ liệu đã nhập vẫn được giữ.');
    } finally {
      submitLock.current = false;
      setSubmitting(false);
    }
  };

  const handleSubmit = async () => {
    if (submitLock.current || confirmation || savedResult) return;
    try {
      const values = await form.validateFields();
      const payload = {
        inspectionTime: dayjs().toISOString(),
        phValue: Number(values.phValue),
        freeChlorineMgL: Number(values.freeChlorineMgL),
        isWaterClear: values.isWaterClear,
        notes: values.notes?.trim() || null,
        ...(operationalTaskId ? { operationalTaskId } : {}),
        ...(executionContext ? {
          adminExecutionConfirmed: true,
          expectedTaskRevision: executionContext.revision,
          expectedAssigneeId: executionContext.assignedEmployeeId,
        } : {}),
      };
      setSubmitError(null);
      if (executionContext) setConfirmation({ payload, task: executionContext });
      else await executeSubmit(payload);
    } catch (error) {
      if (!error?.errorFields) setSubmitError('Không thể kiểm tra dữ liệu phiếu đo.');
    }
  };

  const renderStatusBadge = (status) => {
    switch (status) {
      case 'WithinLimits':
        return (
          <Tag color="success" icon={<CheckCircleOutlined />}>
            ĐẠT CHUẨN (AN TOÀN)
          </Tag>
        );
      case 'Warning':
      case 'Danger':
        return (
          <Tag color="error" icon={<CloseCircleOutlined />}>
            VƯỢT NGƯỠNG AN TOÀN — CẦN XỬ LÝ
          </Tag>
        );
      default:
        return <Tag>Chưa đánh giá</Tag>;
    }
  };

  const isSavedOutOfLimits = savedResult && savedResult.status !== 'WithinLimits';

  return (
    <>
    <Modal
      title={
        <Space>
          <ExperimentOutlined style={{ color: '#1890ff', fontSize: 20 }} />
          <span>
            {savedResult
              ? 'Kết quả đánh giá chất lượng nước'
              : taskType === 'Cleaning'
                ? 'Đo kiểm tra lại công việc xử lý nước'
                : operationalTaskId
                  ? 'Nộp kết quả công việc đo nước'
                  : 'Tạo phiếu kiểm tra chất lượng nước'}
          </span>
        </Space>
      }
      open={visible}
      onOk={savedResult ? onCancel : handleSubmit}
      onCancel={() => { if (!submitLock.current && !confirmation) onCancel(); }}
      afterClose={handleModalAfterClose}
      confirmLoading={submitting}
      cancelButtonProps={{ disabled: submitting || Boolean(confirmation) }}
      okButtonProps={{ disabled: Boolean(confirmation) }}
      closable={!submitting && !confirmation}
      maskClosable={!submitting && !confirmation}
      footer={savedResult ? [
        <Button key="close" type="primary" onClick={onCancel}>
          Đóng
        </Button>,
      ] : undefined}
      okText="Lưu phiếu đo"
      cancelText="Hủy"
      width={620}
      destroyOnClose
    >
      {submitError && !confirmation && <Alert type="error" showIcon message={submitError} style={{ marginBottom: 12 }} />}

      {savedResult ? (
        <div>
          <Descriptions
            bordered
            size="small"
            column={2}
            style={{ marginBottom: 14 }}
          >
            <Descriptions.Item label="Thời điểm đo">
              {dayjs(savedResult.inspectionTime).format('DD/MM/YYYY HH:mm:ss')}
            </Descriptions.Item>
            <Descriptions.Item label="Độ trong">
              {savedResult.isWaterClear === false ? (
                <Tag color="error">Bị đục / Có cặn</Tag>
              ) : (
                <Tag color="success">Trong vắt</Tag>
              )}
            </Descriptions.Item>
            <Descriptions.Item label="Độ pH">
              <Text strong style={{ color: Number(savedResult.phValue) >= 7.2 && Number(savedResult.phValue) <= 7.8 ? '#389e0d' : '#cf1322' }}>
                {Number(savedResult.phValue).toFixed(2)}
              </Text>
            </Descriptions.Item>
            <Descriptions.Item label="Clo tự do">
              <Text strong style={{ color: Number(savedResult.freeChlorineMgL) >= 1.0 && Number(savedResult.freeChlorineMgL) <= 3.0 ? '#389e0d' : '#cf1322' }}>
                {Number(savedResult.freeChlorineMgL).toFixed(2)} mg/L
              </Text>
            </Descriptions.Item>
          </Descriptions>

          <div
            style={{
              padding: 14,
              borderRadius: 8,
              border: `1px solid ${isSavedOutOfLimits ? '#ffccc7' : '#b7eb8f'}`,
              background: isSavedOutOfLimits ? '#fff1f0' : '#f6ffed',
            }}
          >
            <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', flexWrap: 'wrap', gap: 8 }}>
              <Space>
                <MedicineBoxOutlined style={{ fontSize: 18 }} />
                <Text strong>Kết luận & Giải pháp xử lý:</Text>
              </Space>
              {renderStatusBadge(savedResult.status)}
            </div>

            {(!savedResult.chemicalDosages || savedResult.chemicalDosages.length === 0) && (
              <Paragraph
                style={{
                  marginTop: 10,
                  marginBottom: 0,
                  fontSize: 13.5,
                  color: isSavedOutOfLimits ? '#cf1322' : '#262626',
                }}
              >
                {savedResult.recommendation}
              </Paragraph>
            )}

            <ChemicalDosagePlan dosages={savedResult.chemicalDosages} />

            {!isSavedOutOfLimits && savedResult.threeDayTrendDetected && (
              <Alert
                type="warning"
                showIcon
                style={{ marginTop: 12 }}
                title="Phát hiện xu hướng chất lượng nước đi xuống 3 ngày gần nhất"
                description={
                  <div style={{ display: 'flex', flexDirection: 'column', gap: 6 }}>
                    <span>{savedResult.threeDayTrendSummary}</span>
                    {savedResult.trendSuggestedChemicals?.length > 0 && (
                      <div>
                        <Text strong style={{ fontSize: 12 }}>
                          Hóa chất tham khảo:{' '}
                        </Text>
                        <Space size={[4, 4]} wrap>
                          {savedResult.trendSuggestedChemicals.map((chem, idx) => (
                            <Tag color="geekblue" key={`saved-trend-chem-${idx}`}>{chem}</Tag>
                          ))}
                        </Space>
                      </div>
                    )}
                    {savedResult.generatedNextDayDutyDate && (
                      <Text type="secondary" style={{ fontSize: 12 }}>
                        Chỉ số vẫn trong ngưỡng an toàn → Đã tạo Lịch trực bể phòng ngừa ngày{' '}
                        {dayjs(savedResult.generatedNextDayDutyDate).format('DD/MM/YYYY')} chờ Admin phân công.
                      </Text>
                    )}
                  </div>
                }
              />
            )}
          </div>
        </div>
      ) : (
        <Form
          form={form}
          disabled={submitting || Boolean(confirmation)}
          layout="vertical"
          initialValues={{
            inspectionTime: dayjs(),
            phValue: 7.4,
            freeChlorineMgL: 2.0,
            isWaterClear: true,
          }}
        >
          <div style={{ display: 'grid', gridTemplateColumns: '1fr 1fr', gap: '16px' }}>
            <Form.Item label="Thời điểm đo">
              <Input
                prefix={<ClockCircleOutlined style={{ color: '#1890ff' }} />}
                value={currentTime.format('DD/MM/YYYY HH:mm:ss')}
                disabled
                style={{
                  backgroundColor: '#f5f5f5',
                  color: '#1f2937',
                  fontWeight: 600,
                  cursor: 'not-allowed',
                }}
              />
            </Form.Item>

            <Form.Item
              name="isWaterClear"
              label="Độ trong của nước"
              rules={[{ required: true, message: 'Vui lòng chọn tình trạng nước' }]}
            >
              <Radio.Group style={{ width: '100%' }}>
                <Radio.Button value={true} style={{ width: '50%', textAlign: 'center' }}>
                  Trong vắt
                </Radio.Button>
                <Radio.Button value={false} style={{ width: '50%', textAlign: 'center' }}>
                  Bị đục / Có cặn
                </Radio.Button>
              </Radio.Group>
            </Form.Item>
          </div>

          <div style={{ display: 'grid', gridTemplateColumns: '1fr 1fr', gap: '16px' }}>
            <Form.Item
              name="phValue"
              label={
                <span>
                  Độ pH <Text type="secondary">(Chuẩn: 7.20 – 7.80)</Text>
                </span>
              }
              rules={[
                { required: true, message: 'Vui lòng nhập chỉ số pH' },
                { type: 'number', min: 0, max: 14, message: 'pH từ 0 đến 14' },
              ]}
            >
              <InputNumber
                step={0.1}
                precision={2}
                style={{ width: '100%' }}
                placeholder="VD: 7.4"
              />
            </Form.Item>

            <Form.Item
              name="freeChlorineMgL"
              label={
                <span>
                  Clo tự do (mg/L) <Text type="secondary">(Chuẩn: 1.00 – 3.00)</Text>
                </span>
              }
              rules={[
                { required: true, message: 'Vui lòng nhập nồng độ Clo tự do' },
                { type: 'number', min: 0, max: 20, message: 'Clo từ 0 đến 20 mg/L' },
              ]}
            >
              <InputNumber
                step={0.1}
                precision={2}
                style={{ width: '100%' }}
                placeholder="VD: 1.8"
              />
            </Form.Item>
          </div>

          <Form.Item name="notes" label="Ghi chú thêm">
            <Input.TextArea
              rows={2}
              maxLength={500}
              showCount
              placeholder="Ghi chú về tình hình thời tiết, lượng khách trong hồ, vị trí lấy mẫu..."
            />
          </Form.Item>
        </Form>
      )}
    </Modal>
    <Modal
      title="Xác nhận thực hiện công việc"
      open={Boolean(confirmation)}
      onOk={() => confirmation && executeSubmit(confirmation.payload)}
      onCancel={() => { if (!submitLock.current) setConfirmation(null); }}
      confirmLoading={submitting}
      cancelButtonProps={{ disabled: submitting }}
      closable={!submitting}
      maskClosable={!submitting}
      autoFocusButton={null}
      okText="Xác nhận & Lưu phiếu đo"
      cancelText="Kiểm tra lại"
    >
      {confirmation && <>
        <Alert type="warning" showIcon message="Admin xác nhận thực hiện công việc" description={
          <div>
            <div>Công việc: {confirmation.task.taskType === 'Cleaning' ? 'Đo kiểm tra lại xử lý nước' : 'Đo chất lượng nước'} ngày {dayjs(confirmation.task.dutyDate).format('DD/MM/YYYY')}.</div>
            <div>Người được phân công: {confirmation.task.assignedEmployeeName || 'Chưa phân công'} (giữ nguyên).</div>
            <div>Người thực hiện được ghi nhận: {confirmation.task.performerName} (Admin đang đăng nhập).</div>
          </div>
        } />
        <Descriptions size="small" column={1}>
          <Descriptions.Item label="Thời điểm đo">{dayjs(confirmation.payload.inspectionTime).format('DD/MM/YYYY HH:mm:ss')}</Descriptions.Item>
          <Descriptions.Item label="pH">{confirmation.payload.phValue}</Descriptions.Item>
          <Descriptions.Item label="Clo tự do">{confirmation.payload.freeChlorineMgL} mg/L</Descriptions.Item>
          <Descriptions.Item label="Độ trong">{confirmation.payload.isWaterClear ? 'Trong vắt' : 'Bị đục / Có cặn'}</Descriptions.Item>
          <Descriptions.Item label="Ghi chú">{confirmation.payload.notes || 'Không có'}</Descriptions.Item>
        </Descriptions>
      </>}
      {submitError && <Alert type="error" showIcon message={submitError} />}
    </Modal>
    </>
  );
}
