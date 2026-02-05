CREATE EXTENSION IF NOT EXISTS "pgcrypto";

CREATE TABLE IF NOT EXISTS users
(
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),

    created_by_id uuid NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_by_id uuid NULL,
    updated_at timestamptz NULL,
    deleted_by_id uuid NULL,
    deleted_at timestamptz NULL,

    email text NOT NULL,
    password text NOT NULL,
    username text NOT NULL,
    full_name text NOT NULL,
    location text NULL
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_users_email ON users (lower(email));
CREATE UNIQUE INDEX IF NOT EXISTS ux_users_username ON users (lower(username));
