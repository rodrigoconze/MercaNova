import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Cart } from './cart.models';
import { CartStore } from './cart.service';

const cart = (itemCount: number): Cart => ({
  lines: [],
  itemCount,
  subtotal: 10 * itemCount,
  currency: 'USD',
});

describe('CartStore', () => {
  let http: HttpTestingController;
  let store: CartStore;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    http = TestBed.inject(HttpTestingController);
    store = TestBed.inject(CartStore);
  });

  afterEach(() => http.verify());

  it('al agregar, el estado pasa a ser la respuesta del backend', () => {
    store.add('MN-MON-0001', 2).subscribe();

    const req = http.expectOne('/api/cart/items');
    expect(req.request.method).toBe('POST');
    expect(req.request.body).toEqual({ productId: 'MN-MON-0001', quantity: 2 });
    req.flush(cart(2));

    expect(store.itemCount()).toBe(2);
  });

  it('si el backend rechaza, el estado no cambia', () => {
    store.add('MN-MON-0001', 1).subscribe({ error: () => undefined });

    http
      .expectOne('/api/cart/items')
      .flush({ status: 409, code: 'OUT_OF_STOCK' }, { status: 409, statusText: 'Conflict' });

    expect(store.itemCount()).toBe(0);
  });

  it('cambia la cantidad con PATCH y escapa el id', () => {
    store.update('MN/1', 3).subscribe();

    const req = http.expectOne('/api/cart/items/MN%2F1');
    expect(req.request.method).toBe('PATCH');
    expect(req.request.body).toEqual({ quantity: 3 });
    req.flush(cart(3));
  });
});
