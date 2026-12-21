-- Read-only evidence after folders 01-05.
DO $$ BEGIN
  IF current_database() <> 'smartpool_test'
     AND current_database() !~ '^smartpool_test_[a-f0-9]{32}$' THEN
    RAISE EXCEPTION 'Use isolated smartpool_test database only';
  END IF;
END $$;

SELECT w.id, w.severity_level, w.status, w.verified_by, w.verified_at,
       w.incident_id, count(i.id) AS incident_count
FROM smart_pool.warnings w LEFT JOIN smart_pool.incidents i ON i.warning_id = w.id
WHERE w.id IN ('6d510000-0000-4000-8000-000000000001'::uuid, '6d510000-0000-4000-8000-000000000002'::uuid, '6d510000-0000-4000-8000-000000000003'::uuid, '6d510000-0000-4000-8000-000000000004'::uuid, '6d510000-0000-4000-8000-000000000005'::uuid, '6d510000-0000-4000-8000-000000000006'::uuid, '6d510000-0000-4000-8000-000000000007'::uuid)
GROUP BY w.id ORDER BY w.id;

SELECT i.id, i.warning_id, i.camera_id, i.location, i.severity_level, i.status,
       i.reported_by, i.image_incidents, i.incident_time,
       (i.image_incidents = w.image_url) AS image_matches,
       (i.incident_time = w.warning_time) AS time_matches,
       (i.reported_by = w.verified_by) AS handler_matches
FROM smart_pool.incidents i JOIN smart_pool.warnings w ON w.id = i.warning_id
WHERE w.id IN ('6d510000-0000-4000-8000-000000000001'::uuid, '6d510000-0000-4000-8000-000000000002'::uuid, '6d510000-0000-4000-8000-000000000003'::uuid, '6d510000-0000-4000-8000-000000000004'::uuid, '6d510000-0000-4000-8000-000000000005'::uuid, '6d510000-0000-4000-8000-000000000006'::uuid, '6d510000-0000-4000-8000-000000000007'::uuid);
