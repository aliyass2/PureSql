# Ecommerce API Mockup Design (Built on PureSql)

This document defines a concrete ecommerce extension for the current `puresqls` system.
It is aligned with migrations:
- `migrations/V7__ecommerce_rbac_catalog_inventory.sql`
- `migrations/V8__ecommerce_cart_and_orders.sql`
- `migrations/V9__ecommerce_payments_shipments_and_audit.sql`

## 1) Domain Boundaries
- `identity`: existing users/auth/tokens
- `rbac`: roles and user role assignments
- `catalog`: categories, products, variants, images
- `inventory`: stock levels and stock transactions
- `cart`: active shopping cart and items
- `checkout`: order creation and idempotent confirmation
- `payments`: payment records + webhook idempotency
- `fulfillment`: shipments and order status history

## 2) Entity Model (Mermaid ERD)
```mermaid
erDiagram
    USERS {
      uuid id PK
      text email
      text username
      text password_hash
      text password_salt
      datetime email_verified_at
      datetime deleted_at
    }

    ROLES {
      smallint id PK
      text name
    }

    USER_ROLES {
      uuid user_id FK
      smallint role_id FK
      datetime assigned_at
    }

    CATEGORIES {
      uuid id PK
      text name
      text slug
      uuid parent_id FK
      bool is_active
    }

    PRODUCTS {
      uuid id PK
      text slug
      text name
      text brand
      bool is_published
      datetime deleted_at
    }

    PRODUCT_CATEGORIES {
      uuid product_id FK
      uuid category_id FK
    }

    PRODUCT_VARIANTS {
      uuid id PK
      uuid product_id FK
      text sku
      decimal price
      text currency
      bool is_active
      datetime deleted_at
    }

    PRODUCT_IMAGES {
      uuid id PK
      uuid product_id FK
      uuid variant_id FK
      text url
      bool is_primary
    }

    INVENTORY_LEVELS {
      uuid variant_id PK
      int available_quantity
      int reserved_quantity
    }

    INVENTORY_TRANSACTIONS {
      uuid id PK
      uuid variant_id FK
      text transaction_type
      int quantity_delta
      text reference_type
      uuid reference_id
      datetime created_at
    }

    ADDRESSES {
      uuid id PK
      uuid user_id FK
      text full_name
      text line1
      text city
      text postal_code
      text country_code
      bool is_default_shipping
      bool is_default_billing
      datetime deleted_at
    }

    CARTS {
      uuid id PK
      uuid user_id FK
      text status
      uuid converted_to_order_id FK
    }

    CART_ITEMS {
      uuid id PK
      uuid cart_id FK
      uuid variant_id FK
      int quantity
      decimal unit_price_snapshot
    }

    ORDERS {
      uuid id PK
      text order_number
      uuid user_id FK
      text status
      decimal grand_total
      text idempotency_key
      datetime placed_at
    }

    ORDER_ITEMS {
      uuid id PK
      uuid order_id FK
      uuid variant_id FK
      text sku_snapshot
      decimal unit_price
      int quantity
      decimal line_total
    }

    PAYMENTS {
      uuid id PK
      uuid order_id FK
      text provider
      text provider_payment_id
      text status
      decimal amount
    }

    PAYMENT_WEBHOOK_EVENTS {
      uuid id PK
      text provider
      text event_id
      text processing_status
    }

    SHIPMENTS {
      uuid id PK
      uuid order_id FK
      text carrier
      text tracking_number
      text status
    }

    ORDER_STATUS_HISTORY {
      uuid id PK
      uuid order_id FK
      text from_status
      text to_status
      datetime created_at
    }

    USERS ||--o{ USER_ROLES : has
    ROLES ||--o{ USER_ROLES : grants

    CATEGORIES ||--o{ CATEGORIES : parent_of
    PRODUCTS ||--o{ PRODUCT_VARIANTS : has
    PRODUCTS ||--o{ PRODUCT_CATEGORIES : linked_to
    CATEGORIES ||--o{ PRODUCT_CATEGORIES : contains
    PRODUCTS ||--o{ PRODUCT_IMAGES : has
    PRODUCT_VARIANTS ||--o{ PRODUCT_IMAGES : has

    PRODUCT_VARIANTS ||--|| INVENTORY_LEVELS : tracks
    PRODUCT_VARIANTS ||--o{ INVENTORY_TRANSACTIONS : logs

    USERS ||--o{ ADDRESSES : owns
    USERS ||--o{ CARTS : has
    CARTS ||--o{ CART_ITEMS : contains
    PRODUCT_VARIANTS ||--o{ CART_ITEMS : selected_as

    USERS ||--o{ ORDERS : places
    ORDERS ||--o{ ORDER_ITEMS : contains
    PRODUCT_VARIANTS ||--o{ ORDER_ITEMS : sold_as
    ORDERS ||--o{ PAYMENTS : paid_by
    ORDERS ||--o{ SHIPMENTS : fulfilled_by
    ORDERS ||--o{ ORDER_STATUS_HISTORY : transitions
```

## 3) Checkout + Payment Flow (Mermaid Sequence)
```mermaid
sequenceDiagram
    autonumber
    actor C as Customer
    participant API as PureSql API
    participant DB as PostgreSQL
    participant PSP as Payment Provider

    C->>API: POST /cart/items
    API->>DB: upsert active cart and item row
    API-->>C: cart snapshot

    C->>API: POST /checkout/preview
    API->>DB: read cart + variants + inventory
    API-->>C: totals + validation flags

    C->>API: POST /checkout/confirm (Idempotency-Key)
    API->>DB: tx: create order + order_items + reserve inventory
    API->>PSP: create payment intent
    PSP-->>API: provider_payment_id / client secret
    API-->>C: orderId + payment action payload

    PSP-->>API: POST /webhooks/payments/{provider}
    API->>DB: store webhook event (idempotent)
    API->>DB: tx: update payment, update order status, append order_status_history
    API-->>PSP: 200 OK
```

## 4) Order Lifecycle (Mermaid State)
```mermaid
stateDiagram-v2
    [*] --> pending_payment
    pending_payment --> paid : payment captured
    pending_payment --> cancelled : payment failed/expired
    paid --> processing : pick-pack started
    processing --> shipped : handed to carrier
    shipped --> delivered : delivery confirmed
    delivered --> completed : return window closed
    delivered --> return_requested : customer request
    return_requested --> returned : return received
    returned --> refunded : refund completed
    paid --> refunded : direct refund
    cancelled --> [*]
    completed --> [*]
    refunded --> [*]
```

## 5) API Contract Draft
All paths assume JWT auth unless marked otherwise.

### 5.1 Catalog (Public Read)
- `GET /catalog/categories`
- `GET /catalog/categories/{slug}/products`
- `GET /catalog/products`
- `GET /catalog/products/{slug}`

Response shape example:
```json
{
  "id": "uuid",
  "slug": "running-shoe-x",
  "name": "Running Shoe X",
  "isPublished": true,
  "variants": [
    { "id": "uuid", "sku": "RSX-BLK-42", "price": 89.99, "currency": "USD", "inStock": true }
  ],
  "images": [
    { "url": "https://cdn/site/p1.jpg", "isPrimary": true }
  ]
}
```

### 5.2 Cart (Customer)
- `GET /cart`
- `POST /cart/items`
- `PATCH /cart/items/{itemId}`
- `DELETE /cart/items/{itemId}`
- `DELETE /cart` (clear active cart)

`POST /cart/items` request example:
```json
{
  "variantId": "uuid",
  "quantity": 2
}
```

### 5.3 Checkout (Customer)
- `POST /checkout/preview`
- `POST /checkout/confirm`

`POST /checkout/confirm` headers:
- `Idempotency-Key: <client-generated-guid>`

Request example:
```json
{
  "shippingAddressId": "uuid",
  "billingAddressId": "uuid",
  "paymentProvider": "stripe",
  "note": "Leave at door"
}
```

Response example:
```json
{
  "orderId": "uuid",
  "orderNumber": "ORD-20260211-000001",
  "status": "pending_payment",
  "payment": {
    "provider": "stripe",
    "providerPaymentId": "pi_123",
    "clientAction": {
      "type": "redirect",
      "url": "https://checkout.example/session/123"
    }
  }
}
```

### 5.4 Orders (Customer)
- `GET /orders`
- `GET /orders/{id}`
- `POST /orders/{id}/cancel`
- `POST /orders/{id}/return-request`

### 5.5 Addresses (Customer)
- `GET /addresses`
- `POST /addresses`
- `PATCH /addresses/{id}`
- `DELETE /addresses/{id}`
- `POST /addresses/{id}/set-default-shipping`
- `POST /addresses/{id}/set-default-billing`

### 5.6 Admin Catalog (Admin Role)
- `POST /admin/catalog/categories`
- `PATCH /admin/catalog/categories/{id}`
- `POST /admin/catalog/products`
- `PATCH /admin/catalog/products/{id}`
- `POST /admin/catalog/products/{id}/variants`
- `PATCH /admin/catalog/variants/{id}`
- `POST /admin/catalog/variants/{id}/inventory-adjustments`

Inventory adjustment request:
```json
{
  "quantityDelta": 15,
  "reason": "Initial stock load"
}
```

### 5.7 Admin Orders (Admin Role)
- `GET /admin/orders`
- `POST /admin/orders/{id}/status`
- `POST /admin/orders/{id}/shipments`

Status change request:
```json
{
  "toStatus": "processing",
  "reason": "Warehouse started packing"
}
```

### 5.8 Payment Webhooks (Provider)
- `POST /webhooks/payments/{provider}` (anonymous, signature verified in handler)

Behavior:
- Write row into `payment_webhook_events` by `(provider,event_id)`.
- If duplicate event, return `200` without re-processing.
- Update `payments`, `orders`, and append `order_status_history`.

## 6) Enforcement Notes
- RBAC source of truth should be `roles` + `user_roles` (instead of hard-coded username checks).
- Keep soft delete semantics for user-facing entities (`products`, `categories`, `addresses`).
- Always wrap checkout confirmation and inventory reservation in a DB transaction.
- Use `orders(user_id, idempotency_key)` uniqueness to prevent duplicate order creation.
- Never trust cart price during checkout; recalculate from active `product_variants`.

## 7) Suggested Build Order
1. Read-only catalog endpoints
2. Cart endpoints
3. Checkout preview + confirm
4. Payment webhook ingestion
5. Customer order history endpoints
6. Admin catalog + inventory endpoints
7. Admin fulfillment endpoints
