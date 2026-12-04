---
name: assistant
description: "Cómo agregar o modificar el agente del producto de MercaNova (módulo Assistant): tools, skills del producto, prompt de sistema, loop con MaxSteps/retries/fallback, structured output, guardrails de entrada y salida, memoria y trazas en agent_runs/agent_steps. Usar ante cualquier cambio en backend/MercaNova.Api/Assistant o en cómo el modelo accede a datos."
---

# Skill: assistant (MercaNova)

El agente es la parte del sistema con más riesgo: es donde el modelo podría inventar datos o hacer algo que el usuario no pidió. Decisiones que gobiernan este módulo: **D3, D6, D7, D8, D9, D10, D11, D15, D17** (`docs/decisiones.md`). Leé las que toque tu cambio **antes** de escribir código. La estructura general del módulo sigue la skill `backend`.

## 1. Invariantes (romper uno es bloqueante)
1. **El agente no crea órdenes.** No existe ni se agrega un tool de checkout, preview ni orden. La única escritura es `add_to_cart`, y solo si el usuario lo pidió.
2. **Sesión y carrito salen del contexto de la request**, nunca de un argumento del modelo. Ningún schema de tool tiene `sessionId`, `cartId` ni equivalentes.
3. **Datos solo de tools:** precio, stock y specs que ve el usuario vienen de un resultado de tool leído de la base en ese momento. El documento de embeddings no tiene precio, stock ni `active`.
4. **Inactivos invisibles** para todo tool (filtro en SQL). Un id inactivo se comporta como inexistente.
5. Solo se usan las abstracciones `IChatClient` / `IEmbeddingGenerator`; nada de `Google.GenAI` ni `OllamaSharp` fuera de los adaptadores de proveedor. **Sin invocación automática de funciones** del SDK (`UseFunctionInvocation`): el loop es propio.
6. Toda ejecución deja traza (`agent_runs`, `agent_steps`) con `stop_reason`, también cuando falla.

## 2. Agregar o modificar un tool
Tools actuales (D7): `search_products`, `get_product_details`, `compare_products`, `add_to_cart`. Un tool nuevo es un cambio de diseño: **se acuerda con el equipo y se documenta en D7** antes de implementarlo.

Cada tool es una clase en `Assistant/Tools/` con:
1. **Nombre** en `snake_case` y **descripción** en inglés, clara sobre cuándo usarlo y cuándo no (el modelo elige por la descripción).
2. **Schema de argumentos** tipado (record + JSON schema) con rangos y enums explícitos (p. ej. `limit` ≤ 5, `quantity` 1–10, `productIds` entre 2 y 4).
3. **Validación en el backend**, independiente del schema. Las categorías y los nombres de specs se validan contra la base. Un argumento inválido devuelve al modelo un error **recuperable** y descriptivo (`"category 'auriculares' not found; valid: Headphones, ..."`), no una excepción.
4. **Ejecución** delegando en los servicios de los otros módulos (`SearchService`, `CartService`, ...). El tool no duplica SQL ni reglas de negocio.
5. **Resultado compacto** en JSON: solo lo que el modelo necesita (ids, nombre, precio, stock, specs pedidas). Specs vacías como `null` → el modelo las presenta como "sin dato". Si no hay resultados, decirlo y sugerir qué filtro relajar.
6. **Clasificación** lectura / escritura. Las escrituras quedan registradas en el step y son reversibles desde la UI.

Tests obligatorios (skill `testing`): validación de cada argumento (válido, límite, fuera de rango), que el tool use la sesión del contexto, e inactivos o sin stock según corresponda.

## 3. Skills del producto y prompt
- Viven en `backend/MercaNova.Api/Assistant/Skills/*.md` (`recommend`, `compare`, `out-of-stock`, `clarify`) y se incluyen todas en el prompt de sistema (D9). Mantené el total por debajo de ~2.000 tokens.
- Están escritas para el modelo: instrucciones concretas, en imperativo, con criterio de cuándo aplica cada una y un ejemplo corto. Responden al usuario **en español**; las consultas a `search_products` se escriben **en inglés** (D4).
- Reglas que el prompt siempre mantiene: afirmar solo lo que vino de un tool, no deducir lo que el dataset no tiene (p. ej. comodidad, "in-ear"), auriculares por specs y no por `subcategory`, preguntar una sola vez y con opciones (D10), y rechazar con amabilidad lo que está fuera de alcance.
- Cambiar una skill o el prompt **cambia el comportamiento del modelo**: corré los evals de los casos afectados (§6) y mencioná el resultado.

## 4. Loop del agente (D6)
Parámetros, que deben ser configurables y tener test:
- máximo **6 llamadas al modelo** por turno → `max_steps`;
- el mismo tool con los mismos argumentos dos veces seguidas → `repeated_tool_call`;
- timeout del turno de **45 s** → `timeout`;
- error no recuperable → `unrecoverable_error`;
- respuesta final válida → `final_answer`.

**Reintentos:** 2, con backoff exponencial, solo ante 429, 5xx o timeout. Después se pasa al **modelo de fallback**. Si también falla, la respuesta es "el asistente no está disponible, probá el buscador del catálogo" y el run queda `degraded` o `failed`. El resto de la app no se ve afectado.

Propagá el `CancellationToken` de la request combinado con el del timeout del turno.

## 5. Salida, guardrails y memoria
- **Structured output (D8):** `{ message, productIds[], clarificationQuestion?, comparison? }`. Si el proveedor no admite tools y structured output en la misma llamada, se usa un tool `respond(...)` con ese schema.
- **Guardrail de salida determinístico:** todo `productId` debe haber aparecido en un resultado de tool de este run, y todo monto USD del `message` debe coincidir con un precio devuelto por un tool. Si falla, se pide una corrección (una vez); si vuelve a fallar, se quita el dato y se registra un step `guardrail`.
- **Guardrails de entrada (D17):** mensaje ≤ 1.000 caracteres, rate limit por sesión (`RATE_LIMITED`), el texto del usuario solo en el rol `user`, nunca interpolado en el prompt de sistema.
- **Memoria (D11):** prompt de sistema + resumen del carrito + últimos 12 mensajes + ids y nombres de productos ya mostrados. **No** se reinyectan los resultados completos de tools de turnos anteriores.

## 6. Trazas y observabilidad (D15)
- `agent_runs`: run, conversación, proveedor y modelo usados, estado (`completed` / `degraded` / `failed`), `stop_reason`, latencia total y tokens.
- `agent_steps`: `kind` (`llm`, `tool`, `guardrail`, `retry`, `fallback`), tool y argumentos, resultado **resumido**, latencia, tokens y error.
- Nada de API keys en trazas ni logs. Los datos del checkout no pasan por el agente.
- La forma de `/api/agent-runs/{runId}` está en el contrato: si agregás campos a la traza, actualizá `openapi.yaml`.

## 7. Tests vs. evals
| Qué | Dónde |
|---|---|
| Validación de argumentos, permisos, sesión desde el contexto | Unit |
| Loop: stop reasons, retries, fallback, guardrail con reintento | Unit con `FakeChatClient` guionado |
| Tools contra la base real (filtros, pgvector, inactivos) | Integración |
| ¿Elige bien los tools y filtros? ¿Pregunta cuando corresponde? ¿Inventa? | **Eval** (`MercaNova.Evals`, `evals/golden-dataset.json`) |

Los evals consumen cuota y necesitan API key: **no los corras sin avisar**. Cuando un cambio de prompt, skill o descripción de tool los requiera, proponé qué casos correr y pedí el OK. Cada caso nuevo del golden dataset indica qué skill del producto ejercita.

## 8. Al terminar
Informá qué tools, skills o parámetros del loop cambiaron, qué decisión (D-n) los respalda o si hay que actualizarla, qué tests se agregaron y si quedan evals por correr. Después pasá la skill `code-review`.
