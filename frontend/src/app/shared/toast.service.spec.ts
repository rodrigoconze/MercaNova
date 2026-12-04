import { TestBed } from '@angular/core/testing';
import { ToastService } from './toast.service';

describe('ToastService', () => {
  let toasts: ToastService;

  beforeEach(() => {
    vi.useFakeTimers();
    toasts = TestBed.inject(ToastService);
  });

  afterEach(() => vi.useRealTimers());

  it('muestra el aviso y lo cierra solo al cumplirse la duración', () => {
    toasts.success('Agregado al carrito', { message: 'Monitor 24' });
    expect(toasts.toasts()).toEqual([
      expect.objectContaining({
        kind: 'success',
        title: 'Agregado al carrito',
        message: 'Monitor 24',
      }),
    ]);

    vi.advanceTimersByTime(3999);
    expect(toasts.toasts()).toHaveLength(1);
    vi.advanceTimersByTime(1);
    expect(toasts.toasts()).toHaveLength(0);
  });

  it('los errores de la API usan el mensaje como título y el detalle debajo, y duran más', () => {
    toasts.error({
      status: 409,
      code: 'OUT_OF_STOCK',
      message: 'Sin stock',
      detail: 'Quedan 0 unidades.',
      fieldErrors: {},
      traceId: null,
    });
    expect(toasts.toasts()[0]).toEqual(
      expect.objectContaining({ kind: 'error', title: 'Sin stock', message: 'Quedan 0 unidades.' }),
    );
    vi.advanceTimersByTime(4000);
    expect(toasts.toasts()).toHaveLength(1);
  });

  it('si el error trae mensajes por campo, los muestra en lugar de "revisá los campos marcados"', () => {
    toasts.error({
      status: 422,
      code: 'VALIDATION_ERROR',
      message: 'Revisá los datos marcados.',
      detail: 'Revisá los campos marcados.',
      fieldErrors: { quantity: ['Podés llevar hasta 10 unidades por producto.'] },
      traceId: null,
    });
    expect(toasts.toasts()[0]).toEqual(
      expect.objectContaining({
        title: 'No se pudo completar la acción',
        message: 'Podés llevar hasta 10 unidades por producto.',
      }),
    );
  });

  it('en pausa no se cierra; al reanudar usa el tiempo que le quedaba', () => {
    const id = toasts.info('Producto quitado');
    vi.advanceTimersByTime(3000);
    toasts.pause(id);
    expect(toasts.toasts()[0].paused).toBe(true);

    vi.advanceTimersByTime(60_000);
    expect(toasts.toasts()).toHaveLength(1);

    toasts.resume(id);
    vi.advanceTimersByTime(999);
    expect(toasts.toasts()).toHaveLength(1);
    vi.advanceTimersByTime(1);
    expect(toasts.toasts()).toHaveLength(0);
  });

  it('cerrar a mano lo quita y cancela su temporizador', () => {
    const id = toasts.success('Listo');
    toasts.dismiss(id);
    expect(toasts.toasts()).toHaveLength(0);
    expect(vi.getTimerCount()).toBe(0);
  });

  it('si se acumulan, conserva los 4 más nuevos', () => {
    for (let i = 1; i <= 6; i++) {
      toasts.success(`Aviso ${i}`);
    }
    expect(toasts.toasts().map((t) => t.title)).toEqual([
      'Aviso 3',
      'Aviso 4',
      'Aviso 5',
      'Aviso 6',
    ]);
    expect(vi.getTimerCount()).toBe(4);
  });
});
