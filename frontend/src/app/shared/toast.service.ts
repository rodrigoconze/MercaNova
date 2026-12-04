import { Injectable, signal } from '@angular/core';
import { ApiError } from '../core/errors';

export type ToastKind = 'success' | 'error' | 'info';

export interface Toast {
  id: number;
  kind: ToastKind;
  title: string;
  message?: string | null;
  /** Enlace opcional, p. ej. "Ver carrito". */
  action?: { label: string; link: string };
  /** Milisegundos visible (sin contar el tiempo en pausa). */
  duration: number;
  paused: boolean;
}

type ToastOptions = Partial<Pick<Toast, 'message' | 'action' | 'duration'>>;

const DURATION: Record<ToastKind, number> = { success: 4000, info: 4000, error: 6500 };
const MAX_VISIBLE = 4;

/**
 * Avisos breves de las operaciones (agregar al carrito, quitar, comprar). Se cierran solos; el tiempo se
 * pausa mientras el mouse o el foco están sobre el aviso, para que se pueda leer o usar el enlace.
 */
@Injectable({ providedIn: 'root' })
export class ToastService {
  private readonly state = signal<Toast[]>([]);
  private readonly timers = new Map<
    number,
    { handle: ReturnType<typeof setTimeout>; endsAt: number; remaining: number }
  >();
  private nextId = 1;

  readonly toasts = this.state.asReadonly();

  success(title: string, options?: ToastOptions): number {
    return this.show('success', title, options);
  }

  info(title: string, options?: ToastOptions): number {
    return this.show('info', title, options);
  }

  /**
   * Error de la API ya traducido: el mensaje como título y el detalle del backend debajo. Si trae errores por
   * campo (p. ej. el tope de 10 unidades), se muestran esos: en un aviso no hay campos marcados que revisar.
   */
  error(error: ApiError | string, options?: ToastOptions): number {
    if (typeof error === 'string') {
      return this.show('error', error, options);
    }
    const fieldMessages = Object.values(error.fieldErrors ?? {}).flat();
    return fieldMessages.length
      ? this.show('error', 'No se pudo completar la acción', {
          message: fieldMessages.join(' '),
          ...options,
        })
      : this.show('error', error.message, { message: error.detail, ...options });
  }

  dismiss(id: number): void {
    const timer = this.timers.get(id);
    if (timer) {
      clearTimeout(timer.handle);
      this.timers.delete(id);
    }
    this.state.update((list) => list.filter((t) => t.id !== id));
  }

  pause(id: number): void {
    const timer = this.timers.get(id);
    if (!timer || this.isPaused(id)) {
      return;
    }
    clearTimeout(timer.handle);
    timer.remaining = Math.max(0, timer.endsAt - Date.now());
    this.setPaused(id, true);
  }

  resume(id: number): void {
    const timer = this.timers.get(id);
    if (!timer || !this.isPaused(id)) {
      return;
    }
    this.schedule(id, timer.remaining);
    this.setPaused(id, false);
  }

  private show(kind: ToastKind, title: string, options: ToastOptions = {}): number {
    const id = this.nextId++;
    const duration = options.duration ?? DURATION[kind];
    const toast: Toast = {
      id,
      kind,
      title,
      message: options.message,
      action: options.action,
      duration,
      paused: false,
    };

    const visible = [...this.state(), toast];
    // Si se acumulan, se descartan los más viejos.
    visible
      .slice(0, Math.max(0, visible.length - MAX_VISIBLE))
      .forEach((old) => this.dismiss(old.id));
    this.state.update((list) => [...list, toast]);
    this.schedule(id, duration);
    return id;
  }

  private schedule(id: number, ms: number): void {
    const handle = setTimeout(() => this.dismiss(id), ms);
    this.timers.set(id, { handle, endsAt: Date.now() + ms, remaining: ms });
  }

  private isPaused(id: number): boolean {
    return this.state().find((t) => t.id === id)?.paused ?? false;
  }

  private setPaused(id: number, paused: boolean): void {
    this.state.update((list) => list.map((t) => (t.id === id ? { ...t, paused } : t)));
  }
}
