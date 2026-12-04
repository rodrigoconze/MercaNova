---
name: backend
description: Cómo agregar o modificar endpoints, servicios, entidades y migraciones en el backend ASP.NET Core de MercaNova (módulos Catalog, Search, Cart, Checkout, Voice, Importer, Observability). Usar al implementar o cambiar cualquier funcionalidad del backend que no sea el agente del producto (para eso, skill `assistant`).
---

# Skill: backend (MercaNova)

Complementa `AGENTS.md` (reglas no negociables y convenciones) con el **procedimiento**. Para tests usá la skill `testing`; para revisar, `code-review`. Si el cambio toca tools, skills, guardrails o el loop del agente, usá la skill `assistant`.

## 1. Orden de trabajo
1. **Requerimiento y decisión.** Ubicá el RF/RNF en `docs/letra.pdf` y la decisión en `docs/decisiones.md`. Si lo que vas a hacer la contradice, preguntá antes.
2. **Contrato primero.** Si se agrega o cambia un endpoint, request, response o `code` de error, se actualiza `docs/openapi.yaml` **en el mismo cambio**. El código sigue al contrato, no al revés.
3. **Modelo de datos** (si hace falta): entidad + configuración + migración (§4).
4. **Servicio** con la lógica de negocio (§3) y sus **logs** (§6): qué eventos deja registrados.
5. **Endpoint** fino que valida la forma de la entrada y delega en el servicio (§2).
6. **Registro** en DI y en `Program.cs` a través de una extensión del módulo.
7. **Tests** (skill `testing`): unit para reglas puras, integración para SQL y HTTP.
8. **Docs:** `.env.example` si hay variables nuevas; `AGENTS.md` si cambió un comando.

## 2. Estructura de un módulo
Un módulo es una carpeta en `backend/MercaNova.Api/<Modulo>/` con namespace `MercaNova.Api.<Modulo>`:
```
Cart/
  CartEndpoints.cs      // static class: MapCartEndpoints(this IEndpointRouteBuilder)
  CartService.cs        // lógica de negocio; sealed class, inyectada por DI
  CartDtos.cs           // records de request/response (forma exacta del contrato)
  CartErrors.cs         // codes estables del módulo (opcional)
  CartModule.cs         // AddCartModule(this IServiceCollection)
```
Patrón de referencia: `Observability/HealthEndpoints.cs`.

- **Minimal APIs**, sin controllers. Agrupá las rutas con `app.MapGroup("/api/cart")` y nombrá cada endpoint con `.WithName(...)`, usando el `operationId` del contrato si existe.
- El endpoint solo hace binding, validación de forma, lectura de `X-Session-Id` y mapeo del resultado del servicio a `Results.*`. **Nada de reglas de negocio ni SQL en el endpoint.**
- Los DTOs son `sealed record` con nombres en camelCase en JSON (el default de System.Text.Json web). No expongas entidades de EF en la API.
- Enums del contrato en mayúsculas (`SHIPPING`, `PICKUP`): serializalos como string con el mismo valor.
- `CancellationToken` como último parámetro de todo handler y método de I/O, propagado hasta EF/Npgsql.

## 3. Servicios, resultados y errores
- La lógica vive en el servicio y es testeable sin HTTP.
- Errores esperados (stock insuficiente, preview vencido, producto inactivo) **no son excepciones**: el servicio devuelve un resultado con el `code` y el endpoint lo convierte en `ProblemDetails`. Las excepciones quedan para lo inesperado (las atrapa `UseExceptionHandler` → 500 con `traceId`).
- Respuesta de error: `Results.Problem(statusCode, title, detail, extensions: { ["code"] = "..." })`, con `title` y `detail` en español y aptos para mostrar.
- **Codes del contrato** (no inventes otros sin agregarlos a `openapi.yaml`):

| Status | Codes (según `openapi.yaml`) |
|---|---|
| 400 | `VALIDATION_ERROR` en query params, headers (`X-Session-Id`, `Idempotency-Key`) y JSON mal formado (+ `errors` por campo); `CONFIRMATION_REQUIRED` en `POST /orders` |
| 404 | `PRODUCT_NOT_FOUND` (**un producto inactivo responde 404**, como si no existiera), `CART_ITEM_NOT_FOUND`, `PREVIEW_NOT_FOUND`, `ORDER_NOT_FOUND`. Un recurso de otra sesión también responde 404 |
| 409 | `INSUFFICIENT_STOCK`, `OUT_OF_STOCK`, `CART_EMPTY`, `PREVIEW_EXPIRED`, `PREVIEW_USED`, `PREVIEW_NOT_CONFIRMABLE`, `CART_CHANGED`, `PRICE_CHANGED`, `PRODUCT_INACTIVE` (al confirmar), `INSUFFICIENT_STOCK_AT_WAREHOUSE` |
| 413 / 415 | audio demasiado grande / formato no admitido |
| 422 | `VALIDATION_ERROR` en el body; `EMPTY_TRANSCRIPTION` |
| 429 | `RATE_LIMITED` |
| 503 | `TRANSCRIPTION_UNAVAILABLE`; base caída en `/api/health` |

  Ante cualquier duda, manda el contrato. Un code o status nuevo se agrega primero en `openapi.yaml`.
- Validá rangos en el backend aunque el frontend ya los valide (cantidad 1–10, mensaje ≤ 1.000 caracteres, audio ≤ 2 MB).

## 4. Datos: EF Core, migraciones y SQL
- **EF Core + Npgsql** para entidades y consultas comunes. Un único `MercaNovaDbContext`; la configuración de cada entidad en una clase `IEntityTypeConfiguration<T>` dentro de su módulo.
- Convenciones de esquema: tablas y columnas en `snake_case` (`product_id`, `agent_runs`), dinero `numeric(10,2)` mapeado a `decimal`, fechas `timestamptz` con `DateTime` en UTC (o `DateTimeOffset`).
- pgvector: `UseVector()` en las opciones de Npgsql y `HasPostgresExtension("vector")` en el modelo. La dimensión depende del modelo de embeddings (D3), y `product_embeddings` tiene clave (`product_id`, `model`).
- **Migraciones EF Core** para todo cambio de esquema; nunca se edita una migración ya commiteada, se agrega otra. El backend las aplica al arrancar (D18).
  ```bash
  dotnet tool restore    # dotnet-ef con la versión fijada en dotnet-tools.json (alineada con EF Core)
  dotnet ef migrations add <NombreEnPascalCase> --project backend/MercaNova.Api --output-dir Persistence/Migrations
  dotnet ef migrations remove --project backend/MercaNova.Api    # solo si no se commiteó
  ```
  Revisá el SQL generado (`dotnet ef migrations script`) antes de darlo por bueno.
- **SQL explícito con Npgsql/`FromSql`** solo donde EF no expresa bien la operación, siempre parametrizado:
  - búsqueda con filtros + `ORDER BY embedding <=> @q` (D4) y full-text sin LLM;
  - bloqueo del checkout: `SELECT … FROM inventory WHERE … ORDER BY product_id, warehouse_id FOR UPDATE` dentro de la transacción de la orden (D13).
- **Toda consulta que liste, busque, recomiende o venda filtra `active = true` en SQL**, no en memoria.
- Precio y stock se leen en el momento de la operación; nunca se cachean entre requests ni se toman del índice RAG.
- Lecturas sin tracking (`AsNoTracking()`) y proyección directa a DTOs; evitá N+1 con `Include` o una proyección.

## 5. Configuración y sesión
- Opciones tipadas con `AddOptions<T>().Bind(...).ValidateDataAnnotations().ValidateOnStart()` (ver `Configuration/LlmOptions.cs`). Toda variable nueva va a `.env.example` con un valor de ejemplo vacío o ficticio.
- `X-Session-Id` es obligatorio en todas las rutas salvo `/api/health`: se lee en un solo lugar (filtro de endpoint o servicio de sesión) y se valida que sea un UUID. Los servicios reciben la sesión ya resuelta.
- Logs: ver §6.

## 6. Logs (D15)
Todo cambio de backend se pregunta **qué hay que poder reconstruir después** (en la demo, en un bug, en el video de entrega) y deja esos eventos en el log. Los logs salen en JSON por consola (`docker compose logs api`).

**Niveles**
| Nivel | Cuándo |
|---|---|
| `Information` | Evento de negocio que cambia estado o que se quiere reconstruir: orden creada, preview generado, importación, arranque. Uno por operación, no uno por ítem. |
| `Warning` | Algo salió mal pero el sistema siguió: orden rechazada (con su `code`), dependencia degradada (base caída en health, LLM sin key), reintento o fallback del modelo, guardrail que rechazó una respuesta. |
| `Error` | Falla inesperada que se loguea **una sola vez**, en el lugar que la maneja. Las excepciones no atrapadas ya las registra `UseExceptionHandler`: no hagas `catch { log; throw; }`. |
| `Debug` | Detalle para diagnosticar (argumentos, conteos intermedios). No se ve en producción. |

Los 4xx de validación (`VALIDATION_ERROR`, sesión inválida) no se loguean: el ProblemDetails ya le explica el problema al cliente.

**Reglas**
- `ILogger<T>` inyectado y **plantillas estructuradas**, con propiedades en PascalCase: `logger.LogInformation("Order {OrderNumber} created: {ItemCount} items, {Total} USD", ...)`. Nunca interpolación (`$"..."`) ni concatenación: se pierden las propiedades del JSON.
- Mensajes en **inglés** (son técnicos, como los identificadores). Lo que ve el usuario va en el ProblemDetails, en español.
- La excepción va como primer argumento: `logger.LogError(ex, "...")`. No pongas `ex.Message` en la plantilla.
- Identificadores sí: `SessionId`, `ProductId`, `OrderNumber`, `PreviewId`, `RunId`, `Code`. **Nunca:** nombre, email, teléfono o dirección del checkout, API keys, connection strings ni el texto completo de prompts o respuestas del modelo (eso va resumido en `agent_steps`).
- Correlación: no agregues `traceId` a mano. El JSON incluye los scopes de ASP.NET Core (`TraceId`, `RequestPath`), que es el mismo `traceId` del ProblemDetails. Usá `logger.BeginScope` solo si varias líneas comparten un id que no está en el request.
- En operaciones lentas o críticas (transacción de la orden, llamada al LLM, transcripción, búsqueda) incluí `ElapsedMs`, medido con `Stopwatch.GetTimestamp()` / `Stopwatch.GetElapsedTime(...)`.
- Volumen: nada de logs dentro de loops por fila o por ítem. Un resumen al final, como en la importación. No subas el nivel de `Microsoft.EntityFrameworkCore.Database.Command` (queda en `Warning` en `appsettings.json`).

**Eventos mínimos por módulo** (si tocás el módulo y falta alguno, agregalo)
| Módulo | Evento | Nivel | Propiedades |
|---|---|---|---|
| Importer | migraciones aplicadas; dataset importado u omitido | Information | conteos |
| Importer | dataset inválido | Error | cantidad de errores (el detalle va en la excepción) |
| Checkout | preview generado | Information | `PreviewId`, `SessionId`, `LineCount`, `Total`, `CanConfirm` |
| Checkout | orden creada | Information | `OrderNumber`, `SessionId`, `ItemCount`, `Total`, `FulfillmentMethod`, `ElapsedMs` |
| Checkout | orden rechazada | Warning | `Code`, `PreviewId`, `SessionId` |
| Checkout | `Idempotency-Key` repetida (devuelve la misma orden) | Information | `OrderNumber`, `IdempotencyKey` |
| Search | modo usado y caída a full-text por falta de LLM | Debug / Warning | `SearchMode`, `ResultCount`, `ElapsedMs` |
| Assistant | fin de un turno | Information | `RunId`, `StopReason`, `Steps`, `InputTokens`, `OutputTokens`, `ElapsedMs` |
| Assistant | reintento, fallback, guardrail que rechaza | Warning | `RunId`, `Model`, `Attempt`, `Reason` |
| Voice | transcripción | Information / Warning si falla | `DurationMs`, `ElapsedMs`, `Code` |
| Observability | base no disponible en health | Warning | — |

Los logs no reemplazan a `agent_runs` / `agent_steps`: la traza del agente se guarda en la base (skill `assistant`) y el log solo deja el resumen.

## 7. Verificación
```bash
dotnet build backend/MercaNova.slnx            # warnings = errores
dotnet test --solution backend/MercaNova.slnx
docker compose up --build                       # para probar el endpoint real (api en :5000)
```
Probá el endpoint a mano con `curl` incluyendo `-H "X-Session-Id: <uuid>"` y revisá que el error tenga `code` y `traceId`.

Revisá también los logs del cambio: `docker compose logs api | grep <Evento>` después de ejercitarlo.

## 8. Al terminar
Informá qué endpoints, entidades y migraciones cambiaron, qué eventos se loguean, si se actualizó el contrato y cómo verificarlo. Después pasá la skill `code-review`.
