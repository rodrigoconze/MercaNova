import { HttpErrorResponse } from '@angular/common/http';

/** Schema Problem del contrato (RFC 9457 + code estable). */
export interface Problem {
  type?: string;
  title?: string;
  status: number;
  detail?: string;
  code: string;
  errors?: Record<string, string[]>;
  traceId?: string;
}

/** Error de la API ya traducido para mostrar. */
export interface ApiError {
  status: number;
  code: string | null;
  /** Mensaje principal en español. */
  message: string;
  /** Detalle del backend, si agrega información al mensaje (p. ej. cuántas unidades quedan). */
  detail: string | null;
  /** Errores por campo, con la clave tal como la devuelve el backend (p. ej. `customer.email`). */
  fieldErrors: Record<string, string[]>;
  traceId: string | null;
}

/** Único lugar donde un `code` del contrato se traduce a un mensaje para el usuario. */
const MESSAGES: Record<string, string> = {
  VALIDATION_ERROR: 'Revisá los datos marcados.',
  PRODUCT_NOT_FOUND: 'El producto no existe o ya no está a la venta.',
  PRODUCT_INACTIVE: 'Un producto del carrito ya no está a la venta. Quitalo para continuar.',
  OUT_OF_STOCK: 'Este producto no tiene stock en este momento.',
  INSUFFICIENT_STOCK: 'No hay stock suficiente para esa cantidad.',
  INSUFFICIENT_STOCK_AT_WAREHOUSE:
    'La sucursal elegida no tiene stock suficiente. Elegí otra sucursal o cambiá a envío.',
  CART_EMPTY: 'Tu carrito está vacío.',
  CART_ITEM_NOT_FOUND: 'Ese producto ya no está en tu carrito.',
  CONFIRMATION_REQUIRED: 'Tenés que confirmar la compra explícitamente.',
  PREVIEW_NOT_FOUND: 'No encontramos el resumen de la compra. Generá uno nuevo.',
  PREVIEW_EXPIRED: 'El resumen venció. Revisá el resumen actualizado y confirmá de nuevo.',
  PREVIEW_USED: 'Ese resumen ya se usó para una compra. Revisá tus órdenes.',
  PREVIEW_NOT_CONFIRMABLE:
    'El resumen tiene productos con problemas de stock. Revisalos antes de confirmar.',
  CART_CHANGED: 'Tu carrito cambió. Revisá el resumen actualizado y confirmá de nuevo.',
  PRICE_CHANGED:
    'El precio cambió desde que revisaste la compra. Revisá el nuevo total y confirmá de nuevo.',
  ORDER_NOT_FOUND: 'No encontramos esa orden.',
  CONVERSATION_NOT_FOUND: 'La conversación anterior ya no está disponible. Podés empezar otra.',
  AGENT_RUN_NOT_FOUND: 'No encontramos la traza de esa respuesta.',
  RATE_LIMITED: 'Hiciste muchos pedidos seguidos. Esperá un momento y volvé a intentar.',
  AUDIO_TOO_LARGE: 'La grabación supera el límite de 60 segundos o 2 MB.',
  UNSUPPORTED_AUDIO_FORMAT: 'No se pudo leer el audio de la grabación. Probá grabar de nuevo.',
  EMPTY_TRANSCRIPTION: 'No se detectó voz. Probá grabar de nuevo o escribí tu consulta.',
  TRANSCRIPTION_UNAVAILABLE: 'La transcripción no está disponible. Podés escribir tu consulta.',
};

/** Convierte cualquier error de HttpClient en un {@link ApiError}. */
export function toApiError(error: unknown): ApiError {
  if (!(error instanceof HttpErrorResponse)) {
    return generic(0, null);
  }
  if (error.status === 0) {
    return {
      ...generic(0, null),
      message: 'No se pudo conectar con el servidor. Revisá tu conexión y volvé a intentar.',
    };
  }

  const problem = isProblem(error.error) ? error.error : null;
  const code = problem?.code ?? null;
  const mapped = code ? MESSAGES[code] : undefined;
  const backendDetail = problem?.detail?.trim() || null;
  const message =
    mapped ?? backendDetail ?? generic(error.status, problem?.traceId ?? null).message;

  return {
    status: error.status,
    code,
    message,
    detail: backendDetail && backendDetail !== message && mapped ? backendDetail : null,
    fieldErrors: problem?.errors ?? {},
    traceId: problem?.traceId ?? null,
  };
}

function generic(status: number, traceId: string | null): ApiError {
  return {
    status,
    code: null,
    message: traceId
      ? `Ocurrió un error inesperado. Si se repite, informá este código: ${traceId}.`
      : 'Ocurrió un error inesperado. Volvé a intentar en unos segundos.',
    detail: null,
    fieldErrors: {},
    traceId,
  };
}

function isProblem(body: unknown): body is Problem {
  return typeof body === 'object' && body !== null && 'status' in body;
}
