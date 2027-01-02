# CLI fixtures

Small documents used by the CI templates and by `build_cli.sh` smoke tests. Each one shows one behaviour:

| File | What it shows | Expected |
|---|---|---|
| `clean.md` | A tidy flowchart and sequence diagram | `lint` exits 0 |
| `cyclic.mmd` | Three services that depend on each other | `lint --fail-on warn` exits 1 (ARCH001) |
| `a.mmd` / `b.mmd` | Two versions of one flowchart | `diff a.mmd b.mmd` lists the changes |
| `checkout.md` / `payments.mmd` | A wiki link to a named diagram (`[[payments#checkout-flow]]`) | resolves |
| `broken-link.md` | A deliberately broken link | `workspace-check` exits 1 (LINK001) |

See [the overview](clean.md) and [checkout](checkout.md).
