import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { ProductDetail as ProductDetailModel } from '../core/api/catalog.models';
import { ProductDetail } from './product-detail';

const product: ProductDetailModel = {
  productId: 'MN-HDP-0005',
  sku: 'HDP-1',
  name: 'Vector Air 560',
  brand: 'Vector',
  category: 'Headphones',
  subcategory: 'On-Ear',
  currentPrice: 157.19,
  availability: { availableQty: 0, status: 'out_of_stock' },
  specs: [
    {
      group: 'Durability',
      name: 'Water Resistance',
      hasValue: false,
      valueText: null,
      valueNumber: null,
      unit: null,
    },
    {
      group: 'Battery',
      name: 'Battery Life',
      hasValue: true,
      valueText: null,
      valueNumber: 34,
      unit: 'h',
    },
  ],
  alternatives: [],
  accessories: [],
};

describe('ProductDetail', () => {
  it('muestra las specs sin valor como "sin dato" y no ofrece agregar sin stock', async () => {
    TestBed.configureTestingModule({
      imports: [ProductDetail],
      providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    });
    const http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(ProductDetail);
    fixture.componentRef.setInput('productId', 'MN-HDP-0005');
    fixture.detectChanges();
    TestBed.tick();

    http.expectOne('/api/products/MN-HDP-0005').flush(product);
    await fixture.whenStable();
    fixture.detectChanges();

    const rows = [...(fixture.nativeElement as HTMLElement).querySelectorAll('tbody tr')].map((r) =>
      r.textContent?.replace(/\s+/g, ' ').trim(),
    );
    expect(rows).toContain('Water Resistance sin dato');
    expect(rows).toContain('Battery Life 34 h');
    expect(rows.join(' ')).not.toMatch(/\bNo\b/);
    expect((fixture.nativeElement as HTMLElement).textContent).not.toContain('Agregar al carrito');
    http.verify();
  });
});
