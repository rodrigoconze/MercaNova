---
name: frontend
description: Cómo agregar o modificar pantallas, componentes y servicios en el frontend Angular 22 de MercaNova (standalone, signals, Tailwind CSS v4), incluidos el manejo de errores de la API, la sesión, el chat y la voz. Usar al implementar o cambiar cualquier cosa en frontend/.
---

# Skill: frontend (MercaNova)

Complementa `AGENTS.md` con el procedimiento. Para tests usá la skill `testing` (Vitest + `HttpTestingController`); para revisar, `code-review`.

**Principio:** el frontend muestra y orquesta, el backend decide. No se recalculan reglas de negocio (stock disponible, asignación de depósitos, totales de la orden, vigencia del preview): se muestran tal cual las devuelve la API, y el backend valida siempre.

## 1. Orden de trabajo
1. Leé el endpoint en `docs/openapi.yaml`. Si la pantalla necesita algo que la API no da, se cambia primero el contrato y el backend (skill `backend`). No se compensa en el cliente.
2. **Modelos:** interfaces TS a mano (§3).
3. **Servicio** del recurso (§4).
4. **Componente o página** (§5) y su ruta en `app.routes.ts`.
5. **Estados:** carga, vacío, error y éxito (§6).
6. **Tests** de servicio y componente (skill `testing`).
7. Probalo en el navegador: `cd frontend && npm start` (:4200, proxy `/api` → :5000).

## 2. Estructura
```
src/app/
  core/              // transversal: sesión, interceptores, mapeo de errores, modelos compartidos
    api/             // un archivo de modelos y uno de servicio por recurso
      cart.models.ts
      cart.service.ts
  catalog/  cart/  checkout/  orders/  assistant/   // una carpeta por feature
    product-list.ts  product-card.ts  ...
  shared/            // componentes de UI reutilizables sin lógica de dominio (botón, badge, spinner)
```
- Archivos sin sufijo `.component` (convención de Angular 20+): `product-card.ts` exporta `ProductCard`.
- Rutas por feature con `loadComponent` (lazy).

## 3. Tipos de la API (a mano, alineados con el contrato)
- Un `<recurso>.models.ts` por recurso, con `interface` cuyos nombres son los del schema de `openapi.yaml` y un comentario con el nombre del schema, como en `core/health.service.ts`.
- Enums del contrato como uniones de literales (`'SHIPPING' | 'PICKUP'`), no `enum` de TS.
- Campos opcionales o `nullable` del contrato → `?` o `| null`, exactamente como el contrato.
- Montos: `number` en TS, solo para mostrar. Se formatean con el pipe `currency` (`'USD'`). Nunca se suman ni se recalculan totales para enviarlos al backend.
- **Si cambia un schema en `openapi.yaml`, se actualiza el modelo en el mismo cambio.** `code-review` lo verifica.

## 4. Servicios y estado
- `@Injectable({ providedIn: 'root' })` con `inject(HttpClient)` y URLs relativas `/api/...`.
- **Lectura reactiva:** `httpResource()` cuando el dato depende de signals (filtros del catálogo, detalle por id).
- **Mutaciones** (agregar al carrito, preview, orden, mensajes del chat): métodos que devuelven `Observable` con `HttpClient`.
- Estado compartido (carrito, sesión) en un servicio "store" con `signal` / `computed` privados y solo lectura hacia afuera (`asReadonly()`). Después de una mutación se usa la respuesta del backend como nuevo estado; no se actualiza de forma optimista lo que depende de stock.
- Sin NgRx ni librerías de estado.
- **Sesión (D12):** un `SessionService` genera el UUID con `crypto.randomUUID()`, lo guarda en `localStorage` y un interceptor funcional agrega `X-Session-Id` a toda request a `/api` salvo `/api/health`.
- **Idempotencia:** `POST /api/orders` lleva `Idempotency-Key` (UUID generado una vez por intento de confirmación; en un reintento se reutiliza el mismo).

## 5. Componentes
- Standalone (default), `changeDetection: OnPush`, `input()` / `output()` / `model()`, y `inject()` en lugar de constructor.
- Control flow nativo (`@if`, `@for` con `track`, `@switch`, `@defer` donde convenga). Nada de `*ngIf` ni `*ngFor`.
- Formularios del checkout con Reactive Forms tipados. La validación del cliente es para la UX; los errores de campo del backend (`errors` del `ProblemDetails`) se muestran junto al campo correspondiente.
- **Tarjetas de producto del asistente (D8):** se arman pidiendo los productos a la API con los `productIds` de la respuesta. El precio y el stock **nunca** se toman del texto del modelo.
- Specs sin valor se muestran como "sin dato". El tipo y la conectividad de auriculares salen de las specs que da la API.
- Textos de UI en español. Datos del catálogo tal como vienen (en inglés).

## 6. Errores, carga y estados vacíos
- **Un solo lugar** traduce errores: `core/errors` mapea el `code` del `ProblemDetails` a un mensaje en español (p. ej. `PRICE_CHANGED` → "El precio cambió desde que revisaste la compra. Revisá el nuevo total y confirmá de nuevo."). Si el `code` es desconocido, se muestra el `detail` del backend y, si tampoco hay, un mensaje genérico con el `traceId`.
- Casos que requieren una acción concreta en la UI, no solo un mensaje:
  - `PRICE_CHANGED`, `CART_CHANGED`, `PREVIEW_EXPIRED`, `PREVIEW_USED` → pedir un preview nuevo y volver a mostrar el resumen;
  - `INSUFFICIENT_STOCK_AT_WAREHOUSE` → mostrar las sucursales con stock que devuelve el preview;
  - `RATE_LIMITED` → deshabilitar el envío un momento;
  - `TRANSCRIPTION_UNAVAILABLE` o LLM no configurado (`/api/health` en `degraded`) → ocultar o deshabilitar la voz o el chat y sugerir el buscador del catálogo.
- Cada vista con datos remotos contempla **carga, vacío y error**. Botones de mutación deshabilitados mientras la request está en curso (evita doble submit).

## 7. Asistente y voz
- El chat muestra `message`, la pregunta de aclaración si viene, la tabla de comparación y las tarjetas (§5). Un panel desplegable muestra la traza del run (`/api/agent-runs/{runId}`).
- Mensaje de hasta 1.000 caracteres, con contador.
- **Voz (D14):** se graba WAV mono a 16 kHz (hasta ~60 s / 2 MB) y se envía a `/api/voice/transcriptions`. **La transcripción se coloca en el input y no se envía sola**: el usuario la revisa. Manejá el permiso de micrófono denegado y los navegadores sin soporte con un mensaje claro, con el texto como alternativa.

## 8. Estilos: Tailwind CSS v4
- Ya está instalado (D19): `tailwindcss` y `@tailwindcss/postcss` en `package.json`, `.postcssrc.json` en `frontend/` y `@import "tailwindcss";` en `src/styles.css`. No hay `tailwind.config.js`: en v4 la configuración se hace en CSS.
- **Utilidades en el template.** El CSS por componente queda para casos puntuales; el budget `anyComponentStyle` es de 4 kB.
- Tokens del proyecto (colores de marca, estados de stock) en `src/styles.css` con `@theme { --color-brand-600: …; }`. Se usan como `bg-brand-600`; no se repiten valores hex en los templates.
- Evitá `@apply`. Si hace falta en un stylesheet de componente, agregá `@reference "../../styles.css";` (ruta relativa al estilo global).
- Para patrones repetidos (botón, badge de stock) se crea un componente en `shared/`, no una clase con `@apply`.
- **Accesibilidad:** HTML semántico (`button`, `label` asociado a cada input, `nav`, `main`), foco visible (`focus-visible:`), contraste suficiente y `aria-live="polite"` en el área de respuestas del chat y en los mensajes de error.

## 9. Verificación
```bash
cd frontend && npx ng build                 # compila con budgets de producción
cd frontend && npx ng test --watch=false
cd frontend && npm start                    # con la API corriendo en :5000
```
Probá en el navegador el flujo tocado, incluido al menos un caso de error (p. ej. sin stock o el backend apagado).

## 10. Al terminar
Informá qué pantallas, componentes y servicios cambiaron, qué modelos se alinearon con el contrato y cómo verificarlo en el navegador. Después pasá la skill `code-review`.
