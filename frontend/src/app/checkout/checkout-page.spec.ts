import { provideHttpClient } from '@angular/common/http';
import {
  HttpTestingController,
  TestRequest,
  provideHttpClientTesting,
} from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { ActivatedRoute, Router, provideRouter } from '@angular/router';
import { Cart } from '../core/api/cart.models';
import { CheckoutPreview } from '../core/api/checkout.models';
import { ToastService } from '../shared/toast.service';
import { CheckoutPage } from './checkout-page';

const product = {
  productId: 'MN-MON-0001',
  sku: 'MON-1',
  name: 'Monitor 24',
  brand: 'Flux',
  category: 'Monitors',
  currentPrice: 100,
  availability: { availableQty: 5, status: 'in_stock' as const },
};
const cart: Cart = {
  lines: [{ product, quantity: 2, unitPrice: 100, lineTotal: 200 }],
  itemCount: 2,
  subtotal: 200,
  currency: 'USD',
};
const preview = (id: string, total = 200, canConfirm = true): CheckoutPreview => ({
  previewId: id,
  lines: cart.lines,
  subtotal: total,
  shippingCost: 0,
  total,
  canConfirm,
  paymentNote: 'Pago simulado. No se solicitan datos de tarjeta.',
  expiresAt: '2026-12-04T12:10:00Z',
  customer: { fullName: 'Ana Pérez', email: 'ana@example.com', phone: '099123456' },
  fulfillment: { method: 'SHIPPING', shippingAddress: { street: 'Av. 18 de Julio 1234' } },
});

describe('CheckoutPage', () => {
  let fixture: ComponentFixture<CheckoutPage>;
  let http: HttpTestingController;
  let navigate: ReturnType<typeof vi.spyOn>;

  const el = () => fixture.nativeElement as HTMLElement;
  const button = (text: string) =>
    [...el().querySelectorAll('button')].find((b) =>
      b.textContent?.includes(text),
    ) as HTMLButtonElement;

  async function render(): Promise<void> {
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
  }

  function fillShipping(): void {
    const set = (name: string, value: string) => {
      const input = el().querySelector(`[formcontrolname="${name}"]`) as HTMLInputElement;
      input.value = value;
      input.dispatchEvent(new Event('input'));
    };
    set('fullName', 'Ana Pérez');
    set('email', 'ana@example.com');
    set('phone', '099123456');
    set('street', 'Av. 18 de Julio 1234');
  }

  async function reachReview(previewId = 'p-1'): Promise<void> {
    fillShipping();
    button('Revisar la compra').click();
    http.expectOne('/api/checkout/preview').flush(preview(previewId));
    await render();
  }

  function expectOrderRequest(): TestRequest {
    const req = http.expectOne('/api/orders');
    expect(req.request.method).toBe('POST');
    return req;
  }

  beforeEach(async () => {
    TestBed.configureTestingModule({
      imports: [CheckoutPage],
      providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    });
    http = TestBed.inject(HttpTestingController);
    navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    fixture = TestBed.createComponent(CheckoutPage);
    // whenStable espera a las requests pendientes: primero se responden y después se estabiliza.
    fixture.detectChanges();
    TestBed.tick();
    http.expectOne('/api/cart').flush(cart);
    http.expectOne('/api/warehouses').flush([]);
    await render();
  });

  afterEach(() => http.verify());

  it('desde el chat pide datos y entrega en pasos, y espera la confirmación en la revisión', async () => {
    vi.spyOn(TestBed.inject(ActivatedRoute).snapshot.queryParamMap, 'get').mockReturnValue('1');
    fixture.destroy();
    fixture = TestBed.createComponent(CheckoutPage);
    fixture.detectChanges();
    TestBed.tick();
    http.expectOne('/api/cart').flush(cart);
    http.expectOne('/api/warehouses').flush([]);
    await render();

    expect(el().textContent).toContain('Paso 1 de 3');
    expect(el().querySelector('[formcontrolname="street"]')).toBeNull();
    button('Continuar a entrega').click();
    http.expectNone('/api/checkout/preview');

    for (const [name, value] of Object.entries({
      fullName: 'Ana Pérez', email: 'ana@example.com', phone: '099123456',
    })) {
      const input = el().querySelector<HTMLInputElement>(`[formcontrolname="${name}"]`)!;
      input.value = value;
      input.dispatchEvent(new Event('input'));
    }
    button('Continuar a entrega').click();
    await render();
    expect(el().textContent).toContain('Paso 2 de 3');
    const street = el().querySelector<HTMLInputElement>('[formcontrolname="street"]')!;
    street.value = 'Av. 18 de Julio 1234';
    street.dispatchEvent(new Event('input'));
    button('Revisar la compra').click();
    http.expectOne('/api/checkout/preview').flush(preview('p-guided'));
    await render();
    expect(el().textContent).toContain('Paso 3 de 3');
    expect(el().textContent).toContain('Seguir comprando o agregar productos');
    http.expectNone('/api/orders');
    button('Confirmar compra').click();
    const request = expectOrderRequest();
    expect(request.request.body).toEqual({ previewId: 'p-guided', confirm: true });
    request.flush({ orderNumber: 'MN-000042' });
  });

  it('pide el resumen con los datos del formulario y muestra el total a confirmar', async () => {
    fillShipping();
    button('Revisar la compra').click();

    const req = http.expectOne('/api/checkout/preview');
    expect(req.request.body).toEqual({
      customer: { fullName: 'Ana Pérez', email: 'ana@example.com', phone: '099123456' },
      fulfillment: {
        method: 'SHIPPING',
        shippingAddress: {
          street: 'Av. 18 de Julio 1234',
          city: null,
          department: null,
          notes: null,
        },
      },
    });
    req.flush(preview('p-1'));
    await render();

    expect(el().textContent).toContain('Revisá tu compra');
    expect(button('Confirmar compra').textContent).toContain('$200.00');
  });

  it('confirma con confirm: true e Idempotency-Key, y navega a la orden', async () => {
    await reachReview();

    button('Confirmar compra').click();
    const req = expectOrderRequest();
    expect(req.request.body).toEqual({ previewId: 'p-1', confirm: true });
    expect(req.request.headers.get('Idempotency-Key')).toMatch(/^[0-9a-f-]{36}$/);
    req.flush({
      orderNumber: 'MN-000042',
      createdAt: '',
      status: 'CONFIRMED',
      total: 200,
      itemCount: 2,
    });
    await render();

    expect(navigate).toHaveBeenCalledWith(['/orders', 'MN-000042']);
    expect(TestBed.inject(ToastService).toasts()).toEqual([
      expect.objectContaining({ kind: 'success', title: '¡Compra confirmada!' }),
    ]);
  });

  it('ante PRICE_CHANGED avisa, pide un resumen nuevo y el próximo intento usa otra key', async () => {
    await reachReview('p-1');
    button('Confirmar compra').click();
    const first = expectOrderRequest();
    const firstKey = first.request.headers.get('Idempotency-Key');
    first.flush(
      {
        status: 409,
        code: 'PRICE_CHANGED',
        detail: 'El precio de Monitor 24 cambió de 100.00 a 110.00 USD.',
      },
      { status: 409, statusText: 'Conflict' },
    );

    http.expectOne('/api/checkout/preview').flush(preview('p-2', 220));
    await render();

    expect(el().textContent).toContain('El precio cambió');
    expect(button('Confirmar compra').textContent).toContain('$220.00');

    button('Confirmar compra').click();
    const second = expectOrderRequest();
    expect(second.request.body.previewId).toBe('p-2');
    expect(second.request.headers.get('Idempotency-Key')).not.toBe(firstKey);
    second.flush({
      orderNumber: 'MN-000043',
      createdAt: '',
      status: 'CONFIRMED',
      total: 220,
      itemCount: 2,
    });
  });

  it('si la confirmación no tuvo respuesta, el reintento reutiliza la misma key', async () => {
    await reachReview();
    button('Confirmar compra').click();
    const first = expectOrderRequest();
    const key = first.request.headers.get('Idempotency-Key');
    first.error(new ProgressEvent('error'), { status: 0 });
    await render();

    expect(el().textContent).toContain('No se pudo conectar');
    button('Confirmar compra').click();
    const retry = expectOrderRequest();
    expect(retry.request.headers.get('Idempotency-Key')).toBe(key);
    retry.flush({
      orderNumber: 'MN-000044',
      createdAt: '',
      status: 'CONFIRMED',
      total: 200,
      itemCount: 2,
    });
  });

  it('sin canConfirm no ofrece confirmar', async () => {
    fillShipping();
    button('Revisar la compra').click();
    http.expectOne('/api/checkout/preview').flush(preview('p-1', 200, false));
    await render();

    expect(button('Confirmar compra')).toBeUndefined();
    expect(el().textContent).toContain('no se pueden comprar');
  });

  it('muestra junto al campo el error de validación que devuelve el backend', async () => {
    fillShipping();
    button('Revisar la compra').click();
    http.expectOne('/api/checkout/preview').flush(
      {
        status: 422,
        code: 'VALIDATION_ERROR',
        errors: { 'customer.email': ['El dominio del email no es válido.'] },
      },
      { status: 422, statusText: 'Unprocessable Entity' },
    );
    await render();

    const emailLabel = el().querySelector('[formcontrolname="email"]')?.closest('label');
    expect(emailLabel?.textContent).toContain('El dominio del email no es válido.');
  });
});
