# MercaNova — AI Shopping Assistant

Prototipo de e-commerce con asistente de compras con IA. Obligatorio de Sistemas de Soporte de Decisión (ORT, 2026).

## Requisitos
- Docker Engine con el plugin Compose (v2 o superior).
- Opcional, para desarrollar sin Docker: .NET SDK 10 y Node.js 24.15 o superior.

## Ejecutar con Docker (recomendado)
```bash
git clone <url-del-repo> mercanova && cd mercanova
cp .env.example .env        # completar GEMINI_API_KEY para habilitar el asistente
docker compose up --build
```
- UI: http://localhost:8080
- API: http://localhost:5000/api/health

Sin `.env`, o sin `GEMINI_API_KEY`, la aplicación arranca igual en **modo degradado**: funciona todo menos el asistente y la voz, y `/api/health` devuelve `"status": "degraded"`.

Para detener: `docker compose down`. Para borrar también los datos: `docker compose down -v`.

### Variables de entorno
Todas están documentadas en [`.env.example`](.env.example). Las principales:

| Variable | Default | Para qué |
|---|---|---|
| `GEMINI_API_KEY` | vacío | Key de Gemini ([AI Studio](https://aistudio.google.com/apikey)). |
| `LLM_PROVIDER` | `gemini` | `gemini` u `ollama`. |
| `GEMINI_CHAT_MODEL`, `GEMINI_FALLBACK_CHAT_MODEL`, `GEMINI_EMBEDDING_MODEL`, `GEMINI_TRANSCRIPTION_MODEL` | ver `.env.example` | Modelos configurables. |
| `FRONTEND_PORT`, `API_PORT`, `DB_PORT` | 8080, 5000, 5432 | Puertos del host. |

### Usar un modelo local (Ollama), opcional
El asistente puede funcionar con un modelo local, sin key de Gemini. La voz sigue necesitando Gemini.

**Opción A: contenedor incluido**
```bash
# en .env: LLM_PROVIDER=ollama  y  OLLAMA_BASE_URL=http://ollama:11434
docker compose --profile ollama up --build -d
docker compose exec ollama ollama pull llama3.1
docker compose exec ollama ollama pull nomic-embed-text
```

**Opción B: Ollama ya instalado en la máquina**
```bash
# en .env: LLM_PROVIDER=ollama  y  OLLAMA_BASE_URL=http://host.docker.internal:11434
# Ollama del host tiene que escuchar en todas las interfaces (OLLAMA_HOST=0.0.0.0)
docker compose up --build
```
Los modelos locales chicos son más lentos sin GPU y suelen usar peor los tools que Gemini.

## Desarrollo sin Docker para la app
```bash
docker compose up -d db                                  # solo la base
export ConnectionStrings__Default="Host=localhost;Port=5432;Database=mercanova;Username=mercanova;Password=change-me-local-only;GSS Encryption Mode=Disable"
export Gemini__ApiKey=...                                # opcional
dotnet tool restore                                      # herramientas locales (dotnet-ef, para migraciones)
dotnet run --project backend/MercaNova.Api               # API en http://localhost:5000
cd frontend && npm ci && npm start                       # SPA en http://localhost:4200 (proxy /api → :5000)
```

## Tests
```bash
dotnet test --solution backend/MercaNova.slnx   # unit + integración (la integración levanta Postgres con Testcontainers: requiere Docker)
cd frontend && npx ng test --watch=false        # frontend (Vitest)
```

## Estructura
```
backend/    API .NET 10 + tests (unit, integración) + evals
frontend/   SPA Angular 22 (nginx en Docker)
data/       dataset provisto por la cátedra
docs/       decisiones de diseño, uso de IA, propuesta y contrato de la API
.claude/    skills del coding agent (testing, code-review)
AGENTS.md   reglas del proyecto para coding agents
```

## Documentación
- [Decisiones de diseño](docs/decisiones.md)
- [Contrato de la API (OpenAPI)](docs/openapi.yaml)
- [Uso de IA](docs/uso-ia.md)
- [Reglas para coding agents](AGENTS.md)
