# Phase 0 findings (VCST-6666)

Run: 2026-11-09 against a fresh local install (`env/setup-local-platform.ps1`):
platform 3.1096.0, Catalog 3.1051.0, Seo 3.1008.0, PostgreSQL 18.6, seeded catalog `vcst6666-test` (`spikes/seed-test-catalog.ps1`).
Raw output: `spikes/results/20261109-154058/` (not committed).

## Answers per spike

### S4 · Auth and permissions
- The `api_key` request header authenticates. A key can be created per user (stored in table `UserApiKey`).
- `GET /api/platform/security/currentuser` returns **200 without a key too** (an anonymous user), so a 200 alone doesn't prove the key works. Check `userName`.
- For an administrator, `permissions` is **empty** and `isAdministrator = true`. The permission probe must treat administrators as allowed, and otherwise look for `catalog:read` / `catalog:update`.

### S2 · Selection
- `POST /api/catalog/listentries` with `objectType = "CatalogProduct"`, `catalogId`, `categoryIds`:
  - neither flag → direct products only (1)
  - `searchInChildren` → whole subtree (3)
  - `+ searchInVariations` → adds variation rows (4)

  These match AC2 exactly.
- Paging with `sort = "id"` is stable: no duplicates, and pages of 5 add up to the single 200-row page.
- `POST /api/catalog/{catalogId}/products-by-codes` **silently drops unknown codes**. The tool must diff the requested codes against the returned ones to produce the AC3 warnings.

### S3 · Read shape
- `POST /api/catalog/products/plenty?respGroup=ItemInfo,ItemProperties,ItemEditorialReviews,Outlines` returns everything the export needs, outlines included (for `--exclude-category` and the Category Path column).
- `localizedName` is serialized as **`{"values": {"en-US": "...", "de-DE": "..."}}`**. A flat `{"en-US": "..."}` on write is **silently ignored**.
- Variations come back with the parent's reviews and property values, flagged **`isInherited: true` on each review and each property value**.
- `isInherited` on the *property* is true for every catalog- or category-level property, even on the product that owns the values. **Only the value-level flag says who owns a value.**

### S1 · Write paths (JSON Patch, bulk `PATCH /api/catalog/products` and single `PATCH /api/catalog/products/{id}`)
| Field | Working operations | Result |
| --- | --- | --- |
| Name | `add` / `replace` / `remove` on `/localizedName/values/{lang}` | Works. `/localizedName/{lang}` → 400 |
| Description | `add /reviews/-` with `{languageCode, reviewType, content}`; `replace /reviews/{i}/content`; `remove /reviews/{i}` | Works. Remove deletes the review row on save |
| Property | `replace /properties/{i}/values` with the **full merged list** (all languages) | Works. Other languages kept |

- Non-ASCII text (ä ö ü ß) round-trips correctly when the body is sent as UTF-8.
- **Bulk PATCH is all-or-nothing.** One unknown id → 404, and the valid product in the same request is **not** changed (confirms F2).

## New findings (not in the story)

### F8 · Saving a product that has variations fails (500) · **blocker for v1 writes**
Any save of a **main product that has variations** returns 500: single PATCH, bulk PATCH, and even a full `POST /api/catalog/products` of the unchanged object.
- Cause: `Npgsql 23505 duplicate key ... "PK_Item"`. The controller loads the product with its variations; `ItemEntity.FromModel` maps them to `Childrens`, and the save tries to insert those child rows again.
- Products without variations and the variations themselves save fine.
- **Workaround, verified on single and bulk PATCH:** put `{"op":"replace","path":"/variations","value":null}` in every patch document. The variation rows are left untouched.
- Not yet checked: whether this also happens on SQL Server or is PostgreSQL-specific. File a bug in `vc-module-catalog` either way.
- `PATCH /api/catalog/products/{id}/{language}` has no such workaround, which is another reason not to use it.

### F1 · confirmed
`PATCH /api/catalog/products/{id}/de-DE {"Material": "…"}` on a product with `Material en-US=Aluminium housing` → HTTP 200, and afterwards **only `de-DE` is left. The en-US source value is deleted.** Don't use this endpoint; file a bug.

### F9 · Tooling note
Windows PowerShell 5.1 decodes response bodies as Latin-1 unless told otherwise, and that silently corrupted text on a read-modify-write. The .NET client must always decode with UTF-8 explicitly and send `charset=utf-8`. Add a round-trip test with ä ö ü ß é.

### F10 · Property values come back sorted by id (found in Phase 7)
The catalog returns a product's property values sorted by `id`. New ids are time-ordered GUIDs (UUID v7), but values created in the same save share the millisecond and differ only in random bits. So two values added together come back in random order. In the 10k-product run, 4,903 of 10,000 products got their two new German `Features` values swapped, and the next import "fixed" them again (not idempotent, AC8).
- **Workaround in the tool:** new values are sent with client-made ids that sort in file order and after the language's existing values. The platform keeps ids the client sends.
- **Worth raising with the catalog team:** keep the order values are saved in, for example with a sort-order column.

### F11 · xAPI rejects `charset` in the content type (found in Phase 7)
`POST /graphql` with `Content-Type: application/json; charset=utf-8` returns `Non-supported media type`; plain `application/json` works. The tool doesn't call xAPI. Only the end-to-end tests do, and they send the plain type.

### F12 · JSON Patch `test` on whole arrays (found in the code review)
Probed on platform 3.1096 / Catalog 3.1051:
- `test /reviews` with the list exactly as read passes, also on a variation with inherited reviews and with the keys in another order. One fewer review fails it. The tool sends it whenever it adds a review, so a review of the same type and language added in the back office meanwhile fails the save instead of ending up twice.
- `test /properties/{i}/values` with the list as read **fails even when nothing changed** (the values don't round-trip exactly). Per value, `test /properties/{i}/values/{j}/id` and `…/value` work. The tool pins every own value that way before replacing the list. A value appended meanwhile still can't be detected, since JSON Patch has no test for absence.

## Changes to the plan
1. Write path = bulk JSON Patch with the ops above. **Always add `replace /variations null`** (F8). Never call `/{id}/{language}` (F1).
2. Read path = `listentries` → `plenty`. SKUs via `products-by-codes`, with client-side diff for unknown codes.
3. Ownership = value-level `isInherited` (reviews, property values). Property-level `isInherited` is ignored.
4. Permission probe: `isAdministrator || permissions ∋ catalog:update` (plus the scoped-permission check still to do).
5. Follow-up bugs to file: F1 (language PATCH deletes other languages), F8 (saving a product with variations → duplicate key).
