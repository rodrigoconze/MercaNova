---
name: testing
description: Cómo agregar o modificar tests en MercaNova (xUnit unit, integración con Testcontainers/pgvector, tests de Angular) y cuándo usar evals en lugar de tests. Usar al implementar una funcionalidad, corregir un bug o cuando se pidan tests.
---

# Skill: testing (MercaNova)

## 1. Decidir qué tipo de prueba corresponde

| Qué se prueba | Tipo | Proyecto | Depende de |
|---|---|---|---|
| Regla de negocio pura (asignación de depósitos, totales, validaciones, guardrail de salida, validación de args de tools, armado del documento RAG) | **Unit** | `backend/MercaNova.Tests.Unit` | nada externo |
| Loop del agente (pasos, stop conditions, retries, fallback, permisos de tools) | **Unit** con `FakeChatClient` guionado | `MercaNova.Tests.Unit` | nada externo |
| SQL real: importación, búsqueda con filtros + pgvector, carrito, checkout, **concurrencia de stock**, endpoints HTTP | **Integración** | `backend/MercaNova.Tests.Integration` | Docker (Testcontainers con `pgvector/pgvector:0.8.7-pg18`) |
| Componentes y servicios Angular (carrito, checkout, chat) | **Frontend** | `frontend/` (Vitest, `HttpTestingController`) | nada externo (HTTP mockeado) |
| Calidad de respuestas del modelo real (task success, tool accuracy, grounding, latencia) | **Eval**, no test | `backend/MercaNova.Evals` + `evals/golden-dataset.json` | API key; consume cuota |

Regla: **ningún test llama a Gemini, a Ollama ni a internet.** Si para probar algo hace falta el modelo real, es un eval.

## 2. Procedimiento
1. **Identificá el comportamiento esperado** a partir del RF/RNF o de la decisión (`docs/decisiones.md`), no del código actual. Escribilo como una frase: "Dado X, cuando Y, entonces Z".
2. **Escribí casos positivos y de error.** Mínimo por regla crítica:
   - el camino feliz;
   - el límite exacto (p. ej. cantidad = stock disponible);
   - el límite excedido (cantidad = stock + 1);
   - el error esperado, con su `code` de ProblemDetails.
3. **Datos de prueba:** construilos en el test (builders) o con un subconjunto chico del dataset. No dependas del orden ni de conteos que cambien si cambia el seed. Los ids reales del dataset sirven para casos documentados (p. ej. `MN-HDP-0016` = activo sin stock, `MN-HDP-0013` = inactivo, `MN-SSD-0004`/`0008` = nombre repetido).
4. **Corré el test y verificá que falle por la razón correcta** antes de implementar o corregir (cuando aplique), y que pase después.
5. **Corré la suite afectada completa**, no solo el test nuevo.

## 3. Convenciones
- xUnit v3 (Microsoft.Testing.Platform). `CancellationToken` de los tests: `TestContext.Current.CancellationToken`. Nombre: `Method_State_ExpectedResult` (p. ej. `CreateOrder_StockChangedSincePreview_Returns409StockChanged`).
- Un comportamiento por test. Arrange / Act / Assert separados por una línea en blanco.
- Nada de `Thread.Sleep`; para concurrencia usá `Task.WhenAll` con N tareas reales contra la base.
- Montos con `decimal` y comparaciones exactas.
- Integración: un contenedor por clase de test (fixture compartida), base limpia por test (transacción revertida o truncate). Si Docker no está disponible, los tests de integración se saltan con un mensaje claro: no fallan en silencio ni se marcan como pasados.
- `FakeChatClient`: recibe una lista de respuestas guionadas (tool calls o respuesta final) y registra lo que recibió, para poder afirmar sobre los mensajes enviados al modelo.

## 4. Casos que siempre deben existir (no borrar sin acuerdo)
- Compra de la última unidad con 10 compras paralelas → exactamente 1 éxito y stock final 0, nunca negativo.
- `POST /orders` sin `confirm: true`, con preview vencido o ya usado → rechazado, y el stock no cambia.
- Cambio de precio entre el preview y la confirmación → 409 `PRICE_CHANGED`.
- Retiro en una sucursal sin stock suficiente → no se puede confirmar.
- La búsqueda nunca devuelve inactivos, productos sin stock (si `inStockOnly`) ni productos fuera de presupuesto.
- El guardrail de salida rechaza un `productId` que no vino de un tool y un monto USD que no coincide con la base.
- Loop del agente: se corta en `MaxSteps`, ante la misma tool con los mismos args repetida y ante un error no recuperable; usa el fallback después de los reintentos.
- Spec sin valor → se presenta como "sin dato".

## 5. Comandos
```bash
dotnet test --solution backend/MercaNova.slnx                              # todo
dotnet test --project backend/MercaNova.Tests.Unit                         # solo unit
dotnet test --solution backend/MercaNova.slnx --filter-class "*Checkout*"  # por clase (comodines)
dotnet test --solution backend/MercaNova.slnx --filter-method "*Stock*"    # por método
cd frontend && npx ng test --watch=false
```
Los tests de integración que necesitan Docker aparecen como **omitidos** (con el motivo) si Docker no está accesible.

## 6. Al terminar
Informá qué tests agregaste, qué comportamiento cubre cada uno y la salida resumida de la corrida (passed/failed/skipped). Si alguno se saltó (p. ej. por falta de Docker), decilo explícitamente.
