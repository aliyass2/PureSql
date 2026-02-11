CREATE TABLE IF NOT EXISTS addresses
(
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    user_id uuid NOT NULL REFERENCES users (id) ON DELETE CASCADE,
    label text NULL,
    full_name text NOT NULL,
    phone text NULL,
    line1 text NOT NULL,
    line2 text NULL,
    city text NOT NULL,
    state text NULL,
    postal_code text NOT NULL,
    country_code text NOT NULL CHECK (char_length(country_code) = 2),
    is_default_shipping boolean NOT NULL DEFAULT false,
    is_default_billing boolean NOT NULL DEFAULT false,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NULL,
    deleted_at timestamptz NULL
);

CREATE INDEX IF NOT EXISTS ix_addresses_user_id ON addresses (user_id) WHERE deleted_at IS NULL;
CREATE UNIQUE INDEX IF NOT EXISTS ux_addresses_default_shipping_per_user
    ON addresses (user_id)
    WHERE is_default_shipping = true AND deleted_at IS NULL;
CREATE UNIQUE INDEX IF NOT EXISTS ux_addresses_default_billing_per_user
    ON addresses (user_id)
    WHERE is_default_billing = true AND deleted_at IS NULL;

CREATE TABLE IF NOT EXISTS carts
(
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    user_id uuid NOT NULL REFERENCES users (id) ON DELETE CASCADE,
    status text NOT NULL DEFAULT 'active',
    currency char(3) NOT NULL DEFAULT 'USD',
    converted_to_order_id uuid NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NULL,

    CONSTRAINT ck_carts_status CHECK (status IN ('active', 'converted', 'abandoned'))
);

CREATE INDEX IF NOT EXISTS ix_carts_user_id ON carts (user_id);
CREATE UNIQUE INDEX IF NOT EXISTS ux_carts_active_per_user
    ON carts (user_id)
    WHERE status = 'active';

CREATE TABLE IF NOT EXISTS cart_items
(
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    cart_id uuid NOT NULL REFERENCES carts (id) ON DELETE CASCADE,
    variant_id uuid NOT NULL REFERENCES product_variants (id),
    quantity integer NOT NULL CHECK (quantity > 0),
    unit_price_snapshot numeric(12,2) NOT NULL CHECK (unit_price_snapshot >= 0),
    currency char(3) NOT NULL DEFAULT 'USD',
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NULL
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_cart_items_cart_variant ON cart_items (cart_id, variant_id);
CREATE INDEX IF NOT EXISTS ix_cart_items_variant_id ON cart_items (variant_id);

CREATE TABLE IF NOT EXISTS orders
(
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    order_number text NOT NULL,
    user_id uuid NOT NULL REFERENCES users (id),
    status text NOT NULL DEFAULT 'pending_payment',
    currency char(3) NOT NULL DEFAULT 'USD',
    subtotal numeric(12,2) NOT NULL DEFAULT 0 CHECK (subtotal >= 0),
    shipping_fee numeric(12,2) NOT NULL DEFAULT 0 CHECK (shipping_fee >= 0),
    tax_total numeric(12,2) NOT NULL DEFAULT 0 CHECK (tax_total >= 0),
    discount_total numeric(12,2) NOT NULL DEFAULT 0 CHECK (discount_total >= 0),
    grand_total numeric(12,2) NOT NULL DEFAULT 0 CHECK (grand_total >= 0),
    shipping_address_snapshot jsonb NOT NULL,
    billing_address_snapshot jsonb NOT NULL,
    note text NULL,
    idempotency_key text NULL,
    placed_at timestamptz NOT NULL DEFAULT now(),
    paid_at timestamptz NULL,
    cancelled_at timestamptz NULL,
    completed_at timestamptz NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NULL,

    CONSTRAINT ck_orders_status
        CHECK (status IN (
            'pending_payment',
            'paid',
            'processing',
            'shipped',
            'delivered',
            'completed',
            'cancelled',
            'return_requested',
            'returned',
            'refunded'))
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_orders_order_number ON orders (order_number);
CREATE UNIQUE INDEX IF NOT EXISTS ux_orders_user_idempotency
    ON orders (user_id, idempotency_key)
    WHERE idempotency_key IS NOT NULL;
CREATE INDEX IF NOT EXISTS ix_orders_user_id ON orders (user_id);
CREATE INDEX IF NOT EXISTS ix_orders_status ON orders (status);

CREATE TABLE IF NOT EXISTS order_items
(
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    order_id uuid NOT NULL REFERENCES orders (id) ON DELETE CASCADE,
    variant_id uuid NULL REFERENCES product_variants (id) ON DELETE SET NULL,
    sku_snapshot text NOT NULL,
    product_name_snapshot text NOT NULL,
    option_values_snapshot jsonb NOT NULL DEFAULT '{}'::jsonb,
    unit_price numeric(12,2) NOT NULL CHECK (unit_price >= 0),
    quantity integer NOT NULL CHECK (quantity > 0),
    line_total numeric(12,2) NOT NULL CHECK (line_total >= 0),
    created_at timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX IF NOT EXISTS ix_order_items_order_id ON order_items (order_id);

DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1
        FROM pg_constraint
        WHERE conname = 'fk_carts_converted_order'
    ) THEN
        ALTER TABLE carts
            ADD CONSTRAINT fk_carts_converted_order
            FOREIGN KEY (converted_to_order_id)
            REFERENCES orders (id)
            ON DELETE SET NULL;
    END IF;
END
$$;
