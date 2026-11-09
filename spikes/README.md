# Phase 0 spikes (VCST-6666)

`run-spikes.ps1` answers the open API questions from the plan (section 4, Phase 0) against a **local** platform with the B2B Demo Catalog.

| Spike | Question | Writes? |
| --- | --- | --- |
| S4 | Does the `api_key` header authenticate, and what does `currentuser` return for permissions? | No |
| S2 | Does `POST /api/catalog/listentries` select by category, sub-categories and variations, and is paging stable? How does `products-by-codes` treat unknown SKUs? | No |
| S3 | Which response groups are needed, what shape does `localizedName` have, how are inherited reviews and properties flagged on variations? | No |
| S1 | Which JSON Patch paths work for `localizedName`, `reviews` and `properties/{i}/values`? Is bulk PATCH all-or-nothing? | Yes, with `-AllowWrites`. One product, values restored after each step, full snapshot saved first |
| F1 | Does `PATCH /api/catalog/products/{id}/{language}` remove the other languages of a property? | Yes, with `-ConfirmF1`. Restored afterwards |

## Run

```powershell
$env:VC_URL = 'http://localhost:10645'
$env:VC_API_KEY = '<test API key of the local instance>'   # never commit it
./spikes/run-spikes.ps1                          # read-only: S4, S2, S3
./spikes/run-spikes.ps1 -AllowWrites -ConfirmF1  # adds S1 and F1
```

The script refuses any host other than `localhost`, `127.0.0.1`, `*.localhost` or `*.test`.
Output: `spikes/results/<timestamp>/summary.md` plus raw JSON per call (ignored by git).

Instead of environment variables you can create `spikes/.vc-local.env` (git-ignored):

```
VC_URL=http://localhost:10645
VC_API_KEY=<test API key>
```
