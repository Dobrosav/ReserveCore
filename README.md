# ReserveCore

**ReserveCore** is a RESTful backend service for resource and time-slot reservation management built with **ASP.NET Core (.NET 10)** and **MySQL 8.4**.

Administrators define bookable resources (such as tennis courts, conference rooms, or studios) along with per-day operating hours and duration constraints, while users search real-time availability, create idempotent bookings protected against double-booking race conditions, and cancel reservations according to configurable cancellation deadlines.

---

## Key Engineering Highlights

### 1. Concurrency Control (Double-Booking Prevention)
Application-level checks alone fail when two requests for the same resource and time slot arrive simultaneously. ReserveCore wraps booking creation in a MySQL `READ COMMITTED` transaction that acquires a pessimistic row lock on the parent resource row first:

```sql
SELECT Id FROM Resources WHERE Id = @resourceId FOR UPDATE;
```

Locking the parent `Resources` row serializes concurrent writes strictly for that resource—without blocking unrelated resources and without triggering InnoDB gap-lock deadlocks caused by locking non-existent ranges in `Bookings`. Overlap verification and insertion happen only after the lock is held.

### 2. Idempotent `POST /api/bookings` (`Idempotency-Key`)
If a client loses connectivity before receiving a response and retries the same `POST /api/bookings` request with the same `Idempotency-Key` header, the API does not create a duplicate booking or return a false `409 Conflict`. Instead, it looks up the SHA-256 request hash in `IdempotencyKeys`:
- **Same key + same payload:** Replays the original saved `201 Created` JSON response (with header `X-Idempotency-Replayed: true`).
- **Same key + different payload:** Returns `422 Unprocessable Entity` (`ProblemDetails`).
- **Automatic Cleanup:** `IdempotencyCleanupService` (`BackgroundService` using `PeriodicTimer`) periodically purges expired `IdempotencyKeys` in configurable batches so the table stays bounded.

### 3. Strict UTC Standard & Half-Open Intervals `[StartUtc, EndUtc)`
- All timestamps are validated to include explicit UTC (`Z`) or timezone offset on ingress and stored in MySQL as UTC `DATETIME(6)`.
- Bookings are modeled as half-open intervals `[StartUtc, EndUtc)`, so back-to-back slots such as `10:00–11:00` and `11:00–12:00` are valid without false conflicts.
- Overlap detection reduces to a single indexed predicate:
  ```sql
  Existing.StartUtc < New.EndUtc AND Existing.EndUtc > New.StartUtc
  ```

### 4. Dynamic Availability Calculation
Instead of pre-populating thousands of empty slot rows, `GET /api/resources?from=...&to=...` and `GET /api/resources/{id}/slots?date=...` compute available continuous windows and discrete bookable slots on demand by subtracting active (`Confirmed`) `Bookings` from `AvailabilityRules`, automatically discarding leftover fragments shorter than `MinDurationMinutes`.

### 5. Clean HTTP Contract & RFC 7807 `ProblemDetails`
A centralized `IExceptionHandler` (`GlobalExceptionHandler`) maps domain and persistence exceptions to RFC 7807 `application/problem+json` responses with structured `errorCode` and `traceId` fields:
- `400 Bad Request` — Invalid UTC format, inverted/multi-day range, outside working hours, or missing `Idempotency-Key`
- `401 Unauthorized` / `403 Forbidden` — Missing/invalid JWT or insufficient role/ownership
- `404 Not Found` — Resource or booking does not exist
- `409 Conflict` — Overlapping booking, already cancelled, cancellation deadline passed, or duplicate email
- `422 Unprocessable Entity` — `Idempotency-Key` reused with a different request payload

---

## Tech Stack & Project Structure

- **Runtime:** .NET 10 / ASP.NET Core Web API
- **Database:** MySQL 8.4 (InnoDB, `UTC`, `utf8mb4`) with Entity Framework Core 10 (`MySql.EntityFrameworkCore`)
- **Authentication:** JWT Bearer (`HMAC-SHA256`) with Role-Based Access Control (`User`, `Admin`) and `PasswordHasher<User>`
- **API Docs:** Native `.NET 10` OpenAPI + **Scalar** interactive API Reference (`/scalar/v1`) with JWT Bearer auth
- **Containerization & CI:** Multi-stage `Dockerfile` (non-root), `docker-compose.yml` with persistent volume, and GitHub Actions CI (`.github/workflows/ci.yml`)
- **Testing:** xUnit + `WebApplicationFactory<Program>` + isolated relational SQLite integration tests (42 tests)

```text
ReserveCore/
├── Controllers/          # Auth, Resources, Bookings REST endpoints
├── Data/                 # AppDbContext, EF design-time factory, DB initializer/seeder
├── Domain/               # Entities, enums, and domain exception hierarchy
├── DTOs/                 # Request and response contracts
├── Infrastructure/       # GlobalExceptionHandler, UTC helpers, JWT, OpenAPI, cleanup job, .env loader
├── Migrations/           # EF Core MySQL migrations
├── Services/             # AuthService, ResourceService, BookingService, AvailabilityCalculator
├── ReserveCore.Tests/    # Unit & full HTTP integration tests (42 tests)
├── .github/workflows/    # GitHub Actions CI pipeline (build, test, Docker build)
├── Dockerfile
├── docker-compose.yml
├── ReserveCore.http      # Ready-to-use HTTP request collection
└── .env.example
```

---

## Database Schema (5 Tables)

| Table | Purpose & Key Indexes |
| --- | --- |
| `Users` | User accounts, password hashes, and roles (`User`, `Admin`). Unique index on `Email`. |
| `Resources` | Bookable entities (`Name`, `Type`, `Capacity`, `PricePerHour`, `CancellationDeadlineMinutes`, `IsActive`, `RowVersion` concurrency token). |
| `AvailabilityRules` | Operating hours per `DayOfWeek` (`OpenTimeUtc`, `CloseTimeUtc` as `TIME(6)`, `MinDurationMinutes`, `MaxDurationMinutes`). |
| `Bookings` | Reservations (`ResourceId`, `UserId`, `StartUtc`, `EndUtc`, `TotalPrice`, `Status`, `CancelledAtUtc`). Composite index `IX_Bookings_ResourceId_StartUtc_EndUtc` for fast overlap queries. |
| `IdempotencyKeys` | Stores `(UserId, Key)` (unique index `IX_IdempotencyKeys_UserId_Key`), SHA-256 `RequestHash`, `ResponseStatusCode`, `ResponseBody`, and `ExpiresAtUtc`. |

---

## Getting Started

### 1. Configure Environment Variables

All passwords and secrets are read from `.env` (gitignored). Copy the template and set your own values:

```bash
cp .env.example .env
```

Required secret variables in `.env`:

| Variable | Description |
| --- | --- |
| `MYSQL_ROOT_PASSWORD` | MySQL root password |
| `MYSQL_PASSWORD` | Password for the application MySQL user (`MYSQL_USER`) |
| `JWT_KEY` | Symmetric JWT signing key (minimum 32 characters) |
| `SEED_ADMIN_PASSWORD` | Password for the initial seeded Admin account (`SEED_ADMIN_EMAIL`) |

### 2. Run with Docker Compose (Recommended)

```bash
# Build and start MySQL + API
docker compose up -d --build

# Follow API logs (migrations & initial Admin seed run automatically)
docker compose logs -f api

# Stop containers (database data persists in the `reservecore_mysql_data` volume)
docker compose down
```

- **API Base URL:** `http://localhost:8080`
- **Interactive Scalar API UI (Development):** `http://localhost:8080/scalar/v1`
- **Health Check:** `GET http://localhost:8080/health`
- **OpenAPI Spec (Development):** `GET http://localhost:8080/openapi/v1.json`

> To wipe persisted database data completely, run `docker compose down -v`.

### 3. Run Locally with the .NET 10 SDK

```bash
# Start only the MySQL database container
docker compose up -d mysql

# Run the API locally (loads `.env`, applies EF migrations, and seeds Admin automatically)
dotnet run
```

When running locally via `dotnet run`, the default HTTP URL is `http://localhost:5287`.

---

## REST API Endpoints

| Method | Endpoint | Auth | Description |
| --- | --- | --- | --- |
| `GET` | `/health` | Public | Health check endpoint |
| `POST` | `/api/auth/register` | Public | Register a new `User` account and return a JWT |
| `POST` | `/api/auth/login` | Public | Authenticate (`User` or `Admin`) and return a JWT |
| `POST` | `/api/resources` | `Admin` | Create a resource and its `AvailabilityRules` |
| `PUT` | `/api/resources/{id}` | `Admin` | Update a resource & rules with `RowVersion` / `If-Match` optimistic concurrency (`409` on stale version) |
| `DELETE` | `/api/resources/{id}` | `Admin` | Soft-deactivate a resource (`IsActive = false`, blocked with `409` if upcoming confirmed bookings exist) |
| `GET` | `/api/resources` | Public | List active resources (or filter free resources via `?from=...&to=...&type=...&minCapacity=...`) |
| `GET` | `/api/resources/{id}` | Public | Get details and operating rules for a single resource (returns `ETag` with `RowVersion`) |
| `GET` | `/api/resources/{id}/slots?date=YYYY-MM-DD` | Public | Dynamically compute free windows and bookable slots for a given UTC date |
| `POST` | `/api/bookings` | `User` / `Admin` | Create a booking (**requires `Idempotency-Key` header**) |
| `GET` | `/api/bookings` | `Admin` | Paginated admin list of all bookings with `resourceId`, `userId`, `status`, `from`, `to` filters |
| `GET` | `/api/bookings/me` | `User` / `Admin` | List the authenticated user's bookings (optional `?status=Confirmed\|Cancelled`) |
| `PATCH` | `/api/bookings/{id}/cancel` | Owner / `Admin` | Cancel a booking if within the resource's cancellation deadline |

### Example: Idempotent Booking Request

```bash
curl -X POST http://localhost:8080/api/bookings \
  -H "Authorization: Bearer <YOUR_JWT_TOKEN>" \
  -H "Idempotency-Key: booking-2026-12-21-1000-v1" \
  -H "Content-Type: application/json" \
  -d '{
    "resourceId": 1,
    "startUtc": "2026-12-21T10:00:00Z",
    "endUtc": "2026-12-21T11:00:00Z"
  }'
```

A full set of ready-to-run requests is also available in [ReserveCore.http](ReserveCore.http).

---

## Running Tests & CI

The solution includes **42 unit and HTTP integration tests** covering UTC parsing, dynamic slot calculation, MySQL `FOR UPDATE` lock SQL, expired idempotency key batch cleanup, RBAC, `RowVersion`/`ETag` resource updates, resource deactivation guards, paginated admin booking queries, Scalar/OpenAPI spec generation, half-open intervals, `Idempotency-Key` replay (`201`) and mismatch (`422`), parallel double-booking prevention (`1 × 201` vs `5 × 409`), and cancellation deadline enforcement (`409`).

```bash
dotnet test
```

Every push and pull request to `main` automatically runs the GitHub Actions CI pipeline ([ci.yml](.github/workflows/ci.yml)), verifying `.NET 10` Release build, all automated tests, `docker compose config`, and multi-stage `Dockerfile` build.
