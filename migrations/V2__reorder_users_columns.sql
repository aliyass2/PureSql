BEGIN;

LOCK TABLE users IN ACCESS EXCLUSIVE MODE;

ALTER TABLE users RENAME TO users_old;

CREATE TABLE users
(
    email text NOT NULL,
    password text NOT NULL,
    username text NOT NULL,
    full_name text NOT NULL,
    location text NULL,

    id uuid PRIMARY KEY,
    created_by_id uuid NULL,
    created_at timestamptz NOT NULL,
    updated_by_id uuid NULL,
    updated_at timestamptz NULL,
    deleted_by_id uuid NULL,
    deleted_at timestamptz NULL
);

INSERT INTO users
(
    email, password, username, full_name, location,
    id, created_by_id, created_at, updated_by_id, updated_at, deleted_by_id, deleted_at
)
SELECT
    email, password, username, full_name, location,
    id, created_by_id, created_at, updated_by_id, updated_at, deleted_by_id, deleted_at
FROM users_old;

DROP TABLE users_old;

CREATE UNIQUE INDEX ux_users_email ON users (lower(email));
CREATE UNIQUE INDEX ux_users_username ON users (lower(username));

COMMIT;
