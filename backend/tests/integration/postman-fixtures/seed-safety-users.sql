-- LOCAL TEST ONLY. Run after migrations in pgAdmin Query Tool on the test database.
-- Creates three API test accounts. Does not reset passwords of existing accounts.
-- Shared fixture password: SmartPool@Test123
BEGIN;

DO $$ BEGIN
  IF current_database() <> 'smartpool_test'
     AND current_database() !~ '^smartpool_test_[a-f0-9]{32}$' THEN
    RAISE EXCEPTION 'Use isolated smartpool_test database only';
  END IF;
END $$;

CREATE EXTENSION IF NOT EXISTS pgcrypto;

DO $$
DECLARE
  account record;
  selected_role uuid;
BEGIN
  FOR account IN
    SELECT * FROM (VALUES
      ('6d530000-0000-4000-8000-000000000001'::uuid,
       '6d540000-0000-4000-8000-000000000001'::uuid,
       'ADMIN', 'pm_admin', 'Postman Admin'),
      ('6d530000-0000-4000-8000-000000000002'::uuid,
       '6d540000-0000-4000-8000-000000000002'::uuid,
       'LIFEGUARD', 'pm_lifeguard', 'Postman Lifeguard'),
      ('6d530000-0000-4000-8000-000000000003'::uuid,
       '6d540000-0000-4000-8000-000000000003'::uuid,
       'SALES', 'pm_sales', 'Postman Sales')
    ) AS fixtures(role_id, user_id, role_name, username, full_name)
  LOOP
    selected_role := NULL;
    SELECT id INTO selected_role FROM smart_pool.roles
    WHERE upper(name) = account.role_name AND is_deleted IS NOT TRUE
    ORDER BY id LIMIT 1;

    IF selected_role IS NULL THEN
      INSERT INTO smart_pool.roles
        (id, name, permissions, is_deleted, created_at, updated_at)
      VALUES (account.role_id, account.role_name, '{}'::jsonb, false, NOW(), NOW())
      RETURNING id INTO selected_role;
    END IF;

    IF EXISTS (SELECT 1 FROM smart_pool.users
               WHERE lower(username) = account.username AND id <> account.user_id) THEN
      RAISE EXCEPTION 'Username % already belongs to another account; no changes committed', account.username;
    END IF;
    IF EXISTS (SELECT 1 FROM smart_pool.users
               WHERE id = account.user_id AND
                 (username IS DISTINCT FROM account.username OR role_id IS DISTINCT FROM selected_role)) THEN
      RAISE EXCEPTION 'Fixture ID collision for %; no changes committed', account.username;
    END IF;

    INSERT INTO smart_pool.users
      (id, role_id, username, password_hash, status, is_deleted,
       must_change_password, temporary_password_expires_at_utc, created_at, updated_at)
    VALUES
      (account.user_id, selected_role, account.username,
       crypt('SmartPool@Test123', gen_salt('bf', 10)), 'Active', false,
       false, NULL, NOW(), NOW())
    ON CONFLICT (id) DO NOTHING;

    INSERT INTO smart_pool.user_profiles (user_id, full_name, updated_at)
    VALUES (account.user_id, account.full_name, NOW())
    ON CONFLICT (user_id) DO NOTHING;
  END LOOP;
END $$;

COMMIT;

-- Expected: three Active accounts, each with its expected role; password_matches=true.
SELECT u.username, r.name AS role, u.status, u.is_deleted, u.must_change_password,
       (crypt('SmartPool@Test123', u.password_hash) = u.password_hash) AS password_matches
FROM smart_pool.users u JOIN smart_pool.roles r ON r.id = u.role_id
WHERE u.id IN ('6d540000-0000-4000-8000-000000000001'::uuid,
               '6d540000-0000-4000-8000-000000000002'::uuid,
               '6d540000-0000-4000-8000-000000000003'::uuid)
ORDER BY u.username;
