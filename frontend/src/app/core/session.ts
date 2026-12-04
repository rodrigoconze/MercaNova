import { HttpInterceptorFn } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';

const STORAGE_KEY = 'mercanova.sessionId';
const UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/** UUID v4. crypto.randomUUID solo existe en contextos seguros (https o localhost). */
export function newUuid(): string {
  if (typeof crypto.randomUUID === 'function') {
    return crypto.randomUUID();
  }
  const bytes = crypto.getRandomValues(new Uint8Array(16));
  bytes[6] = (bytes[6] & 0x0f) | 0x40;
  bytes[8] = (bytes[8] & 0x3f) | 0x80;
  const hex = Array.from(bytes, (b) => b.toString(16).padStart(2, '0')).join('');
  return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`;
}

/**
 * Sesión anónima (D12): un UUID guardado en localStorage que agrupa carrito y órdenes.
 * No es un mecanismo de seguridad.
 */
@Injectable({ providedIn: 'root' })
export class SessionService {
  readonly id: string = SessionService.loadOrCreate();

  private static loadOrCreate(): string {
    try {
      const stored = localStorage.getItem(STORAGE_KEY);
      if (stored && UUID.test(stored)) {
        return stored;
      }
    } catch {
      // localStorage bloqueado (modo privado estricto): la sesión dura lo que la pestaña.
    }
    const id = newUuid();
    try {
      localStorage.setItem(STORAGE_KEY, id);
    } catch {
      // Ídem.
    }
    return id;
  }
}

/** Agrega X-Session-Id a toda request a /api salvo /api/health. */
export const sessionInterceptor: HttpInterceptorFn = (req, next) => {
  if (!req.url.startsWith('/api/') || req.url.startsWith('/api/health')) {
    return next(req);
  }
  return next(req.clone({ setHeaders: { 'X-Session-Id': inject(SessionService).id } }));
};
