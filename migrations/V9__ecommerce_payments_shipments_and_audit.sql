CREATE TABLE IF NOT EXISTS payments
(
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    order_id uuid NOT NULL REFERENCES orders (id) ON DELETE CASCADE,
    provider text NOT NULL,
    provider_payment_id text NOT NULL,
    status text NOT NULL,
    amount numeric(12,2) NOT NULL CHECK (amount >= 0),
    currency char(3) NOT NULL DEFAULT 'USD',
    raw_payload jsonb NULL,
    failure_reason text NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NULL,
    paid_at timestamptz NULL,

    CONSTRAINT ck_payments_status
        CHECK (status IN (
            'pending',
            'requires_action',
            'authorized',
            'captured',
            'failed',
            'partially_refunded',
            'refunded',
            'canceled'))
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_payments_provider_payment
    ON payments (lower(provider), provider_payment_id);
CREATE INDEX IF NOT EXISTS ix_payments_order_id ON payments (order_id);
CREATE INDEX IF NOT EXISTS ix_payments_status ON payments (status);

CREATE TABLE IF NOT EXISTS shipments
(
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    order_id uuid NOT NULL REFERENCES orders (id) ON DELETE CASCADE,
    carrier text NOT NULL,
    service text NULL,
    tracking_number text NULL,
    status text NOT NULL DEFAULT 'pending',
    shipped_at timestamptz NULL,
    delivered_at timestamptz NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NULL,

    CONSTRAINT ck_shipments_status
        CHECK (status IN ('pending', 'shipped', 'in_transit', 'delivered', 'returned', 'lost'))
);

CREATE INDEX IF NOT EXISTS ix_shipments_order_id ON shipments (order_id);
CREATE INDEX IF NOT EXISTS ix_shipments_tracking_number ON shipments (tracking_number);

CREATE TABLE IF NOT EXISTS order_status_history
(
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    order_id uuid NOT NULL REFERENCES orders (id) ON DELETE CASCADE,
    from_status text NULL,
    to_status text NOT NULL,
    reason text NULL,
    changed_by_id uuid NULL REFERENCES users (id),
    created_at timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX IF NOT EXISTS ix_order_status_history_order_id ON order_status_history (order_id);
CREATE INDEX IF NOT EXISTS ix_order_status_history_created_at ON order_status_history (created_at);

CREATE TABLE IF NOT EXISTS payment_webhook_events
(
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    provider text NOT NULL,
    event_id text NOT NULL,
    event_type text NOT NULL,
    payload jsonb NOT NULL,
    received_at timestamptz NOT NULL DEFAULT now(),
    processed_at timestamptz NULL,
    processing_status text NOT NULL DEFAULT 'received',
    error text NULL,

    CONSTRAINT ck_payment_webhook_events_status
        CHECK (processing_status IN ('received', 'processed', 'ignored', 'failed'))
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_payment_webhook_events_provider_event
    ON payment_webhook_events (lower(provider), event_id);
CREATE INDEX IF NOT EXISTS ix_payment_webhook_events_status
    ON payment_webhook_events (processing_status, received_at);
