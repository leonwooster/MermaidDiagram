# Shop architecture

The storefront talks to three services through the API gateway. See [[checkout]] for the payment flow.

```mermaid
flowchart LR
  %% @id system-overview
  Browser[Web browser] --> Gateway[API gateway]
  Gateway --> Catalog[Catalog service]
  Gateway --> Orders[Order service]
  Gateway --> Payments[Payment service]
  Orders --> Payments
  Payments --> Ledger[Ledger service]
  Ledger --> Orders
  Orders --> Inventory[Inventory service]
  Orders --> Email[Email service]
  Orders --> Search[Search index]
  Orders --> Audit[Audit log]
  Orders --> Analytics[Analytics]
  Orders --> Shipping[Shipping service]
```

## Order lifecycle

```mermaid
stateDiagram-v2
  [*] --> Created
  Created --> Paid: payment captured
  Paid --> Shipped: label printed
  Shipped --> [*]
```
