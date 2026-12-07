import { useState, useCallback, useEffect, useRef } from 'react';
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
} from 'antd';
import {
  ExperimentOutlined,
  CheckCircleOutlined,
  WarningOutlined,
  CloseCircleOutlined,
  MedicineBoxOutlined,
  ClockCircleOutlined,
} from '@ant-design/icons';
import dayjs from 'dayjs';
import { waterQualityService } from '../services/waterQualityService';

const { Text, Paragraph } = Typography;

const DEFAULT_PREVIEW = {
  status: 'WithinLimits',
  recommendation: 'Chất lượng nước đạt chuẩn (pH: 7.40, Clo: 2.00 mg/L). Duy trì lọc tuần hoàn và đo định kỳ.',
  findings: [],
  suggestedChemicals: [],
};

export default function CreateWaterQualityLogModal({ visible, onCancel, onSuccess, operationalTaskId, taskType, adminTaskExecution = null }) {
  const [form] = Form.useForm();
  const [submitting, setSubmitting] = useState(false);
  const [preview, setPreview] = useState(DEFAULT_PREVIEW);
  const [currentTime, setCurrentTime] = useState(() => dayjs());
  const [confirmation, setConfirmation] = useState(null);
  const [submitError, setSubmitError] = useState(null);
  const submitLock = useRef(false);
  const [executionContext] = useState(adminTaskExecution);

  // Đồng hồ thời gian thực tự động nhảy giây khi mở modal
  useEffect(() => {
    if (!visible) return;
    const interval = setInterval(() => setCurrentTime(dayjs()), 1000);
    return () => clearInterval(interval);
  }, [visible]);

  // Live evaluation based on values
  const handleValuesChange = useCallback((changedValues, allValues) => {
    const ph = allValues.phValue;
    const cl = allValues.freeChlorineMgL;
    const isClear = allValues.isWaterClear;

    if (ph !== undefined && ph !== null && cl !== undefined && cl !== null && ph >= 0 && cl >= 0) {
      waterQualityService
        .previewEvaluation({
          phValue: Number(ph),
          freeChlorineMgL: Number(cl),
          isWaterClear: isClear,
        })
        .then((res) => setPreview(res))
        .catch(() => setPreview(null));
    } else {
      setPreview(null);
    }
  }, []);

  const handleModalAfterClose = () => {
    form.resetFields();
    setPreview(DEFAULT_PREVIEW);
    setConfirmation(null);
    setSubmitError(null);
  };

  const executeSubmit = async (payload) => {
    if (submitLock.current) return;
    submitLock.current = true;
    setSubmitting(true);
    setSubmitError(null);
    try {
      const res = await waterQualityService.createLog(payload);
      message.success('Đã ghi nhận phiếu đo chất lượng nước thành công!');

      if (res.status === 'Danger') {
        message.error(
          'CHÚ Ý: Chỉ số đo ở mức NGUY HIỂM! Hệ thống đã gửi cảnh báo tới Ban quản trị và kích hoạt xử lý chất lượng nước ngay trong ngày hôm nay.',
        );
      } else if (res.status === 'Warning') {
        message.warning(
          'Chỉ số đo ở mức CẢNH BÁO! Hệ thống đã kích hoạt công việc Xử lý chất lượng nước ngay trong ngày hôm nay.',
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
      onSuccess(res);
      onCancel();
    } catch (error) {
      setSubmitError(error?.response?.data?.message || 'Có lỗi xảy ra khi lưu phiếu đo. Dữ liệu đã nhập vẫn được giữ.');
    } finally {
      submitLock.current = false;
      setSubmitting(false);
    }
  };

  const handleSubmit = async () => {
    if (submitLock.current || confirmation) return;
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
        return (
          <Tag color="warning" icon={<WarningOutlined />}>
            CẢNH BÁO LỆCH CHUẨN
          </Tag>
        );
      case 'Danger':
        return (
          <Tag color="error" icon={<CloseCircleOutlined />}>
            NGUY HIỂM — CẦN XỬ LÝ GẤP
          </Tag>
        );
      default:
        return <Tag>Chưa đánh giá</Tag>;
    }
  };

  return (
    <>
    <Modal
      title={
        <Space>
          <ExperimentOutlined style={{ color: '#1890ff', fontSize: 20 }} />
          <span>{taskType === 'Cleaning' ? 'Đo kiểm tra lại công việc xử lý nước' : operationalTaskId ? 'Nộp kết quả công việc đo nước' : 'Tạo phiếu kiểm tra chất lượng nước'}</span>
        </Space>
      }
      open={visible}
      onOk={handleSubmit}
      onCancel={() => { if (!submitLock.current && !confirmation) onCancel(); }}
      afterClose={handleModalAfterClose}
      confirmLoading={submitting}
      cancelButtonProps={{ disabled: submitting || Boolean(confirmation) }}
      okButtonProps={{ disabled: Boolean(confirmation) }}
      closable={!submitting && !confirmation}
      maskClosable={!submitting && !confirmation}
      okText="Lưu phiếu đo"
      cancelText="Hủy"
      width={680}
      destroyOnClose
    >
      {submitError && !confirmation && <Alert type="error" showIcon message={submitError} />}
      <Form
        form={form}
        disabled={submitting || Boolean(confirmation)}
        layout="vertical"
        onValuesChange={handleValuesChange}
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

        {/* Live System Chemical & Health Evaluation Card */}
        {preview && (
          <div
            style={{
              marginTop: 8,
              marginBottom: 16,
              padding: 14,
              borderRadius: 8,
              border: `1px solid ${
                preview.status === 'Danger'
                  ? '#ffccc7'
                  : preview.status === 'Warning'
                  ? '#ffe58f'
                  : '#b7eb8f'
              }`,
              background:
                preview.status === 'Danger'
                  ? '#fff1f0'
                  : preview.status === 'Warning'
                  ? '#fffbe6'
                  : '#f6ffed',
            }}
          >
            <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center' }}>
              <Space>
                <MedicineBoxOutlined style={{ fontSize: 18 }} />
                <Text strong>Đánh giá & Gợi ý châm hóa chất tức thì:</Text>
              </Space>
              {renderStatusBadge(preview.status)}
            </div>

            {preview.findings && preview.findings.length > 0 && (
              <div style={{ marginTop: 8 }}>
                <Text type="secondary" style={{ fontSize: 12 }}>
                  Phát hiện:
                </Text>
                <Space size={[0, 4]} wrap style={{ marginLeft: 8 }}>
                  {preview.findings.map((finding, idx) => (
                    <Tag color="volcano" key={idx}>
                      {finding}
                    </Tag>
                  ))}
                </Space>
              </div>
            )}

            {preview.suggestedChemicals && preview.suggestedChemicals.length > 0 && (
              <div style={{ marginTop: 8 }}>
                <Text type="secondary" style={{ fontSize: 12 }}>
                  Hóa chất đề xuất:
                </Text>
                <Space size={[0, 4]} wrap style={{ marginLeft: 8 }}>
                  {preview.suggestedChemicals.map((chem, idx) => (
                    <Tag color="geekblue" key={idx} style={{ fontWeight: 600 }}>
                      {chem}
                    </Tag>
                  ))}
                </Space>
              </div>
            )}

            <Paragraph
              style={{
                marginTop: 8,
                marginBottom: 0,
                fontSize: 13,
                color: preview.status === 'Danger' ? '#cf1322' : '#262626',
              }}
            >
              {preview.recommendation}
            </Paragraph>

            {preview.threeDayTrendDetected && (
              <Alert
                type={preview.status === 'WithinLimits' ? 'warning' : 'error'}
                showIcon
                style={{ marginTop: 12 }}
                title={
                  preview.status === 'WithinLimits'
                    ? 'Phát hiện xu hướng chất lượng nước đi xuống 3 ngày gần nhất'
                    : 'Chất lượng nước đi xuống 3 ngày và đã vượt ngưỡng an toàn'
                }
                description={
                  <div style={{ display: 'flex', flexDirection: 'column', gap: 6 }}>
                    <span>{preview.threeDayTrendSummary}</span>
                    {preview.trendSuggestedChemicals?.length > 0 && (
                      <div>
                        <Text strong style={{ fontSize: 12 }}>
                          {preview.status === 'WithinLimits'
                            ? 'Hóa chất đề xuất cho lịch trực bể ngày mai: '
                            : 'Hóa chất đề xuất xử lý ngay hôm nay: '}
                        </Text>
                        <Space size={[4, 4]} wrap>
                          {preview.trendSuggestedChemicals.map((chem, idx) => (
                            <Tag color="geekblue" key={`trend-chem-${idx}`}>{chem}</Tag>
                          ))}
                        </Space>
                      </div>
                    )}
                    <Text type={preview.status === 'WithinLimits' ? 'secondary' : 'danger'} style={{ fontSize: 12 }}>
                      {preview.status === 'WithinLimits'
                        ? 'Chỉ số vẫn trong ngưỡng an toàn. Khi lưu phiếu, hệ thống sẽ tự tạo Lịch trực bể ngày mai (chờ Admin phân công) kèm nội dung kiểm tra đề xuất.'
                        : 'Chỉ số đã vượt ngưỡng an toàn. Khi lưu phiếu, hệ thống sẽ kích hoạt xử lý chất lượng nước ngay trong ngày hôm nay (không đẩy sang ngày mai).'}
                    </Text>
                  </div>
                }
              />
            )}
          </div>
        )}

        <Form.Item name="notes" label="Ghi chú thêm">
          <Input.TextArea
            rows={2}
            maxLength={500}
            showCount
            placeholder="Ghi chú về tình hình thời tiết, lượng khách trong hồ, vị trí lấy mẫu..."
          />
        </Form.Item>
      </Form>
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
