# AGENTS.md — MercaNova

Reglas generales del proyecto para cualquier coding agent (Claude Code, Codex, Cursor, etc.) y para las personas del equipo.

## Qué es
Prototipo académico "AI Shopping Assistant" (obligatorio de Sistemas de Soporte de Decisión, ORT). Es un e-commerce con catálogo, asistente conversacional con tools y RAG, entrada por voz, carrito, checkout con confirmación y órdenes. Entrega: **08/12/2026 21:00**.

Documentos fuente (leelos antes de cambiar comportamiento):
- `docs/letra.pdf`: requerimientos RF-01..18, RNF-01..07, entregables y rúbrica.
- `docs/decisiones.md`: decisiones aprobadas (D1..D18). **No contradecirlas sin acordarlo con el equipo.**
- `docs/openapi.yaml`: contrato de la API. Si cambia un endpoint, se actualiza el contrato en el mismo cambio.

## Stack
- Backend: ASP.NET Core **.NET 10** (solución `backend/MercaNova.slnx`, versiones de paquetes centralizadas en `backend/Directory.Packages.props`, warnings como errores), EF Core + Npgsql + pgvector, Microsoft.Extensions.AI (`IChatClient`, `IEmbeddingGenerator`).
- LLM: Gemini por defecto (`Google.GenAI`); Ollama opcional (`OllamaSharp`). Se elige con `LLM_PROVIDER`.
- Frontend: **Angular 22** (standalone components, signals, tests con Vitest) + **Tailwind CSS v4** (D19).
- Tests backend: xUnit v3 sobre Microsoft.Testing.Platform (habilitado en `global.json` de la raíz).
- Base: PostgreSQL 18 + pgvector (`pgvector/pgvector:0.8.7-pg18`).
- Ejecución: `docker compose up` desde la raíz.

## Estructura
```
backend/   MercaNova.Api (módulos: Catalog, Search, Cart, Checkout, Assistant, Voice, Importer, Observability)
           MercaNova.Tests.Unit · MercaNova.Tests.Integration · MercaNova.Evals
frontend/  app Angular
data/      dataset xlsx (solo lectura)
evals/     golden dataset y reportes
docs/      decisiones, uso de IA, propuesta y diagramas
.claude/skills/  skills de desarrollo para Claude Code
.agents/skills/  skills de desarrollo para Codex
```

## Comandos
```bash
docker compose up --build                    # app completa (frontend :8080, api :5000, db :5432)
docker compose --profile ollama up --build   # variante con modelo local
dotnet test --solution backend/MercaNova.slnx            # unit + integración (integración requiere Docker)
dotnet run --project backend/MercaNova.Api              # API local en :5000 (requiere ConnectionStrings__Default)
dotnet tool restore                                     # instala dotnet-ef con la versión fijada en dotnet-tools.json
dotnet run --project backend/MercaNova.Evals            # evals: requiere API key, consume cuota
cd frontend && npm start                                # SPA en :4200 con proxy /api → :5000
cd frontend && npx ng test --watch=false                # tests del frontend (Vitest)
```
Si un comando de esta lista cambia, actualizá esta sección.

## Reglas no negociables
1. **Precio y stock salen siempre del estado actual de la base**, nunca del modelo ni del índice RAG. Los embeddings no contienen precio, stock ni `active`.
2. **La orden y el descuento de stock van en una única transacción**, con bloqueo de filas de `inventory` en orden determinístico (`product_id`, `warehouse_id`).
3. **La confirmación de compra se exige en el backend** (`previewId` vigente + `confirm: true`). El agente **no tiene ni tendrá** un tool que cree órdenes.
4. **El modelo no presenta datos que no vengan de un tool.** Specs vacías = "sin dato", nunca "No". No se infiere información que el dataset no tiene (p. ej. comodidad de auriculares).
5. Productos **inactivos**: se importan, pero no se muestran, no se buscan, no se recomiendan y no se venden. El filtro se aplica en SQL.
6. Los productos se identifican por `product_id` (hay nombres repetidos).
7. Auriculares: tipo y conectividad salen de las specs (`Form Factor`, `Wireless`), no de `subcategory` (D4, D5).
8. **Nunca versionar secretos.** El repo es público. Configuración solo por variables de entorno; documentar cada variable nueva en `.env.example`.
9. No usar datos reales de tarjetas. El checkout no tiene campos de pago.
10. **No hacer commits ni push sin aprobación explícita del equipo.**

## Convenciones
- Código e identificadores en **inglés**. Commits, documentación, textos de UI y mensajes al usuario en **español**.
- Backend: un módulo = una carpeta con endpoints, servicios y DTOs; la lógica de negocio vive en servicios, no en endpoints. Errores con `ProblemDetails` y un `code` estable (ver contrato).
- Async de punta a punta; `CancellationToken` en toda operación de I/O.
- Montos con `decimal` (C#) / `numeric(10,2)` (SQL). Nunca `double` para dinero.
- Fechas en UTC.
- Logs estructurados con `ILogger<T>` (D15): todo cambio de backend deja registrados sus eventos de negocio y fallas, sin datos personales ni secretos. Niveles, reglas y eventos mínimos por módulo en la skill `backend` (§6).
- Frontend: servicios por recurso de la API, componentes standalone, sin lógica de negocio que duplique al backend (el backend valida siempre).
- No agregar dependencias sin justificarlo en el PR o cambio; preferir lo que ya trae .NET o Angular.
- Verificar versiones y nombres de modelos y librerías en su documentación oficial, no de memoria.

## Agente del producto (Assistant)
- Loop propio con `MaxSteps`, timeout por turno, reintentos con backoff, modelo de fallback y `stop_reason` registrado (D6).
- Tools: `search_products`, `get_product_details`, `compare_products`, `get_cart`, `add_to_cart`, `edit_cart_item`, `undo_cart_change`. Cada tool valida sus argumentos y recibe la sesión desde el contexto de la request, nunca como argumento del modelo (D7).
- Respuesta final con structured output + guardrail de salida (D8). Las skills del producto están en `backend/MercaNova.Api/Assistant/Skills/*.md`.
- Toda ejecución deja traza en `agent_runs` / `agent_steps` (D15).

## Skills del coding agent

Codex carga las skills del proyecto desde `.agents/skills/<nombre>/SKILL.md`. Claude Code usa `.claude/skills/<nombre>/SKILL.md`. Si cambia una instrucción compartida, actualizá ambas copias.

- **`backend`**: endpoints, servicios, entidades, migraciones EF Core y errores.
- **`frontend`**: pantallas, componentes y servicios Angular, manejo de errores y Tailwind.
- **`assistant`**: tools, skills del producto, loop, guardrails y trazas del agente.
- **`testing`** y **`code-review`**: ver abajo.

## Testing
Usá la skill **`testing`** para agregar o modificar tests. Resumen:
- Las reglas de negocio críticas (stock, confirmación, transacción, guardrails, loop del agente) necesitan test.
- Los tests no llaman a servicios externos: para el LLM se usa un `IChatClient` falso.
- Los evals con el modelo real van en `MercaNova.Evals`, no en los tests.

## Definición de terminado
Un cambio está terminado cuando:
1. compila sin warnings nuevos, y los tests afectados existen y pasan;
2. se revisó con la skill **`code-review`**, que incluye la revisión de secretos;
3. si cambió una decisión, la API o un comando, se actualizó `docs/decisiones.md`, `docs/openapi.yaml` o este archivo;
4. si se usó una herramienta de IA nueva o en un contexto que no figura en `docs/uso-ia.md`, se actualizó ese documento.

## Forma de trabajo con el coding agent
El trabajo se hace en pasos chicos. Al cerrar cada tarea, el agente informa **qué cambió, cómo verificarlo y qué decisiones se tomaron**, y espera aprobación. Si una consigna es ambigua o contradice este archivo, se pregunta antes de asumir.
