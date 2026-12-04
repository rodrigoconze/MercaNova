import { HttpErrorResponse } from '@angular/common/http';
import { toApiError } from './errors';

function httpError(status: number, body: unknown): HttpErrorResponse {
  return new HttpErrorResponse({ status, error: body, url: '/api/x' });
}

describe('toApiError', () => {
  it('traduce un code conocido y conserva el detalle del backend como información extra', () => {
    const error = toApiError(
      httpError(409, {
        status: 409,
        code: 'INSUFFICIENT_STOCK',
        title: 'Stock insuficiente',
        detail: 'Hay 3 unidades disponibles.',
      }),
    );

    expect(error.code).toBe('INSUFFICIENT_STOCK');
    expect(error.message).toBe('No hay stock suficiente para esa cantidad.');
    expect(error.detail).toBe('Hay 3 unidades disponibles.');
  });

  it('con un code desconocido muestra el detail del backend', () => {
    const error = toApiError(
      httpError(409, { status: 409, code: 'ALGO_NUEVO', detail: 'Detalle.' }),
    );

    expect(error.message).toBe('Detalle.');
    expect(error.detail).toBeNull();
  });

  it('sin code ni detail muestra un mensaje genérico con el traceId', () => {
    const error = toApiError(httpError(500, { status: 500, title: 'Error', traceId: 'abc-123' }));

    expect(error.message).toContain('abc-123');
  });

  it('expone los errores por campo de un 422', () => {
    const error = toApiError(
      httpError(422, {
        status: 422,
        code: 'VALIDATION_ERROR',
        errors: { 'customer.email': ['Ingresá un email válido.'] },
      }),
    );

    expect(error.fieldErrors['customer.email']).toEqual(['Ingresá un email válido.']);
  });

  it('sin conexión (status 0) lo dice', () => {
    const error = toApiError(httpError(0, null));

    expect(error.status).toBe(0);
    expect(error.message).toContain('No se pudo conectar');
  });
});
