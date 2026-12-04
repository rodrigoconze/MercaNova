# Decisiones de diseño — MercaNova

Decisiones técnicas y de alcance que dan forma a la solución. Cada decisión técnica sigue la estructura de la letra (§12): **problema, alternativas, decisión, justificación y trade-offs**. El código tiene que ser coherente con este documento; si una decisión cambia, se actualiza acá en el mismo cambio que la implementa.

## Alcance y reglas de negocio

| Tema | Decisión | Ver |
|---|---|---|
| Productos inactivos | Se importan pero no se muestran, no se buscan, no se recomiendan y no se venden. Se interpreta el catálogo como "catálogo vendible". | D7 |
| Disponibilidad | Se muestra el stock total entre depósitos. El envío asigna depósitos automáticamente; en el retiro el usuario elige la sucursal y todo sale de ella. Envío y retiro no tienen costo. | D13 |
| Auriculares | El tipo y la conectividad se toman de las specs (`Form Factor`, `Wireless`), no de `subcategory`, que contradice a las specs en 22 de los 30 auriculares. En las tarjetas, el tipo de auricular se muestra desde `Form Factor`. No se deducen datos que el dataset no tiene (por ejemplo, "in-ear" o la comodidad). | D4, D5 |
| Specs vacías | Se muestran como "sin dato", nunca como "No". | D5, D8 |
| Checkout | Nombre, email, teléfono, envío o retiro y dirección. Pago simulado, sin campos de tarjeta. | D13, D17 |
| Voz | La transcripción queda en el input para que el usuario la revise antes de enviarla. | D14 |
| Idioma | Interfaz en español; los datos del catálogo quedan en inglés, como vienen en el dataset. | D4 |
| Modelos | Proveedor (Gemini u Ollama) y modelos configurables por variables de entorno. | D3 |

## Decisiones técnicas

### D1. Arquitectura general
- **Problema:** hacen falta frontend, backend, persistencia e IA reproducibles con Docker, con un equipo de dos personas.
- **Alternativas:** (a) microservicios (catálogo, agente, órdenes); (b) monolito modular + SPA; (c) un solo proyecto full-stack (Blazor).
- **Decisión:** (b). Backend ASP.NET Core (.NET 10) organizado en módulos (Catalog, Search, Cart, Checkout, Assistant, Voice, Importer, Observability) y SPA en Angular.
- **Justificación:** un único proceso de backend permite transacciones locales (orden + stock) y concentra las reglas de negocio en un solo lugar. Los módulos mantienen separadas las responsabilidades.
- **Trade-offs:** escala como una unidad, y el agente comparte recursos con el checkout. Como todo es asíncrono, una respuesta lenta del LLM no bloquea al resto. Es aceptable para un prototipo.

### D2. Persistencia y vector store
- **Problema:** guardar catálogo, stock con compras concurrentes, carritos, órdenes, conversaciones y vectores.
- **Alternativas:** (a) PostgreSQL + pgvector; (b) SQLite + vectores en memoria; (c) PostgreSQL + una base vectorial aparte (Qdrant o Chroma).
- **Decisión:** (a).
- **Justificación:** una sola base, y la búsqueda combina filtros (`WHERE` por precio, stock y specs) con el ranking por similitud (`ORDER BY embedding <=> :q`) en una misma consulta. PostgreSQL ofrece bloqueo por fila (`FOR UPDATE`) para las compras concurrentes, algo que SQLite resuelve peor.
- **Trade-offs:** un contenedor más pesado que SQLite. Con 360 productos no se crea índice aproximado (HNSW): la búsqueda es exacta, con recall perfecto y latencia despreciable. Con un catálogo grande haría falta el índice.

### D3. Integración con el LLM
- **Problema:** proveedor, modelos y key tienen que ser configurables, y los tests no pueden depender de la red.
- **Alternativas:** (a) llamar a la API REST de Gemini a mano; (b) usar el SDK `Google.GenAI` directamente en todo el código; (c) usar los SDKs detrás de las abstracciones `IChatClient` / `IEmbeddingGenerator` de Microsoft.Extensions.AI.
- **Decisión:** (c), con dos proveedores intercambiables por configuración (`LLM_PROVIDER`) y el mismo código de agente, búsqueda y tools:
  - `gemini` (por defecto), con `Google.GenAI`: chat `gemini-4-hydrogen`, fallback `gemini-3.5-flash-lite`, embeddings `gemini-embedding-2`.
  - `ollama`, con `OllamaSharp`: un modelo local de chat con soporte de tools y uno de embeddings. Se levanta con un perfil opcional de Docker Compose.
- **Justificación:** el agente solo depende de las abstracciones, y cada proveedor es un adaptador chico registrado por inyección de dependencias. Esto también permite usar un cliente falso y determinístico en los tests del agente.
- El chat permite elegir el proveedor en cada turno sin reiniciar la conversación. El proveedor elegido se usa para el chat y la búsqueda semántica, y los reintentos quedan dentro de ese proveedor. `LLM_PROVIDER` sigue definiendo la opción inicial del chat y el proveedor del catálogo y de la indexación al arrancar.
- **Embeddings por proveedor:** los modelos de embeddings pueden tener dimensiones y espacios vectoriales distintos. La tabla `product_embeddings` usa la clave (`product_id`, `model`). Las claves de Ollama llevan el prefijo `ollama:` para separar ambos proveedores aun si el modelo tiene el mismo nombre. La búsqueda filtra por esa clave y por las dimensiones configuradas. Cambiar de proveedor requiere generar los embeddings de los productos activos para ese modelo si todavía no existen.
- **Trade-offs:** una capa de abstracción más y dos configuraciones para probar. Ollama no transcribe audio, así que la voz depende de Gemini (D14). Los modelos locales chicos usan peor los tools y son más lentos sin GPU; la comparación entre proveedores se mide con los evals (D16).

### D4. Estrategia de búsqueda (RAG)
- **Problema:** las consultas llegan en español y en lenguaje natural, los textos del catálogo están en inglés y hay restricciones duras (precio, stock).
- **Alternativas:** (a) solo filtros; (b) solo búsqueda semántica; (c) filtros SQL + ranking semántico; (d) poner todo el catálogo en el contexto del modelo.
- **Decisión:** (c). El modelo extrae los filtros como argumentos tipados de la tool `search_products` y escribe la consulta en inglés. El backend aplica primero los filtros (producto activo, categoría, precio actual, stock, specs) y después ordena por similitud coseno.
- Las búsquedas con filtros explícitos pueden omitir el texto y ordenar por precio. Si se incluye texto en una búsqueda ordenada por precio, PostgreSQL exige la coincidencia textual antes de ordenar. En Ollama, una solicitud autocontenida de la notebook más barata con USB-C se resuelve directamente con la ficha `USB-C Charging`, stock y precio de PostgreSQL. Ante requisitos adicionales se conserva el flujo general del agente.
- Para listados de notebooks con tamaño explícito, Ollama extrae los filtros de marca, exclusión, presupuesto y orden en una llamada con esquema JSON. Los rangos y exclusiones expresados en una consulta autocontenida y reconocida por el backend se respetan incluso si el modelo clasifica mal el pedido. PostgreSQL aplica los filtros y se devuelven las tarjetas con precio y stock actuales. Una consulta que requiere otras acciones sigue por el loop general.
- **Justificación:** el presupuesto y el stock no pueden depender de un "parecido semántico": recomendar algo sin stock o fuera de presupuesto es justamente el error a evitar. Escribir la consulta en inglés resuelve la diferencia de idioma.
- **Por qué no (d):** costo, latencia y ruido en cada turno, y el precio quedaría congelado dentro del prompt.
- **Trade-offs:** si el modelo elige mal un filtro, puede dejar afuera resultados. Si no hay resultados, la tool lo informa y sugiere relajar los filtros. Los evals miden la precisión de los filtros. Sin LLM, el buscador del catálogo usa la búsqueda de texto completo de PostgreSQL (configuración `english`, sobre nombre y descripciones) con los mismos filtros, y además acepta un fragmento del nombre o la marca, para que funcionen modelos parciales. Esa búsqueda no entiende español ni sinónimos (por ejemplo, "noise cancelling" no encuentra productos descritos como "ANC"): es justamente lo que resuelve la búsqueda semántica.

### D5. Documento por producto (chunking)
- **Problema:** qué se indexa y con qué granularidad.
- **Alternativas:** (a) un documento por producto; (b) fragmentos por sección (descripción, specs, features); (c) un fragmento por spec.
- **Decisión:** (a). El documento incluye nombre, marca, categoría, descripciones, `recommended_for`, `not_recommended_for`, `key_features` y specs con el formato `Atributo: valor unidad`. Las specs vacías se omiten. **No incluye precio, stock ni estado activo.** En auriculares tampoco incluye la subcategoría.
- **Justificación:** cada producto ocupa unos cientos de tokens, muy por debajo del límite del modelo de embeddings, y la búsqueda tiene que devolver productos, no fragmentos. Dejar afuera los datos que cambian garantiza que precio y stock siempre se lean de la base.
- **Trade-offs:** el embedding de un documento con varios temas es menos preciso para una spec puntual; por eso las specs se filtran en SQL. Se guarda un hash del contenido para reindexar solo lo que cambió.

### D6. Agente vs. workflow
- **Problema:** una consulta puede requerir entre cero y varios pasos (aclarar, buscar, detallar, comparar, agregar al carrito), en un orden que depende del pedido.
- **Alternativas:** (a) workflow fijo (extraer → buscar → responder); (b) agente con loop y tools; (c) multi-agente (fuera de alcance).
- **Decisión:** (b), con un loop propio sobre `IChatClient`, sin la invocación automática de funciones del SDK.
- **Justificación:** el orden de los pasos no es fijo, que es el caso en el que conviene un agente. Un loop propio da control explícito sobre el máximo de pasos, la validación y los permisos de cada tool, la traza y las condiciones de parada.
- **Condiciones de parada:** respuesta final, máximo de 6 llamadas al modelo por turno, la misma tool con los mismos argumentos dos veces seguidas, error no recuperable o timeout del turno (45 s). El motivo queda registrado en `stop_reason`.
- La última llamada disponible se reserva para cerrar el turno con los resultados verificados o pedir una aclaración. Si se rechaza la salida y no se puede corregir, el turno queda degradado con `invalid_output`.
- **Reintentos y fallback:** 2 reintentos con backoff exponencial ante errores 429, 5xx o timeout; después se usa el modelo de fallback. Si también falla, el asistente responde que no está disponible y sugiere el buscador del catálogo; el resto de la aplicación sigue funcionando.
- **Trade-offs:** más código propio que el loop automático del SDK, a cambio de control y trazabilidad.

### D7. Tools y mínimo privilegio
| Tool | Tipo | Qué hace | Controles del backend |
|---|---|---|---|
| `search_products` | lectura | filtros SQL + ranking semántico; devuelve precio y stock leídos de la base en el momento | categorías y specs validadas contra la base; solo productos activos; hasta 5 resultados |
| `get_product_details` | lectura | specs ("sin dato" si faltan), precio y stock actuales, garantía, devoluciones, alternativas y accesorios | el producto tiene que existir y estar activo |
| `compare_products` | lectura | tabla de atributos tomada de la base, con los faltantes marcados | entre 2 y 4 productos |
| `add_to_cart` | escritura acotada | agrega un producto al carrito de la sesión | solo si el usuario lo pidió; producto activo, cantidad entre 1 y 10 y no mayor al stock disponible; reversible desde la interfaz |

- **No existe una tool para crear órdenes.** La compra solo se registra desde el checkout, con confirmación explícita del usuario (D13).
- El agente nunca recibe ids de sesión ni de carrito como argumentos: el backend los toma de la request, así que el modelo no puede operar sobre el carrito de otro usuario.

### D8. Structured Outputs y guardrails de salida
- **Problema:** el modelo no debe presentar como hechos datos que no vienen del sistema (RF-18).
- **Decisión:**
  - La respuesta final tiene un esquema JSON: `{ message, productIds[], clarificationQuestion?, comparison? }`.
  - El backend vuelve a leer los datos de los productos con IDs verificados y devuelve las tarjetas en `AssistantReply.products`. El frontend muestra esos datos de la API.
  - **Guardrail de salida determinístico:** todo `productId` tiene que haber aparecido en un resultado de tool, y todo monto en USD del mensaje tiene que coincidir con un precio devuelto por una tool. Si falla, se le pide una corrección al modelo; si vuelve a fallar, se quita el dato y se registra en la traza.
  - El prompt indica afirmar solo datos que aparezcan en resultados de tools.
  - Los dos proveedores comparten el esquema y las validaciones de `respond(...)`. Al corregir o cerrar un turno sin más pasos de búsqueda, Ollama recibe ese esquema en el campo nativo `format`. El modelo puede pedir que se incluya la comparación, cuya tabla se obtiene de `compare_products`.
- **Alternativa descartada:** un segundo modelo que revise cada respuesta (LLM-as-judge). Se descarta en ejecución por costo y latencia; puede usarse en los evals.
- **Trade-off:** el guardrail no detecta afirmaciones cualitativas inventadas (por ejemplo, "es muy cómodo"). Eso se controla con el prompt y se mide con los evals.

### D9. Skills del producto
- **Problema:** procedimientos repetibles (recomendar, comparar, sin stock, aclarar) sin un prompt monolítico.
- **Decisión:** cuatro archivos versionados en `backend/MercaNova.Api/Assistant/Skills/` (`recommend`, `compare`, `out-of-stock`, `clarify`). Como suman menos de 2.000 tokens, se incluyen todos en el prompt de sistema.
- **Justificación:** cada procedimiento se puede leer, revisar y evaluar por separado, y cada caso de los evals indica qué skill ejercita. `out-of-stock` usa las relaciones del dataset para proponer alternativas reales.
- **Trade-off:** con muchas skills convendría cargarlas bajo demanda.

### D10. Aclaraciones
- **Problema:** consultas insuficientes o ambiguas (RF-05).
- **Decisión:** la skill `clarify` define cuándo preguntar: cuando falta la categoría o el uso, cuando hay una ambigüedad real o cuando falta un dato necesario para filtrar. Se pregunta una sola vez, con opciones concretas, y no se pregunta lo que ya se puede inferir.
- **Trade-off:** el criterio depende del modelo; los evals miden si pregunta cuando corresponde y solo entonces.

### D11. Estado y memoria
- **Problema:** continuidad dentro de una conversación ("el segundo", "agregá ese").
- **Decisión:** la conversación se guarda por sesión. En cada turno, el contexto incluye el prompt de sistema con las skills, un resumen del carrito, los últimos 12 mensajes y los ids y nombres de los productos ya mostrados (no los resultados completos de las tools). No hay memoria de largo plazo.
- **Justificación:** el estado de la conversación es necesario; la memoria entre conversaciones no aporta al caso. Recortar el historial controla costo y ruido.
- **Trade-off:** en conversaciones largas se pierde el detalle del principio.

### D12. Sesión sin autenticación
- **Decisión:** el frontend genera un identificador de sesión (`X-Session-Id`, guardado en `localStorage`) que agrupa carrito, conversaciones y órdenes.
- **Justificación:** la autenticación productiva está fuera de alcance (letra, §13).
- **Trade-off:** no es un mecanismo de seguridad: quien tenga el identificador ve esos datos. Por eso no se guardan datos sensibles.

### D13. Checkout, confirmación y concurrencia
- **Problema:** confirmación explícita antes de comprar (RF-12) y stock consistente ante compras simultáneas (RF-10, RF-15).
- **Alternativas de confirmación:** (a) solo un diálogo en el frontend; (b) un preview guardado en el servidor y una orden que lo referencia.
- **Decisión:** (b). El preview guarda el contenido del carrito, los precios y un vencimiento de 10 minutos, y se usa una sola vez. `POST /api/orders` exige `confirm: true` y un `previewId` vigente. La cabecera `Idempotency-Key` evita órdenes duplicadas si se reintenta.
- **Alternativas de concurrencia:** (a) bloqueo pesimista (`SELECT … FOR UPDATE`); (b) bloqueo optimista con reintento; (c) `UPDATE` condicional sin bloqueo explícito.
- **Decisión:** (a). La orden y el descuento de stock van en una única transacción, que bloquea las filas de inventario en orden (`product_id`, `warehouse_id`) para evitar deadlocks.
- **Justificación:** es la opción más fácil de explicar y de probar con compras en paralelo. Con este volumen no hay contención real.
- **Asignación de depósitos:**
  - Envío: un único depósito que cubra la cantidad (el de más stock); si ninguno alcanza, se reparte entre depósitos de mayor a menor disponibilidad.
  - Retiro: el usuario elige la sucursal y todo sale de ella. Si una línea no alcanza, el preview lo indica, lista las sucursales que sí tienen stock y no deja confirmar.
- **Carrito:** hasta 10 unidades por producto; agregar un producto que ya está suma a la cantidad existente. Cada cambio se valida contra el stock total del momento y bloquea la fila del carrito, así que dos requests de la misma sesión no se pisan. Si un producto pasa a inactivo, la línea queda marcada (`PRODUCT_INACTIVE`) y solo se puede quitar, para que no desaparezca sin aviso. El estado de disponibilidad que se muestra (`in_stock`, `low_stock`, `out_of_stock`) se calcula sobre el total con la misma regla que el inventario (D18).
- **Preview:** guarda las líneas con su precio, un hash del contenido del carrito y si se puede confirmar. Se genera aunque haya problemas de stock, para mostrarlos línea por línea, pero un preview con `canConfirm: false` nunca genera una orden, aunque el stock vuelva (`PREVIEW_NOT_CONFIRMABLE`).
- **Confirmación:** la transacción bloquea, en este orden, el preview, el carrito y las filas de inventario. Rechaza la orden si el preview venció o ya se usó, si el carrito cambió, si un producto pasó a inactivo, si cambió un precio o si el stock ya no alcanza; en todos esos casos no se descuenta nada. Un preview o una orden de otra sesión responden 404, como si no existieran.
- **Idempotencia:** la `Idempotency-Key` identifica un intento de compra. Repetirla en la misma sesión devuelve la orden ya creada (sin descontar stock otra vez), incluso si los reintentos llegan en paralelo. El frontend genera una key por intento de confirmación y la reutiliza solo si el intento quedó sin respuesta (error de red o 5xx), porque en ese caso no sabe si la orden se creó.
- **Precios:** el carrito muestra el precio actual y la orden guarda una copia del precio, el nombre y el SKU al momento de la compra.
- **Número de orden:** el número sale de una secuencia de PostgreSQL, que nunca repite valores aunque haya compras simultáneas y no requiere bloqueos. El backend lo formatea como `MN-000123`: rellena con ceros hasta 6 dígitos sin recortar los números más largos. Se descartó calcular "máximo + 1", porque dos compras simultáneas obtendrían el mismo número, y también una tabla contador, que evita huecos pero pone en fila todas las compras. La numeración puede tener huecos si una compra falla después de obtener su número.
- **Trade-offs:** el bloqueo serializa las compras de un mismo producto. Si el precio cambió entre el preview y la confirmación, la API responde 409 y el usuario tiene que volver a confirmar.

### D14. Voz
- **Problema:** consultas por voz (RF-08) sin un voice agent completo.
- **Alternativas:** (a) la Web Speech API del navegador; (b) el navegador graba y el backend transcribe con Gemini; (c) Whisper local en un contenedor.
- **Decisión:** (b). Angular graba en WAV mono a 16 kHz, el backend valida el tamaño (hasta 2 MB, unos 60 s) y el formato, y transcribe con `gemini-3.5-transcribe` (configurable). El texto vuelve al input para que el usuario lo revise.
- **Justificación:** (a) depende del navegador y envía el audio a un servicio que no controlamos; (c) suma una imagen pesada y lenta sin GPU. WAV evita depender de formatos que el navegador elige y que Gemini no documenta.
- **Trade-offs:** WAV pesa más que formatos comprimidos, lo que es irrelevante para 60 segundos. La voz necesita la key de Gemini incluso con Ollama; sin key, la interfaz lo avisa y se puede seguir por texto.
- El navegador convierte la grabación a WAV PCM de 16 bits antes de enviarla. La API valida el encabezado y la duración y llama a Gemini Interactions con audio en línea y `store: false`. Solo el texto enviado manualmente al chat se guarda en la conversación.

### D15. Observabilidad
- **Alternativas:** (a) OpenTelemetry con collector y Jaeger; (b) logs estructurados y trazas propias en tablas.
- **Decisión:** (b). Logs JSON con `ILogger` y tablas `agent_runs` / `agent_steps` (paso, tool, argumentos, resultado resumido, latencia, tokens, error y motivo de parada). Un panel en el chat muestra la traza de cada respuesta.
- El evento de cierre incluye proveedor, modelo, estado y motivo de parada. Las consultas que se resolvieron con el catálogo sin invocar el modelo registran `catalog` como origen de la respuesta.
- **Justificación:** da logs y trazas sin sumar dos contenedores, y deja evidencia consultable de cada ejecución del agente.
- **Trade-off:** no es un estándar. OpenTelemetry queda como mejora futura; Microsoft.Extensions.AI ya lo soporta.

### D16. Testing y evals
- **Unitarios (xUnit):** asignación de depósitos, reglas del carrito, preview y confirmación, guardrail de salida, validación de argumentos de tools y loop del agente con un cliente de chat falso (máximo de pasos, tool repetida, fallback).
- **Integración (xUnit + Testcontainers con PostgreSQL y pgvector):** importación, checkout completo, búsqueda con filtros y concurrencia (10 compras en paralelo de la última unidad: exactamente una tiene éxito y el stock queda en 0).
- **Frontend (Vitest):** componentes y servicios con HTTP simulado.
- **Evals (`MercaNova.Evals`):** un golden dataset de unos 30 casos (comunes, difíciles y límite) que mide éxito de la tarea, uso correcto de tools, grounding (los productos recomendados cumplen las restricciones y los montos coinciden con la base), latencia y tokens.
- **Trade-off:** los evals usan el modelo real, no son determinísticos y consumen cuota, así que no corren con los tests: se ejecutan a mano y se versiona el reporte.

### D17. Guardrails de entrada y seguridad
- **Entrada:** hasta 1.000 caracteres por mensaje y límite de requests por sesión. Los temas fuera de alcance se rechazan con amabilidad.
- **Prompt injection:** el texto del usuario va solo en el rol `user`, los argumentos de las tools se validan con esquema y rangos, y ninguna tool hace algo que el usuario no pueda hacer desde la interfaz.
- **Secretos:** la key de Gemini y la contraseña de la base se configuran por variables de entorno (`.env`, fuera del repositorio); en el repo solo está `.env.example`.
- **Errores:** respuestas `ProblemDetails` (RFC 9457) con un `code` estable, para que el frontend muestre mensajes claros.

### D18. Importación del dataset
- **Problema:** cargar el dataset provisto de forma reproducible y detectar inconsistencias.
- **Decisión:** al iniciar, el backend aplica las migraciones y, si la base está vacía, importa el Excel montado desde `data/` (con ClosedXML). Después genera en segundo plano los embeddings pendientes de productos activos si hay un proveedor de embeddings configurado. El catálogo usa búsqueda de texto hasta que se completa el índice.
- **Validaciones:** ids únicos, relaciones válidas, `available = on_hand − reserved` y specs vacías guardadas como nulas. Si una validación falla, la importación se detiene con un error claro.
- **Normalización:**
  - El dataset escribe `None` en `value_text` para 37 specs sin valor (`Water Resistance`, `Backlight`). Se guardan como nulas, es decir "sin dato".
  - Las listas separadas por `;` (`recommended_for`, `key_features`, `tags`) se guardan como arrays.
  - En las relaciones, (`product_id`, `related_product_id`, tipo) significa que el producto relacionado es la alternativa o el accesorio del producto. Con `accessory_for`, la lectura inversa daría pares sin sentido (un monitor como accesorio de una webcam), mientras que esta da, por ejemplo, el SSD, la webcam y el mouse como accesorios de una notebook. El detalle muestra hasta 4 de cada tipo, solo activos, y en las alternativas solo los que tienen stock.
  - Las fechas no indican zona horaria y se asumen en UTC.
- **Escritura:** se lee y valida todo antes de escribir, y la carga va en una única transacción. Si algo falla, no queda una importación a medias.
- **Estado de inventario:** al importar se respeta `inventory_status` tal como viene, aunque no es una función exacta del stock (hay filas "In stock" con 1 a 3 unidades). Después de una compra se recalcula con una regla propia: 0 unidades = "Out of stock", de 1 a 3 = "Low stock" y más de 3 = "In stock".
- **Inactivos:** la exclusión se implementa como filtro global de EF Core sobre `products`, que agrega `WHERE active` en SQL a toda consulta. Solo se ignora explícitamente en la importación y donde hay que detectar un producto que pasó a inactivo (por ejemplo, una línea del carrito). La base además exige con restricciones `CHECK` que `available = on_hand − reserved`, que las cantidades no sean negativas y que la cantidad por línea del carrito esté entre 1 y 10.
- **Trade-off:** el primer arranque tarda un poco más, a cambio de no requerir pasos manuales.

### D19. Estilos del frontend
- **Problema:** construir una interfaz consistente (catálogo, carrito, checkout, chat) en poco tiempo y entre dos personas, sin que cada pantalla defina sus propios colores y espaciados.
- **Alternativas:** (a) CSS propio con variables; (b) Angular Material; (c) Tailwind CSS.
- **Decisión:** (c), Tailwind CSS v4, instalado con el soporte oficial de Angular (`ng add tailwindcss`). Las clases utilitarias van en los templates y los tokens del proyecto (colores de marca, estados de stock) se definen una sola vez con `@theme` en `src/styles.css`. Los patrones repetidos (botón, badge de stock) son componentes compartidos.
- **Justificación:** las utilidades permiten iterar rápido sin escribir CSS por componente, y los tokens mantienen la consistencia visual. Tailwind trabaja solo en el build: el CSS final incluye únicamente las clases usadas y no agrega JavaScript en ejecución. Material resuelve componentes, pero impone un estilo genérico y pesa más; el CSS propio obliga a definir a mano todo el sistema de diseño.
- **Trade-offs:** templates con listas de clases largas y una dependencia de desarrollo más (Tailwind con PostCSS). Se mitiga extrayendo componentes en lugar de usar `@apply`. La accesibilidad (foco visible, contraste, `aria-live`) no viene resuelta como en Material y se cuida en cada componente.
