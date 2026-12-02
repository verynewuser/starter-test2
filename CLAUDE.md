# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this is

Take-home exercise (see `candidate-brief.md`): a **Card Control API** (C# / .NET 10, ASP.NET Core) that lets an external partner lock/unlock corporate cards. `src/` + `tests/` are the candidate's solution; the root-level `mock-identity-provider/`, `tokenisation-stub/`, `card-platform-stub/` and `tools/jwe-tool.cs` are the **provided starter kit and should not be modified** (if one must be, justify it in `README.md`). Starter-kit docs (stub APIs, seed data, fault injection) live in `STARTER-KIT.md`; `README.md` is the submission README (run instructions, contract, assumptions, shortcuts). Requires the **.NET 10 SDK**.

## Commands

Run from this folder. The stubs must be running for manual calls (not for tests), each in its own terminal:

```bash
dotnet run --project mock-identity-provider --urls http://localhost:5090
dotnet run --project tokenisation-stub --urls http://localhost:5070
dotnet run --project card-platform-stub --urls http://localhost:5080
dotnet run tools/jwe-tool.cs -- keygen            # once; creates git-ignored .dev-keys/
dotnet run --project src/CardControl.Api --launch-profile http    # API on :5000

dotnet build CardControl.slnx
dotnet test CardControl.slnx                       # all tests; no services needed
dotnet test tests/CardControl.Api.IntegrationTests --filter "FullyQualifiedName~Cancelled_card"   # single test
dotnet run tools/jwe-tool.cs -- encrypt --key .dev-keys/bank-dev-1.public.pem <PAN>   # partner-side JWE
```

Token for manual calls: `POST http://localhost:5090/oauth2/token` (form: `grant_type=client_credentials`, `client_id=partner-app`, `client_secret=dev-only-partner-app-secret`, `scope=api://card-control/.default`). `partner-readonly` has no role (expect 403).

## Architecture (Clean Architecture, dependencies point inward)

`Api -> Infrastructure -> Core`, and `Api -> Core`. `src/Directory.Build.props` sets net10.0, nullable and warnings-as-errors for `src/` (tests relax the last one). There is no linter or central package management; package versions are inline in each csproj.

- **CardControl.Core**: no framework/package dependencies. Value objects that validate on `Parse` (`Pan` with redacted `ToString`, `CorporateId`, `CardToken`, `InitiatingUser`), ports in `Abstractions/Ports.cs` (`IPanDecryptor`, `ITokenisationService`, `ICardPlatform`, `IEntitlementPolicy`), and the single use case `ChangeCardLockHandler`: validate -> corporate enabled -> decrypt -> tokenise -> get card -> card's corporate must equal the requested one (null never matches) -> lock/unlock. Failures are `CardControlException(ErrorKind, code, message)`; messages must be safe to return to the partner.
- **CardControl.Infrastructure**: `JweDecryptor` (RSA-OAEP-256 + A256GCM, algorithms pinned, one generic error for all failures), `BankKeyProvider` (loads PEM keys at start-up, relative paths searched upward from cwd/app dir), typed `TokenisationClient`/`CardPlatformClient` (map stub problem+json `code`s and transport failures via `DownstreamErrors`), `ConfigEntitlementPolicy`, and `AddInfrastructure()` which wires the resilience pipelines (lock/unlock POSTs are deliberately **not retried**).
- **CardControl.Api**: composition root. `AuthenticationSetup` (JWT bearer via OIDC discovery, RS256 only, `roles` claim, policy `CardControl.Write`), `CardEndpoints` (`POST /cards/lock|unlock`, `X-Initiating-User` header, channel = token's `azp`), `GlobalExceptionHandler` + `AddProblemDetails` (RFC 9457 with a `code` extension, also for bodyless 401/403). Config in `appsettings.json` (`Authentication`, `Downstream`, `Entitlement`, `Crypto`).

### Tests

- `Core.UnitTests`: handler with fake ports; value objects.
- `Infrastructure.Tests`: `JweDecryptor` (tampering, algorithm pinning), clients with a stub `HttpMessageHandler`.
- `Api.IntegrationTests`: `ApiFactory` boots the real API with a test IdP signing key (replaces OIDC discovery via `PostConfigure<JwtBearerOptions>`), a generated bank key written to a temp PEM, and `FakeDownstream` (in-memory copy of both stubs, same seed data and error codes). Config is injected with `UseSetting`, because the app reads it at registration time. A test captures all log lines and asserts the PAN/JWE never appear.
- `tests/Shared/TestJwe.cs` is compiled into both Infrastructure.Tests and Api.IntegrationTests (linked file).

## Constraints worth remembering

- Partner is entitled only to `CORP-1001` and `CORP-2002` (config list owned by this API, not the card platform). Seed cards for negative cases: `CORP-3003`, and the null-corporate card (`4000000000003220`).
- The raw PAN must never reach logs, responses or exception messages; the only place it may leave the process is the tokenisation request body.
- The stubs have no auth and return problem+json with a `code`; stub state is in-memory (`POST /admin/reset` on each restores seed data; the card platform's reset also clears the audit trail).
