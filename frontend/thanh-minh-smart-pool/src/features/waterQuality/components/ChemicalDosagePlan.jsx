import { Space, Tag, Typography } from 'antd';

const { Text } = Typography;

const formatQuantity = (amount, unit = 'g') => {
  const numeric = Number(amount);
  if (!Number.isFinite(numeric)) return '';
  const rounded = Math.round(numeric);
  const baseText = `${rounded.toLocaleString('en-US')} ${unit}`;
  if (rounded >= 1000) {
    const largerUnit = unit === 'mL' ? 'L' : 'kg';
    const converted = Number((rounded / 1000).toFixed(2));
    return `${baseText} (${converted} ${largerUnit})`;
  }
  return baseText;
};

export default function ChemicalDosagePlan({ dosages }) {
  if (!Array.isArray(dosages) || dosages.length === 0) return null;

  return (
    <div
      style={{
        marginTop: 10,
        padding: 10,
        borderRadius: 6,
        background: '#ffffff',
        border: '1px solid #d6e4ff',
      }}
    >
      <Text strong style={{ display: 'block', marginBottom: 8, fontSize: 12, color: '#1d39c4' }}>
        Giải pháp châm hóa chất:
      </Text>

      <div style={{ display: 'flex', flexDirection: 'column', gap: 8 }}>
        {dosages.map((item, idx) => (
          <div
            key={`${item.chemicalName}-${idx}`}
            style={{
              padding: '8px 10px',
              borderRadius: 6,
              background: '#f8fafc',
              border: '1px solid #e2e8f0',
            }}
          >
            <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', flexWrap: 'wrap', gap: 6 }}>
              <Space size={6} wrap>
                <Tag color="geekblue" style={{ margin: 0, fontWeight: 600 }}>
                  {item.chemicalName}
                </Tag>
                <Text style={{ fontSize: 12 }}>{item.purpose}</Text>
              </Space>
              <Text strong style={{ fontSize: 13, color: '#cf1322' }}>
                Châm: {formatQuantity(item.totalAmount, item.unit)}
              </Text>
            </div>
            {item.applicationNote && (
              <div style={{ marginTop: 4 }}>
                <Text type="secondary" style={{ fontSize: 12 }}>
                  Cách thực hiện: {item.applicationNote}
                </Text>
              </div>
            )}
          </div>
        ))}
      </div>
    </div>
  );
}
