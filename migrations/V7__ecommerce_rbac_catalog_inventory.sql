CREATE TABLE IF NOT EXISTS roles
(
    id smallserial PRIMARY KEY,
    name text NOT NULL,
    description text NULL,
    created_at timestamptz NOT NULL DEFAULT now()
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_roles_name ON roles (lower(name));

CREATE TABLE IF NOT EXISTS user_roles
(
    user_id uuid NOT NULL REFERENCES users (id) ON DELETE CASCADE,
    role_id smallint NOT NULL REFERENCES roles (id) ON DELETE CASCADE,
    assigned_at timestamptz NOT NULL DEFAULT now(),
    assigned_by_id uuid NULL REFERENCES users (id),
    PRIMARY KEY (user_id, role_id)
);

CREATE INDEX IF NOT EXISTS ix_user_roles_role_id ON user_roles (role_id);

INSERT INTO roles (name, description)
VALUES
    ('admin', 'System administrator'),
    ('customer', 'Default shopper role')
ON CONFLICT DO NOTHING;

INSERT INTO user_roles (user_id, role_id, assigned_at)
SELECT u.id, r.id, now()
FROM users u
INNER JOIN roles r ON lower(r.name) = 'customer'
LEFT JOIN user_roles ur ON ur.user_id = u.id AND ur.role_id = r.id
WHERE ur.user_id IS NULL
  AND u.deleted_at IS NULL;

INSERT INTO user_roles (user_id, role_id, assigned_at)
SELECT u.id, r.id, now()
FROM users u
INNER JOIN roles r ON lower(r.name) = 'admin'
LEFT JOIN user_roles ur ON ur.user_id = u.id AND ur.role_id = r.id
WHERE ur.user_id IS NULL
  AND u.deleted_at IS NULL
  AND lower(u.username) = 'admin';

CREATE TABLE IF NOT EXISTS categories
(
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    name text NOT NULL,
    slug text NOT NULL,
    description text NULL,
    parent_id uuid NULL REFERENCES categories (id) ON DELETE SET NULL,
    sort_order integer NOT NULL DEFAULT 0,
    is_active boolean NOT NULL DEFAULT true,

    created_by_id uuid NULL REFERENCES users (id),
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_by_id uuid NULL REFERENCES users (id),
    updated_at timestamptz NULL,
    deleted_by_id uuid NULL REFERENCES users (id),
    deleted_at timestamptz NULL
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_categories_slug ON categories (lower(slug));
CREATE INDEX IF NOT EXISTS ix_categories_parent_id ON categories (parent_id);
CREATE INDEX IF NOT EXISTS ix_categories_active ON categories (is_active) WHERE deleted_at IS NULL;

CREATE TABLE IF NOT EXISTS products
(
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    slug text NOT NULL,
    name text NOT NULL,
    short_description text NULL,
    description text NULL,
    brand text NULL,
    is_published boolean NOT NULL DEFAULT false,

    created_by_id uuid NULL REFERENCES users (id),
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_by_id uuid NULL REFERENCES users (id),
    updated_at timestamptz NULL,
    deleted_by_id uuid NULL REFERENCES users (id),
    deleted_at timestamptz NULL
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_products_slug ON products (lower(slug));
CREATE INDEX IF NOT EXISTS ix_products_published ON products (is_published) WHERE deleted_at IS NULL;

CREATE TABLE IF NOT EXISTS product_categories
(
    product_id uuid NOT NULL REFERENCES products (id) ON DELETE CASCADE,
    category_id uuid NOT NULL REFERENCES categories (id) ON DELETE CASCADE,
    created_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (product_id, category_id)
);

CREATE INDEX IF NOT EXISTS ix_product_categories_category_id ON product_categories (category_id);

CREATE TABLE IF NOT EXISTS product_variants
(
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    product_id uuid NOT NULL REFERENCES products (id) ON DELETE CASCADE,
    sku text NOT NULL,
    option_values jsonb NOT NULL DEFAULT '{}'::jsonb,
    price numeric(12,2) NOT NULL CHECK (price >= 0),
    compare_at_price numeric(12,2) NULL CHECK (compare_at_price IS NULL OR compare_at_price >= price),
    currency char(3) NOT NULL DEFAULT 'USD',
    weight_grams integer NULL CHECK (weight_grams IS NULL OR weight_grams >= 0),
    is_active boolean NOT NULL DEFAULT true,

    created_by_id uuid NULL REFERENCES users (id),
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_by_id uuid NULL REFERENCES users (id),
    updated_at timestamptz NULL,
    deleted_by_id uuid NULL REFERENCES users (id),
    deleted_at timestamptz NULL
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_product_variants_sku ON product_variants (lower(sku));
CREATE INDEX IF NOT EXISTS ix_product_variants_product_id ON product_variants (product_id);
CREATE INDEX IF NOT EXISTS ix_product_variants_active ON product_variants (is_active) WHERE deleted_at IS NULL;

CREATE TABLE IF NOT EXISTS product_images
(
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    product_id uuid NOT NULL REFERENCES products (id) ON DELETE CASCADE,
    variant_id uuid NULL REFERENCES product_variants (id) ON DELETE CASCADE,
    url text NOT NULL,
    alt_text text NULL,
    sort_order integer NOT NULL DEFAULT 0,
    is_primary boolean NOT NULL DEFAULT false,
    created_at timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX IF NOT EXISTS ix_product_images_product_id ON product_images (product_id);
CREATE INDEX IF NOT EXISTS ix_product_images_variant_id ON product_images (variant_id);
CREATE UNIQUE INDEX IF NOT EXISTS ux_product_images_primary_product
    ON product_images (product_id)
    WHERE is_primary = true AND variant_id IS NULL;
CREATE UNIQUE INDEX IF NOT EXISTS ux_product_images_primary_variant
    ON product_images (variant_id)
    WHERE is_primary = true AND variant_id IS NOT NULL;

CREATE TABLE IF NOT EXISTS inventory_levels
(
    variant_id uuid PRIMARY KEY REFERENCES product_variants (id) ON DELETE CASCADE,
    available_quantity integer NOT NULL DEFAULT 0 CHECK (available_quantity >= 0),
    reserved_quantity integer NOT NULL DEFAULT 0 CHECK (reserved_quantity >= 0),
    updated_at timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE IF NOT EXISTS inventory_transactions
(
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    variant_id uuid NOT NULL REFERENCES product_variants (id) ON DELETE CASCADE,
    transaction_type text NOT NULL,
    quantity_delta integer NOT NULL,
    quantity_before integer NULL CHECK (quantity_before IS NULL OR quantity_before >= 0),
    quantity_after integer NULL CHECK (quantity_after IS NULL OR quantity_after >= 0),
    reason text NULL,
    reference_type text NULL,
    reference_id uuid NULL,
    created_by_id uuid NULL REFERENCES users (id),
    created_at timestamptz NOT NULL DEFAULT now(),

    CONSTRAINT ck_inventory_transactions_type
        CHECK (transaction_type IN ('adjustment', 'reservation', 'release', 'deduction', 'restock'))
);

CREATE INDEX IF NOT EXISTS ix_inventory_transactions_variant_id ON inventory_transactions (variant_id);
CREATE INDEX IF NOT EXISTS ix_inventory_transactions_reference ON inventory_transactions (reference_type, reference_id);
