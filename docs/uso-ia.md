# Uso de Inteligencia Artificial Generativa

Declaración de uso de IA, según la sección "Uso de material de apoyo y/o consulta" de la letra: herramientas utilizadas y contexto de uso. Todo el contenido producido con IA fue revisado y verificado por el equipo, que es responsable del resultado.

## Herramientas

| Herramienta | Modelo | Uso |
|---|---|---|
| Claude Code (CLI) | Claude Opus 5.5 | Coding agent durante todo el desarrollo. |
| Codex | Según la sesión | Adaptación de las skills de desarrollo e implementación y pruebas de la búsqueda semántica, el agente, el chat web y la entrada por voz. |

Gemini (y opcionalmente Ollama) forma parte del producto: es el modelo del asistente, de los embeddings y de la transcripción. No es una herramienta de desarrollo.

## Contexto de uso

- **Análisis:** lectura de la letra y del material del curso; perfilado del dataset para encontrar inconsistencias (productos inactivos, sin stock, nombres repetidos, specs vacías, subcategorías de auriculares que contradicen las specs).
- **Diseño:** generación de ideas y redacción inicial de la arquitectura, las decisiones de diseño, el modelo de datos y el contrato de la API. El equipo resolvió las cuestiones de negocio y aprobó el diseño antes de empezar a implementar.
- **Código y tests:** implementación del backend, el frontend, la configuración de Docker y los tests, de forma incremental.
- **Verificación en el navegador:** el agente recorre los flujos de la interfaz (catálogo, carrito, checkout y órdenes, incluidos casos de error como un cambio de precio antes de confirmar) en un Chrome headless controlado con Puppeteer y revisa las capturas. El script es de uso local y no forma parte del repositorio.
- **Verificación de versiones:** búsqueda en la documentación oficial de las versiones de .NET, Angular, PostgreSQL, pgvector, los paquetes y los modelos de Gemini.
- **Documentación:** redacción inicial del README, `AGENTS.md`, las skills y este documento.

## Cómo se controló y revisó

- **Reglas del proyecto:** `AGENTS.md` fija el stack, las reglas de negocio no negociables y la definición de terminado. El agente las carga en cada sesión.
- **Skills del coding agent:** `backend`, `frontend` y `assistant` fijan cómo construir cada parte (contrato primero, módulos, errores, invariantes del agente); `testing` (qué y cómo probar) y `code-review` (revisión de secretos, reglas de negocio, tests y documentación) se aplican antes de proponer cada commit.
- **Trabajo incremental con aprobación:** al cerrar cada tarea, el agente informa qué cambió, cómo verificarlo y qué decidió. El equipo revisa el diff y aprueba antes de seguir.
- **Sin commits automáticos:** el agente no hace commits ni push sin aprobación explícita.
- **Verificación:** el equipo corre los tests y prueba la aplicación levantada con Docker. Las versiones y los nombres de modelos se contrastaron con la documentación oficial, no con la memoria del modelo.
