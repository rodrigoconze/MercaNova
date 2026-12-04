---
name: code-review
description: Revisión de cambios en MercaNova antes de proponer un commit. Incluye la revisión de secretos (repo público), las reglas de negocio y de IA del proyecto, los tests y la documentación. Usar al terminar una tarea, antes de pedir aprobación para commitear, o cuando se pida revisar un diff.
---

# Skill: code-review (MercaNova)

El repo es **público**. Esta revisión se hace sobre el diff completo (incluidos los archivos sin trackear) antes de pedir aprobación para un commit.

## 1. Obtener el diff
```bash
git status --short
git diff            # cambios sin stage
git diff --cached   # cambios en stage
git ls-files --others --exclude-standard   # archivos nuevos sin trackear: leelos también
```

## 2. Secretos (bloqueante)
1. Ningún archivo `.env` real (solo `.env.example`) debe estar trackeado ni por trackearse:
   ```bash
   git ls-files | grep -E '(^|/)\.env($|\.)' | grep -v '\.env\.example$'
   ```
2. Buscá claves en lo que se va a commitear:
   ```bash
   git diff --cached -U0 | grep -nEi 'AIza[0-9A-Za-z_-]{20,}|api[_-]?key\s*[:=]\s*["'\'']?[A-Za-z0-9_-]{16,}|password\s*[:=]\s*["'\''][^"'\'']{4,}|BEGIN (RSA|OPENSSH|EC) PRIVATE KEY'
   ```
   `AIza…` es el formato de las API keys de Google.
3. `.env.example` solo tiene valores de ejemplo o vacíos. `appsettings*.json` no tiene keys ni contraseñas reales.
4. Si encontrás un secreto: **detenete y avisá**. No lo borres solo del último commit: si ya se pusheó, hay que rotar la key.

## 3. Reglas del proyecto (ver `AGENTS.md`)
Verificá cada punto que aplique al diff y marcá ✅ / ❌ / N/A:
- [ ] Precio y stock se leen de la base en el momento; no se toman del índice ni del texto del modelo; el documento de embeddings no incluye precio, stock ni `active`.
- [ ] La orden y el descuento de stock van en una sola transacción, con lock de `inventory` en orden determinístico; no hay caminos que creen una orden sin `previewId` vigente + `confirm: true`.
- [ ] El agente no gana capacidades nuevas de escritura (no hay tool de órdenes); las tools validan argumentos y toman la sesión del contexto, no del modelo.
- [ ] Inactivos filtrados en SQL en todo lugar nuevo que liste, busque, recomiende o venda.
- [ ] Specs sin valor = "sin dato"; auriculares usan specs y no `subcategory`.
- [ ] Errores con `ProblemDetails` + `code` del contrato; el front muestra un mensaje claro.
- [ ] Dinero en `decimal` / `numeric(10,2)`.
- [ ] El loop del agente mantiene `MaxSteps`, timeout, retries/fallback y registra traza y `stop_reason`.

## 4. Corrección y calidad
- ¿El cambio hace lo que pide la tarea, y nada más? Señalá código o dependencias que no se justifican.
- Casos borde: nulls, listas vacías, cantidades 0 o negativas, ids inexistentes, concurrencia, cancelación.
- Async correcto (sin `.Result`/`.Wait()`), `CancellationToken` propagado, recursos liberados.
- Consultas: sin SQL concatenado con input del usuario; sin N+1 evidentes.
- Nombres y estructura coherentes con el módulo donde viven; sin código muerto ni comentarios obsoletos.
- Logs (skill `backend` §6): los eventos de negocio nuevos quedan registrados con el nivel correcto y plantillas estructuradas (sin `$"..."`); ningún log incluye datos personales del checkout, API keys ni prompts completos; no hay excepciones logueadas dos veces ni logs por ítem dentro de loops.

## 5. Tests y verificación
- ¿Hay tests para el comportamiento nuevo o corregido? (ver skill `testing`)
- Corré la suite afectada (`dotnet test --solution backend/MercaNova.slnx`, `npx ng test --watch=false`) y reportá la salida real. **No declares "pasa" sin haberlo corrido.**
- Si cambió algo visible, ¿se probó levantando la app (`docker compose up`)?

## 6. Documentación
- ¿Cambió un endpoint? → `docs/openapi.yaml`, y los modelos TS del frontend (`*.models.ts`) siguen coincidiendo con el schema.
- ¿Cambió una decisión o apareció una nueva? → `docs/decisiones.md` (problema, alternativas, decisión, justificación, trade-offs).
- ¿Variable de entorno nueva? → `.env.example` + README.
- ¿Se usó IA en un contexto que no figura en `docs/uso-ia.md`? → actualizarlo.

## 7. Formato del informe
```
## Revisión: <alcance>
Secretos: OK | BLOQUEANTE (detalle)
Hallazgos:
1. [bloqueante|importante|menor] archivo:línea — problema — sugerencia
Tests: <comando> → <resultado real>
Docs: actualizadas | faltan: …
Veredicto: listo para pedir aprobación de commit | requiere cambios
```
No hagas el commit: el veredicto solo habilita **pedir** la aprobación al equipo.
