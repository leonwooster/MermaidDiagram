# Order flow

The happy path of an order, from browsing to payment.

```mermaid
flowchart LR
  %% @id order-flow
  Browse[Browse catalog] --> Cart[Add to cart]
  Cart --> Checkout{Ready to pay?}
  Checkout -->|yes| Pay[Pay by card]
  Checkout -->|no| Saved[Save for later]
```

The same flow as messages between the services:

```mermaid
sequenceDiagram
  participant Shop
  participant Payments
  Shop->>Payments: Authorize card
  Payments-->>Shop: Authorized
```
