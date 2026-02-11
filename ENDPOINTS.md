# API Endpoints

All endpoints are minimal API routes defined in `Program.cs`. Auth endpoints are rate-limited to 10/min/IP, others to 100/min/IP.

## Auth

1. `POST /auth/register`
   - Creates a new user.
   - Requires: `email`, `password`, `username`, `fullName` (optional `location`).
   - Returns access + refresh tokens and user info.
2. `POST /auth/login`
   - Logs in using `identifier` (email or username) + `password`.
   - Enforces lockout after repeated failures.
   - Returns access + refresh tokens and user info.
3. `POST /auth/refresh`
   - Rotates refresh token and returns a new token pair.
   - Requires `refreshToken`.
4. `POST /auth/logout`
   - Revokes a refresh token (requires auth).
   - Requires `refreshToken`.
5. `POST /auth/request-password-reset`
   - Issues a password reset token.
   - Requires `email`.
   - In Development, returns the token in the response.
6. `POST /auth/reset-password`
   - Resets a password using a token.
   - Requires `token` and `newPassword`.
7. `POST /auth/request-email-verification`
   - Issues an email verification token (requires auth).
   - In Development, returns the token in the response.
8. `POST /auth/verify-email`
   - Verifies email using a token.
   - Requires `token`.
9. `POST /auth/introspect`
   - Validates a JWT and returns `active` status plus basic claims.
   - Requires header `X-Introspection-Key`.

## Users

1. `GET /users`
   - Returns all users (admin only).
2. `GET /users/me`
   - Returns the current user profile.
3. `GET /users/{id}`
   - Returns a specific user (self or admin).
4. `PATCH /users/{id}`
   - Updates `fullName` and/or `location` (self or admin).
5. `DELETE /users/{id}`
   - Soft-deletes a user (self or admin) and clears refresh tokens.

## Ops

1. `GET /health`
   - Basic health check endpoint.

## Catalog

1. `GET /catalog/categories`
   - Returns active categories.
2. `GET /catalog/products`
   - Returns published products.
   - Optional query: `q`, `category`, `page`, `pageSize`.
3. `GET /catalog/products/{slug}`
   - Returns one product with variants, images, and category names.
4. `GET /catalog/categories/{slug}/products`
   - Returns published products by category slug.
   - Optional query: `q`, `page`, `pageSize`.

## Cart

1. `GET /cart`
   - Returns active cart and computed subtotal.
2. `POST /cart/items`
   - Adds quantity of a variant to active cart.
   - Requires body: `variantId`, `quantity`.
3. `PATCH /cart/items/{itemId}`
   - Updates cart item quantity.
   - Requires body: `quantity`.
4. `DELETE /cart/items/{itemId}`
   - Removes one item from active cart.
5. `DELETE /cart`
   - Clears all items from active cart.

## Checkout

1. `POST /checkout/preview`
   - Validates active cart, stock, and addresses.
   - Requires body: `shippingAddressId`, `billingAddressId`.
2. `POST /checkout/confirm`
   - Creates order + order items + stock reservation + pending payment.
   - Requires header: `Idempotency-Key`.
   - Requires body: `shippingAddressId`, `billingAddressId`, `paymentProvider` (optional `note`).

## Addresses

1. `GET /addresses`
   - Lists current user's active addresses.
2. `POST /addresses`
   - Creates a new address.
3. `PATCH /addresses/{id}`
   - Updates selected address fields.
4. `DELETE /addresses/{id}`
   - Soft-deletes an address.
5. `POST /addresses/{id}/set-default-shipping`
   - Sets one default shipping address for the user.
6. `POST /addresses/{id}/set-default-billing`
   - Sets one default billing address for the user.

## Orders

1. `GET /orders`
   - Lists current user's orders.
   - Optional query: `status`, `page`, `pageSize`.
2. `GET /orders/{id}`
   - Returns full order details (items, payments, shipments, status history).
3. `POST /orders/{id}/cancel`
   - Cancels a `pending_payment` order and releases reserved inventory.
   - Optional query: `reason`.
4. `POST /orders/{id}/return-request`
   - Marks delivered/completed order as `return_requested`.
   - Optional query: `reason`.

## Admin Catalog

1. `POST /admin/catalog/categories`
   - Creates category.
2. `PATCH /admin/catalog/categories/{id}`
   - Updates category fields.
3. `POST /admin/catalog/products`
   - Creates product.
4. `PATCH /admin/catalog/products/{id}`
   - Updates product fields.
5. `POST /admin/catalog/products/{id}/variants`
   - Creates variant and initializes inventory.
6. `PATCH /admin/catalog/variants/{id}`
   - Updates variant fields.
7. `POST /admin/catalog/variants/{id}/inventory-adjustments`
   - Applies manual inventory delta.

## Admin Orders

1. `GET /admin/orders`
   - Lists all orders.
   - Optional query: `status`, `page`, `pageSize`.
2. `POST /admin/orders/{id}/status`
   - Changes order status using guarded transitions.
3. `POST /admin/orders/{id}/shipments`
   - Creates shipment, optionally marking order as shipped.

## Payment Webhooks

1. `POST /webhooks/payments/{provider}`
   - Ingests provider webhook events with idempotency (`provider + eventId`).
   - Requires header: `X-Webhook-Key` (matches `Security:PaymentWebhookKey`, fallback to `Security:IntrospectionKey`).
   - Updates payment status and applies order transitions when applicable (e.g. paid/cancelled/refunded).
