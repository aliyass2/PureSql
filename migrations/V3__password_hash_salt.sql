BEGIN;

ALTER TABLE users
    ADD COLUMN password_hash text NOT NULL DEFAULT '',
    ADD COLUMN password_salt text NOT NULL DEFAULT '';

UPDATE users
SET
    password_hash = password,
    password_salt = ''
WHERE password IS NOT NULL;

ALTER TABLE users DROP COLUMN password;

ALTER TABLE users
    ALTER COLUMN password_hash DROP DEFAULT,
    ALTER COLUMN password_salt DROP DEFAULT;

COMMIT;
