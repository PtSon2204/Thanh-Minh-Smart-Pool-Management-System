import { Button, Image, Space } from 'antd';
import { DeleteOutlined } from '@ant-design/icons';

export default function EvidenceImageGallery({
  urls = [],
  onRemove = null,
  disabled = false,
  size = 84,
}) {
  if (!Array.isArray(urls) || urls.length === 0) {
    return null;
  }

  return (
    <Image.PreviewGroup>
      <Space size={10} wrap>
        {urls.map((url, idx) => (
          <div
            key={`${url}-${idx}`}
            style={{
              position: 'relative',
              display: 'inline-block',
              borderRadius: 8,
              overflow: 'hidden',
              border: '1px solid #f0f0f0',
              background: '#fafafa',
            }}
          >
            <Image
              width={size}
              height={size}
              src={url}
              alt={`Ảnh chứng minh xử lý nước ${idx + 1}`}
              style={{ objectFit: 'cover', display: 'block' }}
            />
            {typeof onRemove === 'function' && !disabled && (
              <Button
                type="primary"
                danger
                size="small"
                shape="circle"
                icon={<DeleteOutlined style={{ fontSize: 11 }} />}
                onClick={() => onRemove(idx)}
                aria-label={`Xóa ảnh chứng minh ${idx + 1}`}
                style={{
                  position: 'absolute',
                  top: 4,
                  right: 4,
                  width: 22,
                  height: 22,
                  minWidth: 22,
                  padding: 0,
                }}
              />
            )}
          </div>
        ))}
      </Space>
    </Image.PreviewGroup>
  );
}
