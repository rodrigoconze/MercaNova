# MercaNova — AI Shopping Assistant

Prototipo de e-commerce con asistente de compras con IA. Obligatorio de Sistemas de Soporte de Decisión (ORT, 2026).

## Requisitos
- Docker Engine con el plugin Compose (v2 o superior).
- Opcional, para desarrollar sin Docker: .NET SDK 10 y Node.js 24.15 o superior.

## Ejecutar con Docker (recomendado)
```bash
git clone <url-del-repo> mercanova && cd mercanova
cp .env.example .env        # completar GEMINI_API_KEY para habilitar la búsqueda semántica
docker compose up --build
```
- UI: http://localhost:8080
- API: http://localhost:5000/api/health

Con Gemini como proveedor, si falta `.env` o `GEMINI_API_KEY`, la aplicación arranca en **modo degradado** con catálogo, búsqueda por texto, carrito y compra. `/api/health` devuelve `"status": "degraded"`.

Con Gemini u Ollama configurado, el backend genera los embeddings de los productos activos en segundo plano al arrancar. Cada proveedor y modelo conserva su propio índice. Mientras se completa el índice, o si falla una consulta al proveedor, el catálogo usa la búsqueda por texto. `/api/health` muestra el avance en `productsIndexed` y `productsTotal`. Las búsquedas con `q` indican `semantic` o `fulltext` en el encabezado `X-Search-Mode`.

Para detener: `docker compose down`. Para borrar también los datos: `docker compose down -v`.

### Variables de entorno
Todas están documentadas en [`.env.example`](.env.example). Las principales:

| Variable | Default | Para qué |
|---|---|---|
| `GEMINI_API_KEY` | vacío | Key de Gemini ([AI Studio](https://aistudio.google.com/apikey)). |
| `LLM_PROVIDER` | `gemini` | Proveedor inicial del chat y proveedor del catálogo y la indexación al arrancar. |
| `OLLAMA_EMBEDDING_DIMENSIONS` | 768 | Dimensión que devuelve el modelo local de embeddings. |
| `GEMINI_CHAT_MODEL`, `GEMINI_FALLBACK_CHAT_MODEL`, `GEMINI_EMBEDDING_MODEL`, `GEMINI_TRANSCRIPTION_MODEL` | ver `.env.example` | Modelos configurables. |
| `FRONTEND_PORT`, `API_PORT`, `DB_PORT` | 8080, 5000, 5432 | Puertos del host. |

### Usar un modelo local (Ollama), opcional
La búsqueda semántica y el agente por API pueden funcionar con modelos locales. La voz depende de Gemini.

**Opción A: contenedor incluido**
```bash
# en .env: LLM_PROVIDER=ollama  y  OLLAMA_BASE_URL=http://ollama:11434
docker compose --profile ollama up -d ollama
docker compose exec ollama ollama pull llama3.1
docker compose exec ollama ollama pull nomic-embed-text
docker compose --profile ollama up --build -d
```

**Opción B: Ollama ya instalado en la máquina**
```bash
# en .env: LLM_PROVIDER=ollama  y  OLLAMA_BASE_URL=http://host.docker.internal:11434
ollama pull llama3.1
ollama pull nomic-embed-text
docker compose up --build
```
En Docker Desktop, `host.docker.internal` apunta a la máquina donde corre Ollama. En Linux con Docker Engine, usá una URL del host accesible desde el contenedor o el servicio Ollama de la opción A.
Los modelos locales chicos son más lentos sin GPU y suelen usar peor los tools que Gemini.

### Probar un turno del agente

En la web, abrí **Asistente** en la esquina inferior derecha. Podés enviar consultas de texto, abrir las fichas de los productos y desplegar **Ver traza** en cada respuesta.

Probá pedir el stock de un producto, comparar dos opciones o decir «Agregá el primero al carrito». Para comprar, elegí **Iniciar compra** en el resumen del carrito del chat. Completá los datos que se piden en cada paso, revisá el total y pulsá **Confirmar compra** dentro del mismo panel.

Preguntá «¿Qué puedo hacer?» para ver las acciones disponibles y ejemplos. **Nuevo chat** inicia una conversación sin los mensajes ni filtros anteriores y conserva el carrito de la sesión.

En **Modelo**, elegí **Gemini** o **Local (Ollama)** antes de enviar. El cambio se aplica al siguiente mensaje y conserva el historial de la conversación. El turno usa el modelo y el índice del proveedor elegido. Si ese índice no está listo, usa la búsqueda por texto.

Para dictar, abrí la app en `localhost` o por HTTPS, pulsá **Usar micrófono** y concedé el permiso. Al elegir **Detener y transcribir**, el audio se envía a Gemini y el texto vuelve al borrador. Revisalo y pulsá **Enviar** cuando esté listo. El modelo elegido en el chat procesa el mensaje. La voz requiere `GEMINI_API_KEY` y usa `GEMINI_TRANSCRIPTION_MODEL`.

También podés consultar la API directamente desde PowerShell:

```powershell
$headers = @{ 'X-Session-Id' = [guid]::NewGuid().ToString() }
$api = 'http://localhost:5000/api'
$conversation = Invoke-RestMethod -Method Post -Uri "$api/conversations" -Headers $headers
$body = @{ text = 'Busco auriculares inalámbricos hasta USD 200'; inputMode = 'text'; provider = 'ollama' } | ConvertTo-Json
$reply = Invoke-RestMethod -Method Post -Uri "$api/conversations/$($conversation.conversationId)/messages" -Headers $headers -ContentType 'application/json; charset=utf-8' -Body ([Text.Encoding]::UTF8.GetBytes($body))
$reply
Invoke-RestMethod -Uri "$api/agent-runs/$($reply.runId)" -Headers $headers
```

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
