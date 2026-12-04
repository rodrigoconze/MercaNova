import { HttpClient, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { SessionService, newUuid, sessionInterceptor } from './session';

describe('sesión', () => {
  let http: HttpTestingController;
  let client: HttpClient;

  beforeEach(() => {
    localStorage.clear();
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(withInterceptors([sessionInterceptor])),
        provideHttpClientTesting(),
      ],
    });
    http = TestBed.inject(HttpTestingController);
    client = TestBed.inject(HttpClient);
  });

  afterEach(() => http.verify());

  it('agrega X-Session-Id a las requests de /api', () => {
    const id = TestBed.inject(SessionService).id;

    client.get('/api/cart').subscribe();

    expect(http.expectOne('/api/cart').request.headers.get('X-Session-Id')).toBe(id);
  });

  it('no agrega la sesión a /api/health', () => {
    client.get('/api/health').subscribe();

    expect(http.expectOne('/api/health').request.headers.has('X-Session-Id')).toBe(false);
  });

  it('reutiliza la sesión guardada en localStorage', () => {
    const stored = newUuid();
    localStorage.setItem('mercanova.sessionId', stored);

    expect(new SessionService().id).toBe(stored);
  });

  it('genera UUIDs v4 válidos', () => {
    expect(newUuid()).toMatch(
      /^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/,
    );
  });
});
