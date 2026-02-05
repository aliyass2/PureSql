ALTER TABLE users
    ADD COLUMN IF NOT EXISTS email_verified_at timestamptz NULL,
    ADD COLUMN IF NOT EXISTS failed_login_count integer NOT NULL DEFAULT 0,
    ADD COLUMN IF NOT EXISTS lockout_until timestamptz NULL;
