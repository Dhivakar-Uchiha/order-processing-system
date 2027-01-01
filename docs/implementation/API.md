# API

Base address `http://127.0.0.1:8080/api`. This page describes what is implemented; the examples are real answers of the application. The approved contract is in
[SOFTWARE_DESIGN.md](../design/SOFTWARE_DESIGN.md). In the environment Development there is also a Swagger page; see [Try it in the browser](#try-it-in-the-browser-with-swagger).

[Try it in the browser](#try-it-in-the-browser-with-swagger) · [General rules](#general-rules) · [Accounts and sessions](#accounts-and-sessions) · [Products](#products) · [Orders](#orders) · [Refusals](#refusals) · [Limits](#limits)

## Try it in the browser with Swagger

The page shows all 12 functions with their roles, fields, rules, answers and codes, and can send requests. It exists **only** in the environment Development. Everywhere else its
addresses are answered like an unknown one: 401 without a session, 404 with one. The functions themselves need a token in Development too.

**1. Start in Development.** With Docker, add this line to `.env` and start:

```text
ASPNETCORE_ENVIRONMENT=Development
```

```bash
docker compose up --build --detach
```

A variable of the same name in the terminal wins over `.env`. If the page does not appear, look there first.

**Only for a demonstration** two more lines make the steps below independent of the moment in which the job runs. An order then stays PENDING for at least 2 minutes and moves at
most about 10 seconds later. Take them out again afterwards; the delivered values are 300 and 0.

```text
JobIntervalSeconds=10
MinimumOrderAgeSeconds=120
```

Without Docker, set the variable in the terminal in which you start the application ([SETUP.md](SETUP.md#without-docker)):

```powershell
$env:ASPNETCORE_ENVIRONMENT = "Development"    # PowerShell
```

```bash
export ASPNETCORE_ENVIRONMENT=Development      # bash
```

**2. Open** <http://127.0.0.1:8080/swagger>. The description for programs is at `/openapi/v1.json`.

**3. Test.** Open a function, press **Try it out**, fill in the values, press **Execute**, and read **Server response**.

| Step | Function | Do | Expect |
|---|---|---|---|
| 1 | `GET /api/orders` | Execute without a token | 401 `not_signed_in` |
| 2 | `POST /api/accounts` | `{ "userName": "sample.user.1", "password": "invented-pass-1" }`. Take another number each time; a used name gives 409 `user_name_taken` | 201 |
| 3 | `POST /api/sessions` | The same body. Copy the value of `accessToken` without the quotes | 200 |
| 4 | **Authorize**, top right | Paste the token without the word Bearer. Authorize, Close | The locks are closed |
| 5 | `GET /api/products` | Copy `id` and `price` of a product | 200, five sample products |
| 6 | `POST /api/orders` | `{ "lines": [{ "productId": "<id>", "quantity": 2, "expectedPrice": <price> }] }` and the `Idempotency-Key` `order-1`. Copy the `id` of the order | 201, PENDING |
| 7 | the same | Execute once more, with the same key | 200 and the same `id`: no second order |
| 8 | `POST /api/orders/{id}/cancel` | The `id` of step 6, directly after step 7. Execute twice | 200 CANCELLED, then 409 `wrong_status` |
| 9 | `POST /api/orders` | Another `expectedPrice` and the key `order-2` | 409 `price_changed` |
| 10 | `GET /api/orders`, `GET /api/orders/{id}` | `status` CANCELLED; the `id` of step 6 | 200 |
| 11 | `POST /api/products` | Any body | 403 `not_allowed`: a customer is no Admin |
| 12 | `POST /api/orders` | The body of step 6 and the key `order-3`: a second order, for the Admin. Copy its `id` | 201, PENDING |
| 13 | `POST /api/sessions` | `admin` and the `AdminPassword` from `.env`. **Authorize**: Logout, then paste the new token | 200 |
| 14 | `PUT /api/orders/{id}/status` | `{ "status": "SHIPPED" }` with the `id` of step 12, at once | 409 `wrong_status`, `currentStatus` PENDING: the job has not moved it yet |
| 15 | `GET /api/orders/{id}` | The `id` of step 12, again and again until the job has moved it | 200, at last PROCESSING |
| 16 | `PUT /api/orders/{id}/status` | `SHIPPED`, then `DELIVERED` | 200 each time |
| 17 | `POST /api/products`, then `PUT .../price`, `POST .../deactivate`, `POST .../reactivate` | `{ "name": "Sample lamp", "price": 19.90 }`, then its `id` and `{ "price": 21.50 }` | 201, then 200 each time |

Good to know:

- **409 `wrong_status` at another step** is no failure. The job was faster or has not run yet: `currentStatus` shows where the order stands. With the delivered values this can happen at the steps 8 and 14,
  because the job runs every 5 minutes and takes every PENDING order. Then place a new order with a new key. Step 15 takes at most 5 minutes.
- A session ends after 5 minutes without a request. Then every function answers 401: sign in again and repeat step 4.
- The page checks some values itself, for example `page` 0, and marks the field red without sending anything. Use PowerShell or bash to see the answer of the system.
- After 10 successful sign-ins for one user name in 15 minutes the next one gets 429 ([Limits](#limits)).
- Use invented data only. For the delivered state remove all lines of step 1 from `.env` and run `docker compose up --detach`.

## General rules

- **Body**: JSON with `Content-Type: application/json`, at most 262,144 bytes. Unknown and duplicate fields are refused.
- **Session**: every function except sign-up and sign-in needs `Authorization: Bearer <accessToken>`.
- **Times** are in UTC, **amounts** have two decimals.
- **Reference number**: every answer of the application has a new `X-Reference-Number`. The logs hold the same number. The web server itself answers a request that is no valid HTTP (400), a too long address (414)
  or too large headers (431). These answers have no number and no body of the form below.
- **Pages**: `page` from 1 and `pageSize` from 1 to `MaxPageSize`. A page after the last one is empty. `total` and the entries are read one after the other. If orders change in between, they can differ by these orders.
- **Methods**: only those that are named here. Every other one, also `HEAD`, is answered like an unknown address: 404, and never 405.

The examples below leave out the headers. Complete requests for PowerShell and bash are in the [README](../../README.md#try-it).

| Role | May |
|---|---|
| Customer | Read products; place, read, list and cancel the **own** orders |
| Admin | Read all orders and products, ship and deliver orders, manage products. Places and cancels no orders |

## Accounts and sessions

### `POST /api/accounts`: sign up, everybody

User name: 3 to 50 letters A to Z, digits, dot, hyphen and underscore. Capital letters make no difference, and `admin` is reserved. Password: 12 to 128 characters.

```json
{ "userName": "sample.user", "password": "invented-pass-1" }
```

201:

```json
{ "id": "01a2d092-9f23-7767-8a0f-b3704e9d9dcd", "userName": "sample.user" }
```

Refusals: 400 `invalid_input`, 409 `user_name_taken`, 429.

### `POST /api/sessions`: sign in, everybody

The body is the same as above. 200:

```json
{ "accessToken": "eyJ...", "tokenType": "Bearer", "endsAt": "2027-01-01T10:26:39.993877Z", "idleSeconds": 300 }
```

The session ends after `idleSeconds` without a request, and at the latest at `endsAt`. There is no renewal. Refusals: 400 `invalid_input`, 401 `sign_in_failed`, 429.

## Products

A product:

```json
{ "id": "01a2d092-a81a-7b07-a69a-215ab6cb093d", "name": "Sample lamp", "price": 19.90, "currency": "INR", "isActive": true }
```

| Function | Who | Body | Answer |
|---|---|---|---|
| `GET /api/products?page=1&pageSize=20` | signed in | none | 200 page. Customers see the active products, the Admin all |
| `POST /api/products` | Admin | `{ "name": "Sample lamp", "price": 19.90 }` | 201 product. No `Location`, because no function reads one product |
| `PUT /api/products/{id}/price` | Admin | `{ "price": 21.50 }` | 200 product |
| `POST /api/products/{id}/deactivate` | Admin | none | 200 product. It can no longer be ordered; old orders stay as they are |
| `POST /api/products/{id}/reactivate` | Admin | none | 200 product |

Name: 1 to 100 characters. Price: 0.01 to 99,999.99 with at most two decimals. Refusals: 400 `invalid_input`, 403, 404.

## Orders

### `POST /api/orders`: place an order, Customer

| Field | Rule |
|---|---|
| `lines` | 1 to `MaxOrderLines` lines, each product once |
| `productId` | ID of an active product |
| `quantity` | Whole number from 1 to `MaxLineQuantity` |
| `expectedPrice` | The price that was shown to the customer |
| Header `Idempotency-Key` | Optional, 1 to 100 characters, a new value for each new order |

```json
{ "lines": [{ "productId": "01a2d092-864c-7008-b8a7-4a7c4b315f50", "quantity": 2, "expectedPrice": 24.90 }] }
```

201 with the header `Location: /api/orders/{id}`. If the same order was already sent with this key: 200 with the first order, and no `Location`.

Save the key before you send the order, and use it again only to repeat this order. A new order gets a new key.

```json
{
  "id": "01a2d092-a4cf-72f6-8217-0c40423fdd64",
  "status": "PENDING",
  "currency": "INR",
  "total": 49.80,
  "createdAt": "2027-01-01T09:26:41.101637Z",
  "updatedAt": "2027-01-01T09:26:41.101637Z",
  "lines": [
    { "productId": "01a2d092-864c-7008-b8a7-4a7c4b315f50", "productName": "Sample desk lamp", "quantity": 2, "unitPrice": 24.90, "lineTotal": 49.80 }
  ]
}
```

Refusals: 400 `invalid_input` or `unknown_product`, 409 `price_changed`, `product_not_active` or `request_key_reused`. A refused order leaves nothing behind.

### `GET /api/orders/{id}`: read an order, signed in

200 with the order as above. The Admin also gets `customerId`. 404 if it does not exist or belongs to somebody else.

### `GET /api/orders?status=PENDING&page=1&pageSize=5`: list orders, signed in

The newest first and without lines. `status` is optional. Customers see their own orders, the Admin sees all with `customerId`. 200:

```json
{
  "items": [
    {
      "id": "01a2d092-a4cf-72f6-8217-0c40423fdd64", "status": "PENDING", "currency": "INR", "total": 49.80,
      "createdAt": "2027-01-01T09:26:41.101637Z", "updatedAt": "2027-01-01T09:26:41.101637Z"
    }
  ],
  "page": 1, "pageSize": 5, "total": 1
}
```

### `POST /api/orders/{id}/cancel`: cancel an order, Customer

No body. 200 with the order in status CANCELLED. Only the own order, and only while it is PENDING; otherwise 409 `wrong_status`.

### `PUT /api/orders/{id}/status`: ship or deliver, Admin

```json
{ "status": "SHIPPED" }
```

200 with the order. Only PROCESSING to `SHIPPED` and SHIPPED to `DELIVERED`. Every other present status gives 409 `wrong_status`, every other target 400.

## Refusals

The form is Problem Details (RFC 9457), `application/problem+json`. Programs read `code`, never `title`.

```json
{
  "type": "about:blank",
  "title": "The input is not valid",
  "status": 400,
  "code": "invalid_input",
  "referenceNumber": "6f3ba4c4815349c8a452566054a40fae",
  "errors": [
    { "field": "lines[0].quantity", "rule": "whole number from 1 to 1000" },
    { "field": "lines[0].expectedPrice", "rule": "number from 0.01 to 99999.99 with at most two decimals" }
  ]
}
```

| Status | `code` | Meaning | Further field |
|---|---|---|---|
| 400 | `invalid_input` | A field or the JSON is wrong | `errors` |
| 400 | `unknown_product` | A product does not exist | `products` with `productId` |
| 401 | `not_signed_in` | No valid session | |
| 401 | `sign_in_failed` | User name or password is wrong. The answer does not say which | |
| 403 | `not_allowed` | The role does not allow this | |
| 404 | `not_found` | Unknown address, method or ID, or a record of somebody else | |
| 409 | `price_changed` | The expected price is no longer right | `products` with `productId`, `currentPrice`, `currency` |
| 409 | `product_not_active` | The product can no longer be ordered | `products` with `productId` |
| 409 | `request_key_reused` | The key was used for another order | |
| 409 | `wrong_status` | The status of the order does not allow this | `currentStatus` |
| 409 | `user_name_taken` | The user name is taken | |
| 413 | `request_too_large` | The body is above 262,144 bytes | |
| 415 | `unsupported_media_type` | The body is not sent as JSON | |
| 429 | `too_many_requests` | A limit is reached | Header `Retry-After` |
| 500 | `unexpected_failure` | A defect; the system log has the reason | |
| 503 | `try_again` | A lock was not free in time. Nothing was changed | Header `Retry-After` |
| 503 | `database_not_available` | No connection. The result can be unknown | |

**After `database_not_available`**: repeat an order with the **same** `Idempotency-Key`; there will never be two. Without a key, and for every other change, read the record first.

## Limits

| What | Default | Then |
|---|---|---|
| Requests of one account | 120 in a minute | 429 until the minute ends |
| Failed sign-ins for one user name | 5 in 15 minutes | One attempt every 30 seconds |
| Failed sign-ins from one address | 20 in 15 minutes | 429 for 15 minutes |
| Successful sign-ins for one user name | 10 in 15 minutes | 429 until the oldest one is 15 minutes old. Open sessions go on |
| Sign-ups from one address | 10 in 15 minutes | 429 until the oldest one is 15 minutes old |

Wrong passwords never count as successful sign-ins, so nobody can use up this limit for somebody else. `Retry-After` names the seconds to wait.
Docker can show all callers with one address. Then the two limits for an address count all of them together.

A body above 2 MB, or one that is refused before it is read, can end in a broken connection instead of an answer.
