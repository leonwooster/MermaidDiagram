# Checkout

The payment steps are in [[payments#checkout-flow|the checkout flow]]. Refund rules live in
[refunds](refunds.md) (this link is deliberately broken for the screenshots).

```mermaid
sequenceDiagram
  participant Shop
  participant Payments
  participant Bank
  Shop->>Payments: Authorize 42.00 EUR
  Payments->>Bank: Card authorization
  Bank-->>Payments: Approved
  Payments-->>Shop: Authorized
```

The order total with tax:

$$
\text{total} = \sum_{i=1}^{n} p_i \cdot q_i \cdot (1 + t)
$$
