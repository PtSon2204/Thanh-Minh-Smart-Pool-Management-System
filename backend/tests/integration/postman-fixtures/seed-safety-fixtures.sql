-- Run AFTER migrations on isolated test DB. Fails on existing fixture IDs; reset explicitly before rerun.
BEGIN;
DO $$ BEGIN
  IF current_database() <> 'smartpool_test'
     AND current_database() !~ '^smartpool_test_[a-f0-9]{32}$' THEN
    RAISE EXCEPTION 'Use isolated smartpool_test database only';
  END IF;
END $$;

INSERT INTO smart_pool.equipments
  (id, name, category, location, status, is_deleted, created_at, updated_at)
VALUES ('6d500000-0000-4000-8000-000000000001', 'Postman Safety Camera', 'Camera', 'Postman Safety Area', 'Active', false, NOW(), NOW())
ON CONFLICT (id) DO NOTHING;

INSERT INTO smart_pool.warnings
  (id, cam_id, warning_time, image_url, severity_level, confidence, status,
   created_at, updated_at, risk_episode, track_id, snapshot_status, snapshot_attempts, box)
VALUES ('6d510000-0000-4000-8000-000000000001', '6d500000-0000-4000-8000-000000000001', NOW(), 'https://example.test/postman-safety-fixture.jpg',
  'WARNING', 0.90, 'PENDING', NOW(), NOW(), NULL, 'PM-readAlertId', 'COMPLETED', 0,
  ARRAY[0.1,0.1,0.3,0.5]::double precision[]);

INSERT INTO smart_pool.warnings
  (id, cam_id, warning_time, image_url, severity_level, confidence, status,
   created_at, updated_at, risk_episode, track_id, snapshot_status, snapshot_attempts, box)
VALUES ('6d510000-0000-4000-8000-000000000002', '6d500000-0000-4000-8000-000000000001', NOW(), 'https://example.test/postman-safety-fixture.jpg',
  'WARNING', 0.90, 'PENDING', NOW(), NOW(), NULL, 'PM-warningAckId', 'COMPLETED', 0,
  ARRAY[0.1,0.1,0.3,0.5]::double precision[]);

INSERT INTO smart_pool.warnings
  (id, cam_id, warning_time, image_url, severity_level, confidence, status,
   created_at, updated_at, risk_episode, track_id, snapshot_status, snapshot_attempts, box)
VALUES ('6d510000-0000-4000-8000-000000000003', '6d500000-0000-4000-8000-000000000001', NOW(), 'https://example.test/postman-safety-fixture.jpg',
  'CRITICAL', 0.90, 'PENDING', NOW(), NOW(), NULL, 'PM-criticalAckId', 'COMPLETED', 0,
  ARRAY[0.1,0.1,0.3,0.5]::double precision[]);

INSERT INTO smart_pool.warnings
  (id, cam_id, warning_time, image_url, severity_level, confidence, status,
   created_at, updated_at, risk_episode, track_id, snapshot_status, snapshot_attempts, box)
VALUES ('6d510000-0000-4000-8000-000000000004', '6d500000-0000-4000-8000-000000000001', NOW(), 'https://example.test/postman-safety-fixture.jpg',
  'CRITICAL', 0.90, 'PENDING', NOW(), NOW(), NULL, 'PM-cancelAlertId', 'COMPLETED', 0,
  ARRAY[0.1,0.1,0.3,0.5]::double precision[]);

INSERT INTO smart_pool.warnings
  (id, cam_id, warning_time, image_url, severity_level, confidence, status,
   created_at, updated_at, risk_episode, track_id, snapshot_status, snapshot_attempts, box)
VALUES ('6d510000-0000-4000-8000-000000000005', '6d500000-0000-4000-8000-000000000001', NOW(), 'https://example.test/postman-safety-fixture.jpg',
  'WARNING', 0.90, 'PENDING', NOW(), NOW(), NULL, 'PM-missingSeverityId', 'COMPLETED', 0,
  ARRAY[0.1,0.1,0.3,0.5]::double precision[]);

INSERT INTO smart_pool.warnings
  (id, cam_id, warning_time, image_url, severity_level, confidence, status,
   created_at, updated_at, risk_episode, track_id, snapshot_status, snapshot_attempts, box)
VALUES ('6d510000-0000-4000-8000-000000000006', '6d500000-0000-4000-8000-000000000001', NOW(), 'https://example.test/postman-safety-fixture.jpg',
  'WARNING', 0.90, 'PENDING', NOW(), NOW(), NULL, 'PM-invalidSeverityId', 'COMPLETED', 0,
  ARRAY[0.1,0.1,0.3,0.5]::double precision[]);

INSERT INTO smart_pool.warnings
  (id, cam_id, warning_time, image_url, severity_level, confidence, status,
   created_at, updated_at, risk_episode, track_id, snapshot_status, snapshot_attempts, box)
VALUES ('6d510000-0000-4000-8000-000000000007', '6d500000-0000-4000-8000-000000000001', NOW(), 'https://example.test/postman-safety-fixture.jpg',
  'CRITICAL', 0.90, 'PENDING', NOW(), NOW(), NULL, 'PM-staleSeverityId', 'COMPLETED', 0,
  ARRAY[0.1,0.1,0.3,0.5]::double precision[]);
COMMIT;
