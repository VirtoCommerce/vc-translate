# vc-translate

Command-line tool that exports Virto Commerce catalog product texts (names, descriptions, multilanguage properties) to an Excel workbook for translators, and imports the translations back with safe merge rules: empty cell keeps, `[DELETE]` clears, stale rows rejected, dry run first.

Story: [VCST-6666](https://virtocommerce.atlassian.net/browse/VCST-6666). Plan: [docs/VCST-6666-development-plan.md](docs/VCST-6666-development-plan.md).

> Status: Phase 2 done. `login`, `logout`, `catalogs` and `categories` work; `export` and `import` come in Phases 3–4.

## Usage

```bash
vc-translate login --url https://admin.example.com     # prompts for the API key, checks it, saves it
vc-translate catalogs                                  # id, name, default and other languages
vc-translate categories --catalog "B2B Demo Catalog"   # tree with path, code and id (what --category accepts)
vc-translate logout
```

- **API key:** create one in the back office under Security > Users > (user) > API keys. Export needs `catalog:read`, import needs `catalog:update`.
- **Where the key is kept:** `login` saves it in the OS credential store (Windows Credential Manager, macOS Keychain, Linux libsecret) per platform URL. The URL itself goes to `settings.json` in the user's application-data folder (`VC_TRANSLATE_HOME` overrides the folder). The key is never written to files or logs.
- **CI:** set `VC_URL` and `VC_API_KEY` instead of logging in, or pipe the key: `echo "$KEY" | vc-translate login --url ... --api-key-stdin`.
- **Precedence:** URL from `--url`, then `VC_URL`, then the saved URL. Key from `VC_API_KEY`, then the credential store.
- **Linux without a desktop keyring:** set `GCM_CREDENTIAL_STORE` (for example `gpg` or `cache`, see Git Credential Manager's docs) or use the environment variables.
- **Exit codes:** 0 success, 1 fatal error (message on stderr).

## Layout

| Project | Purpose |
| --- | --- |
| `src/VirtoCommerce.CatalogTranslation.Core` | Field keys, source digest, merge rules BR-1…BR-9, HTML allow-list, formula guard |
| `src/VirtoCommerce.CatalogTranslation.Client` | REST client: retries, bounded parallelism, catalog and category reader, permission probe |
| `src/VirtoCommerce.CatalogTranslation.Files` | XLSX and CSV workbooks |
| `src/vc-translate` | The `vc-translate` .NET global tool |
| `spikes/` | Phase 0 API probes against a local platform |

## Build

```bash
dotnet build VcTranslate.slnx
dotnet test VcTranslate.slnx
```

## Local platform for development

`env/setup-local-platform.ps1 -PgBin <PostgreSQL bin folder>` builds an isolated platform under `C:\vc-translate-env`. It includes its own PostgreSQL cluster on port 5433, the platform on http://localhost:10646, an API key in the git-ignored `spikes/.vc-local.env`, and the seeded test catalog `vcst6666-test`.
Use `env/start-platform.ps1` and `env/stop-platform.ps1` to start and stop it.

## Phase 0 spikes

See [spikes/README.md](spikes/README.md). Results: [spikes/FINDINGS.md](spikes/FINDINGS.md).
