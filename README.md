# Partner Card Control API

An API a partner platform calls to **lock and unlock corporate cards**. Built with C# / .NET 10 (ASP.NET Core minimal APIs) using Clean Architecture. The provided stubs and tools are unchanged; their documentation was moved verbatim from `README.md` to [STARTER-KIT.md](STARTER-KIT.md). The exercise is in [candidate-brief.md](candidate-brief.md).

## Run it

Needs the **.NET 10 SDK**. From this folder, each in its own terminal:

```bash
dotnet run --project mock-identity-provider --urls http://localhost:5090
dotnet run --project tokenisation-stub --urls http://localhost:5070
dotnet run --project card-platform-stub --urls http://localhost:5080

dotnet run tools/jwe-tool.cs -- keygen          # once: creates .dev-keys/bank-dev-1.{private,public}.pem

dotnet run --project src/CardControl.Api --launch-profile http    # http://localhost:5000
# or --launch-profile https for https://localhost:5001 (needs `dotnet dev-certs https --trust`)
```

Tests (no running services needed): `dotnet test CardControl.slnx`. To run one: `dotnet test tests/CardControl.Api.IntegrationTests --filter "FullyQualifiedName~Cancelled_card"`.

### Sample call (PowerShell)

```powershell
$TOKEN = (Invoke-RestMethod -Method Post -Uri http://localhost:5090/oauth2/token -Body @{
  grant_type='client_credentials'; client_id='partner-app'
  client_secret='dev-only-partner-app-secret'; scope='api://card-control/.default' }).access_token

$PAN_JWE = dotnet run tools/jwe-tool.cs -- encrypt --key .dev-keys/bank-dev-1.public.pem 4111111111111111

Invoke-RestMethod -Method Post -Uri http://localhost:5000/cards/lock `
  -Headers @{ Authorization = "Bearer $TOKEN"; 'X-Initiating-User' = 'jane.smith@acme.example' } `
  -ContentType 'application/json' `
  -Body (@{ encryptedPan = $PAN_JWE; corporateId = 'CORP-1001' } | ConvertTo-Json)
```

Bash equivalent: `curl -X POST http://localhost:5000/cards/lock -H "Authorization: Bearer $TOKEN" -H "X-Initiating-User: jane.smith@acme.example" -H 'Content-Type: application/json' -d "{\"encryptedPan\":\"$PAN_JWE\",\"corporateId\":\"CORP-1001\"}"`

Afterwards `GET http://localhost:5080/cards/ctok_8f3a1c2e9b7d4a01/audit` shows who did it and via which channel.

## API contract

`POST /cards/lock` and `POST /cards/unlock`

| | |
|---|---|
| Headers | `Authorization: Bearer <JWT>`, `X-Initiating-User: <person id>` (required, max 128 chars) |
| Body | `{ "encryptedPan": "<compact JWE>", "corporateId": "CORP-1001" }` |
| 200 | `{ "maskedPan", "status", "corporateId", "updatedAt" }`. The PAN and the internal card token are never returned. |

Errors are RFC 9457 problem details with a stable `code` (same convention as the stubs):

| Status | `code` | When |
|---|---|---|
| 400 | `InvalidRequest` | Missing/invalid `X-Initiating-User`, `corporateId`, malformed body |
| 400 | `InvalidEncryptedPan` | Not a JWE, wrong algorithms, unknown `kid`, wrong key, tampered |
| 400 | `InvalidPan` | Decrypts, but not a valid PAN (also: tokeniser rejects it, e.g. Luhn) |
| 401 | `Unauthorized` | No/invalid/expired token, wrong issuer, audience or signature |
| 403 | `Forbidden` | Valid token without the `CardControl.Write` role |
| 403 | `NotEntitled` | Corporate not enabled for the partner, or the card isn't that corporate's |
| 404 | `CardNotFound` | Card platform doesn't know the card |
| 409 | `CardAlreadyLocked` / `CardNotLocked` | State conflict |
| 422 | `CardCancelled` | Card is cancelled |
| 503 / 504 | `DependencyUnavailable` / `DependencyTimeout` | Downstream down, slow or circuit open |
| 500 | `InternalError` | Anything unexpected (generic message, details only in logs) |

## Structure

```
src/CardControl.Core            domain value objects, ports (interfaces), ChangeCardLockHandler. No framework dependencies.
src/CardControl.Infrastructure  JWE decryption, bank key loading, tokenisation + card platform HTTP clients, entitlement config
src/CardControl.Api             composition root: JWT auth, endpoints, problem-details mapping
tests/                          Core unit tests, Infrastructure tests, API integration tests (WebApplicationFactory)
```

Flow in `ChangeCardLockHandler`: validate input -> corporate enabled? -> decrypt PAN -> tokenise -> get card -> card's corporate == requested corporate? -> lock/unlock with the initiating user.

## Security decisions

- **JWT:** validated against the IdP's OIDC discovery/JWKS: signature (RS256 only), issuer, audience, lifetime (30 s skew), plus an authorisation policy requiring the `CardControl.Write` role. `RequireHttpsMetadata` is only relaxed for `http://localhost`.
- **JWE:** `alg` and `enc` are pinned to `RSA-OAEP-256`/`A256GCM`; `zip` and `crit` are rejected; key chosen by `kid`; sizes checked; every failure returns the same generic error. Key material and plaintext buffers are zeroed.
- **PAN never logged or returned:** `Pan.ToString()` is redacted, the request/command `ToString()` omit the JWE, error messages never echo input, `HttpClient` logging is limited to warnings, and an integration test runs success and failure scenarios and asserts neither the PAN nor the JWE appears in any captured log line. The PAN's only outbound hop is the tokenisation call.
- **Entitlement:** the enabled-corporate list is API config (`Entitlement:EnabledCorporateIds`). It is checked twice: the requested corporate before any decryption or downstream call, and the card's real corporate after lookup. Cards with no corporate are refused. All entitlement failures return the same `NotEntitled` so the response doesn't reveal which check failed.
- **Audit:** `X-Initiating-User` is passed as `initiatingUser` on every lock/unlock; `channel` is the authenticated client (`azp` claim), not caller-supplied.
- **Resilience:** 3 s per attempt, 10 s total, circuit breaker. Reads are retried; lock/unlock are **not**, because a retry after a lost response would turn a success into `CardAlreadyLocked` and add duplicate audit entries.

## Assumptions

- Lock/unlock are separate routes with the same body; the body carries only `encryptedPan` and `corporateId`.
- A single bank key is configured (`Crypto:Keys`), but several `kid`s are supported for rotation.
- A refused entitlement is 403 rather than 404; the partner already knows the PAN, so hiding existence adds little.
- `corporateId` in the request must equal the card's corporate; a mismatch is treated as an entitlement failure, not a validation error.
- Token validation trusts the IdP's role claim as-is; the role claim is named `roles`.
- TLS is terminated in front of the API (e.g. the AKS ingress). The `https` launch profile exists for local TLS but nothing in the app redirects HTTP to HTTPS.
- Stubs are unauthenticated behind a service mesh, as the starter README says.

## Shortcuts and what I'd do with more time

- Add rate limiting and request size limits, and per-partner (multi-tenant) entitlement from a store instead of config.
- Idempotency keys for lock/unlock so partner-side retries are safe; today a retry after a timeout can get `CardAlreadyLocked`.
- HSTS/HTTPS redirection and mTLS to the downstreams; load the bank private key from Key Vault rather than a PEM file.
- Structured audit log on the bank side too (the card platform is the system of record today), correlation IDs propagated downstream, metrics/health checks including downstream readiness.
- OpenAPI document and contract tests against the real stubs in CI (the integration tests use an in-memory fake of them; I checked the real stubs by hand).
- Containerise and add Kubernetes manifests.

## Time spent

Roughly 2 hours. Majority of the time was spent trying to understand the codebase and the requirement. Claude Code fulfilled the requirement within 30 minutes.

## AI usage

Built with Claude Code: it proposed the structure, wrote the code and tests, and ran the real stubs to check behaviour. I reviewed the security-sensitive pieces (`JweDecryptor`, `AuthenticationSetup`, `ChangeCardLockHandler`) and design decisions above (entitlement semantics, no-retry on writes, error contract) before relying on them.
