# SmartFactory CMMS

A full-stack **Computerized Maintenance Management System (CMMS)** backed by a live industrial digital twin and an embedded **ONNX predictive maintenance model**.

Instead of mocking charts with fake frontend data, a `.NET 8` backend runs a continuous physics simulation for each machine, streams telemetry over **Redis + SignalR**, persists batched history to **SQL Server**, accepts real physical **IoT/PLC** HTTP telemetry, and scores 7-day hourly sensor windows with a **PyTorch CNN-GRU neural network** running natively in C# via `Microsoft.ML.OnnxRuntime`.

![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4?style=flat-square&logo=dotnet&logoColor=white)
![React 19](https://img.shields.io/badge/React-19-149ECA?style=flat-square&logo=react&logoColor=white)
![TypeScript](https://img.shields.io/badge/TypeScript-5.7-3178C6?style=flat-square&logo=typescript&logoColor=white)
![ONNX Runtime](https://img.shields.io/badge/ONNX_Runtime-1.32-005CED?style=flat-square&logo=onnx&logoColor=white)
![Redis](https://img.shields.io/badge/Redis-7.4-DC382D?style=flat-square&logo=redis&logoColor=white)
![SQL Server](https://img.shields.io/badge/SQL_Server-EF_Core_8-CC2927?style=flat-square&logo=microsoftsqlserver&logoColor=white)

<p align="center">
  <img src="docs/media/CMMS.gif" alt="SmartFactory CMMS Demo" width="100%" />
</p>

---

## Why I Built This

Most maintenance dashboard demos stop at static CRUD tables or random `setInterval()` numbers in the browser. I wanted to build something closer to how a real shop-floor platform behaves:

- **Machines affect each other** — if one station on a sequential production line overheats or trips, the whole line halts, output drops to `0 units/h`, and upstream/downstream machines idle-cool.
- **Telemetry is decoupled from the database** — live 1 Hz updates go through Redis and SignalR WebSockets, while SQL Server writes are buffered and batched via Redis Streams so database I/O stays flat under load.
- **Predictive maintenance actually predicts** — beyond rule-based thresholds, a multi-task neural network trained on 1,500 simulated multi-week machine lifecycles runs directly inside the ASP.NET Core process (~1 ms per machine on CPU) to estimate 24h / 72h failure probabilities and fault types.
- **Real hardware works alongside simulated twins** — any machine can be registered as a physical IoT/PLC asset with a one-time SHA-256 hashed `X-Device-Key` for direct HTTP ingestion.

---

## Core Modules

- **Live Operations Dashboard** — Plant-wide command center with active critical alerts, rolling plant power load, hall health heatmap, live production line status, quick operator triage dock (`Dispatch Tech`, `Recover Unit`, `View Details`), and a floating Simulation Lab drawer.
- **Production Lines & Flow Logic** — Sequential station chains mapped to manufactured product SKUs, animated conveyor states, bottleneck throughput calculation, and per-line OEE / energy drill-down views.
- **Machine Fleet & Diagnostics** — Stress Radar scatter view and Sparkline Cards covering both simulated twins and physical IoT devices. Single-machine pages include live `60s` / `1H` / `24H` Chart.js plots, custom alert thresholds, slide-over live fault injection, and one-click A4 PDF technical dossiers.
- **Physics Simulation Control Room** — Direct control over the backend 100 ms physics loop: one-click plant presets (`Demo Showcase`, `All Stable`, `Aging Fleet`, `Plant Chaos`), independent per-line auto-repair toggles, and live editing of 17 per-machine physics parameters.
- **Incidents & Maintenance Kanban** — Automatic Warning/Critical incident logging with captured sensor snapshots, deep-linked work orders, and a drag-and-drop Kanban workflow (`Open` → `In Progress` → `Review` → `Resolved`) with technician dispatch.
- **Analytics & Predictive Health** — Multi-day (`7d` / `30d` / `90d`) energy and output trends, `7×24` fault heatmaps, OEE concentric rings, CSV export, and fleet-wide Hybrid + ONNX predictive health scoring.
- **RBAC, Sessions & Demo Safety** — JWT access tokens + rotating refresh tokens with security-stamp revocation across `SuperAdmin`, `HallAdmin`, and `Technician` scopes, hall isolation, configurable SQL telemetry retention purging, and scheduled Demo Mode soft resets.
- **Interactive Project Guide & Dark Mode** — First-time visitors get a lightweight, one-click-dismissible bottom guide bar (`Tour` and `Page` modes) plus full Light / Carbon Obsidian Dark theme support.

---

## Architecture

```mermaid
flowchart LR
    subgraph Sources["Telemetry Sources"]
        Sim["100ms Physics Worker\n(.NET BackgroundService)"]
        IoT["Physical IoT / PLC\n(POST /api/telemetry/ingest\nX-Device-Key)"]
    end

    subgraph Realtime["Real-Time & Buffering"]
        RedisState["Redis Live State\n& Pub/Sub"]
        RedisStream["Redis Streams\n(History Queue)"]
        SignalR["SignalR TelemetryHub\n(WebSockets)"]
    end

    subgraph Core["ASP.NET Core 8 API"]
        Rest["REST Controllers\n(JWT + RBAC)"]
        Batch["Batched SQL Writer\n& Retention Worker"]
        PdM["PredictiveHealthService\n(Hybrid Score + ONNX)"]
        Onnx["OnnxFailurePredictionService\n(failure_predictor_v1.onnx)"]
    end

    SQL[("SQL Server\n(EF Core 8)")]
    UI["React 19 + TypeScript SPA\n(Vite, Tailwind v4, Chart.js)"]

    Sim --> RedisState
    Sim --> RedisStream
    IoT --> Rest
    Rest --> RedisState
    Rest --> SQL

    RedisState --> SignalR --> UI
    RedisStream --> Batch --> SQL
    UI <--> Rest
    Rest --> PdM
    PdM <--> SQL
    PdM --> Onnx
```

---

## Predictive Maintenance & ONNX Model

The predictive engine combines two complementary layers inside `PredictiveHealthService`:

1. **Long-term Lifecycle & Hybrid Health (`0–100` score + planned overhaul RUL)** — Evaluates 24h and 15m normalized thermal/vibration exposure, convex mechanical wear, exponentially decayed 7-day incidents, scrap drift, and EWMA smoothing to prevent single-sample alert jitter.
2. **Short-term Neural Failure Forecast (`hourly-cnn-gru-v1.0` ONNX)** — Aggregates the last **7 days into 168 hourly buckets × 10 normalized features** (`avg/max/std` temperature, `avg/max/std` vibration, normalized power, warning ratio, hourly incidents, wear) and runs a Multi-Task **1D-CNN + GRU + Channel Attention** PyTorch model exported to ONNX.

### Unified Horizon Logic
Neural RUL regression heads trained on finite horizons naturally regress toward the dataset prior mean (~150h) on healthy machines. To avoid showing contradictory forecasts, short-term AI time-to-fault countdowns are gated behind calibrated failure thresholds (`P24h ≥ 45%` or `P72h ≥ 35%`):
- **Healthy machines** show `No fault imminent` in the 14-day neural forecast while preserving their long-term overhaul schedule (`Est. Time to Service`).
- **Degrading machines** fuse the active neural risk and RUL directly into `HealthScore`, `RiskLevel`, and `Est. Time to Service` so the gauge, watchlist, and AI card always agree.

### Model Evaluation (Holdout Test Set)

Trained on **1,500 multi-week machine lifecycles** (~578k hourly buckets generated by [`tools/DatasetGenerator`](tools/DatasetGenerator)) using [`ml/train_failure_predictor.ipynb`](ml/train_failure_predictor.ipynb), split strictly by `run_id` to prevent window leakage:

| Metric | Result |
| :--- | :---: |
| **24h Failure PR-AUC / ROC-AUC** | `0.9676` / `0.9974` |
| **72h Failure PR-AUC / ROC-AUC** | `0.9104` / `0.9516` |
| **24h Precision / Recall / F1** | `88.8%` / `90.3%` / `89.6%` |
| **Fault Classification Accuracy** (4 classes) | `93.62%` |
| **Healthy Machine False Alarm Rate (24h)** | `0.0%` |
| **Average Early Warning Lead Time** | `57.8 hours` |
| **Near-Fault RUL MAE** | `36.17 hours` |
| **C# vs. Python ONNX Golden Parity** | Verified in xUnit (`< 1e-3`) |

---

## Tech Stack

| Layer | Technologies |
| :--- | :--- |
| **Backend** | C# 12, .NET 8, ASP.NET Core Web API, SignalR, Serilog, Swashbuckle (Swagger) |
| **Data & Streaming** | SQL Server, Entity Framework Core 8, Redis 7.4 (`StackExchange.Redis`, Redis Streams) |
| **Machine Learning** | PyTorch (training), `Microsoft.ML.OnnxRuntime` 1.32 (in-process C# CPU inference) |
| **Frontend** | React 19, TypeScript 5.7, Vite 8, Tailwind CSS 4, Chart.js 4, React Router 7, Lucide Icons, MUI |
| **Testing** | xUnit (`163` backend unit, security, physics & ONNX parity tests), Node built-in test runner (`22` UI telemetry tests) |

---

## Repository Structure

```text
smart-factory-cmms/
├── api/                        # ASP.NET Core 8 Web API, SignalR hubs, physics workers
│   ├── Controllers/            # REST endpoints (Auth, Dashboard, Machines, Lines, Analytics, etc.)
│   ├── Data/                   # EF Core DbContext, migrations, DatabaseSeeder (incl. 7d history)
│   ├── ML/                     # OnnxFailurePredictionService + exported ONNX model & golden tests
│   ├── Security/               # JWT secret validation, device key hashing, RBAC helpers
│   ├── Services/               # PredictiveHealthService, Analytics, WorkOrders, Incidents
│   └── Simulation/             # 100ms physics engine, Redis state/stream workers, factory presets
├── ui/                         # React 19 + TypeScript + Vite SPA
│   └── src/
│       ├── components/         # Dashboard, Lines, Machines, Simulation, Maintenance, Analytics, Guide
│       ├── context/            # Auth, Factory scope, Theme, SignalR, ProjectGuide contexts
│       ├── hooks/              # Real-time telemetry subscription & state merging
│       └── services/           # Axios API client & domain service modules
├── tests/
│   ├── Api.Tests/              # 163 xUnit tests (incl. OnnxFailurePredictionTests golden parity)
│   └── ui/                     # 22 telemetry series & live-merge unit tests
├── tools/DatasetGenerator/     # .NET synthetic multi-week lifecycle generator for ML training
├── ml/                         # PyTorch Colab/GPU training notebook (train_failure_predictor.ipynb)
├── docs/                       # Media assets & documentation
└── compose.simulation.yaml     # Hardened local/production Redis 7.4 container definition
```

---

## Running Locally

### Prerequisites
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- [Node.js 20+](https://nodejs.org/)
- [SQL Server](https://www.microsoft.com/en-us/sql-server/sql-server-downloads) (LocalDB, Express, or Docker)
- [Docker](https://www.docker.com/) (for Redis — or a local Redis 7 instance)

### 1. Start Redis
```bash
docker compose -f compose.simulation.yaml up -d
```

### 2. Configure & Run the Backend API
Set your SQL Server connection string and a JWT signing key (at least 32 characters) using .NET User Secrets so credentials never end up in git:

```bash
cd api
dotnet user-secrets set "ConnectionStrings:DefaultConnection" "Server=(localdb)\mssqllocaldb;Database=SmartFactoryCMMS;Trusted_Connection=True;TrustServerCertificate=True;"
dotnet user-secrets set "Jwt:SecretKey" "replace-this-with-a-random-32-plus-char-secret-key"

dotnet ef database update
dotnet run
```

The API listens on `http://localhost:5231` (HTTPS `https://localhost:7096`) with Swagger at `/swagger`.
On first startup, `DatabaseSeeder` automatically populates factory halls, production lines, machines, work shifts, demo accounts, and 7 days of hourly telemetry history so both charts and ONNX forecasts work immediately.

### 3. Configure & Run the Frontend
Create `ui/.env`:
```env
VITE_API_BASE_URL=http://localhost:5231/api
```

Then install dependencies and start Vite:
```bash
cd ui
npm install
npm run dev
```

Open the URL printed by Vite (default `http://localhost:5173`).

### Seeded Demo Accounts
| Role | Email | Password |
| :--- | :--- | :--- |
| **SuperAdmin** | `admin@smartfactory.com` | `TestPassword123!` |
| **Technician** | `technician@smartfactory.com` | `TestPassword123!` |

---

## Running Tests

**Backend (163 xUnit tests — physics, RBAC, telemetry, predictive health & ONNX Python parity):**
```bash
dotnet test tests/Api.Tests/Api.Tests.csproj
```

**Frontend (TypeScript check, production bundle & 22 telemetry series tests):**
```bash
cd ui
npx tsc --noEmit
npm run build
npm run test:telemetry
```

---

## Retraining the ONNX Model (Optional)

The repository already ships with the trained weights in [`api/ML/Models/failure_predictor_v1.onnx`](api/ML/Models/failure_predictor_v1.onnx), so you do **not** need Python or a GPU to run the app. If you want to regenerate the dataset or retrain the model:

1. Generate fresh multi-week hourly lifecycles (`ml/data/factory_hourly_lifecycles.csv`):
   ```bash
   dotnet run --project tools/DatasetGenerator -c Release -- --runs 1500 --output ml/data/factory_hourly_lifecycles.csv
   ```
2. Open [`ml/train_failure_predictor.ipynb`](ml/train_failure_predictor.ipynb) in Google Colab (T4/L4 GPU) or local PyTorch, upload the CSV, and run all cells.
3. Extract the exported `failure_predictor_v1.onnx`, `model_metadata.json`, and `golden_test_cases.json` into `api/ML/Models/` and run `dotnet test` to confirm numerical parity.

---

## License

This project is licensed under the MIT License — see [LICENSE](LICENSE) for details.
