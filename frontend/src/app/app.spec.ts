import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { App } from './app';
import { Health } from './core/health.service';

describe('App', () => {
  let http: HttpTestingController;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [App],
      providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  it('muestra el estado de la API cuando /api/health responde', async () => {
    const fixture = TestBed.createComponent(App);
    fixture.detectChanges();

    const health: Health = {
      status: 'degraded',
      database: true,
      llmConfigured: false,
      chatProviders: [],
      voiceConfigured: false,
      llmProvider: 'gemini',
      productsIndexed: 0,
      productsTotal: 0,
    };
    http.expectOne('/api/health').flush(health);
    http.expectOne('/api/cart').flush({ lines: [], itemCount: 3, subtotal: 0, currency: 'USD' });
    await fixture.whenStable();

    const footer =
      (fixture.nativeElement as HTMLElement).querySelector('footer')?.textContent ?? '';
    expect(footer).toContain('API: degraded');
    expect(footer).toContain('no configurado');
    expect((fixture.nativeElement as HTMLElement).querySelector('header')?.textContent).toContain(
      '3',
    );
  });

  it('indica API no disponible si /api/health falla sin cuerpo', async () => {
    const fixture = TestBed.createComponent(App);
    fixture.detectChanges();

    http.expectOne('/api/health').flush(null, { status: 502, statusText: 'Bad Gateway' });
    http.expectOne('/api/cart').flush(null, { status: 502, statusText: 'Bad Gateway' });
    await fixture.whenStable();

    expect((fixture.nativeElement as HTMLElement).textContent).toContain('API no disponible');
  });
});
