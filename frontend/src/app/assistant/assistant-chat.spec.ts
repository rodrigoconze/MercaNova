import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { AssistantReply, Conversation } from '../core/api/assistant.models';
import { CartStore } from '../core/api/cart.service';
import { ProductSummary } from '../core/api/catalog.models';
import { SessionService, sessionInterceptor } from '../core/session';
import { AssistantChat } from './assistant-chat';
import { VoiceRecorder, VoiceRecording } from './voice-recorder';

const sessionId = '33333333-3333-4333-8333-333333333333';
const storageKey = `mercanova.conversation.${sessionId}`;
const conversation: Conversation = {
  conversationId: '11111111-1111-4111-8111-111111111111',
  createdAt: '2026-12-04T14:00:00Z',
};
const messagesUrl = `/api/conversations/${conversation.conversationId}/messages`;
const product: ProductSummary = {
  productId: 'MN-HDP-0040',
  sku: 'TEST-SKU',
  name: 'Vector Air',
  brand: 'Vector',
  category: 'Headphones',
  currentPrice: 85,
  availability: { status: 'in_stock', availableQty: 4 },
};
const reply: AssistantReply = {
  runId: '22222222-2222-4222-8222-222222222222',
  message: 'Encontré este modelo.',
  clarificationQuestion: '¿Qué formato preferís?',
  products: [product],
  comparison: {
    productIds: [product.productId],
    rows: [{ attribute: 'Wireless', values: [null] }],
  },
  degraded: false,
};
const runUrl = `/api/agent-runs/${reply.runId}`;

describe('AssistantChat', () => {
  let fixture: ComponentFixture<AssistantChat>;
  let http: HttpTestingController;
  let host: HTMLElement;
  let startVoice: ReturnType<typeof vi.fn<(signal: AbortSignal) => Promise<VoiceRecording>>>;

  beforeEach(() => {
    sessionStorage.removeItem(storageKey);
    startVoice = vi.fn();
    TestBed.configureTestingModule({
      imports: [AssistantChat],
      providers: [
        provideRouter([]),
        provideHttpClient(withInterceptors([sessionInterceptor])),
        provideHttpClientTesting(),
        { provide: SessionService, useValue: { id: sessionId } },
        { provide: VoiceRecorder, useValue: { supported: true, start: startVoice } },
      ],
    });
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => {
    http.verify();
    sessionStorage.removeItem(storageKey);
  });

  function render(availability: 'ready' | 'unavailable' = 'ready'): void {
    fixture = TestBed.createComponent(AssistantChat);
    fixture.componentRef.setInput('availability', availability);
    fixture.detectChanges();
    host = fixture.nativeElement as HTMLElement;
  }

  function open(): void {
    host.querySelector<HTMLButtonElement>('[aria-label="Abrir el chat del asistente"]')!.click();
    fixture.detectChanges();
  }

  function type(value: string): HTMLTextAreaElement {
    const composer = host.querySelector<HTMLTextAreaElement>('textarea')!;
    composer.value = value;
    composer.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    return composer;
  }

  function submit(): void {
    host.querySelector('form')!.dispatchEvent(new Event('submit', { cancelable: true }));
    fixture.detectChanges();
  }

  function createConversation(): void {
    const request = http.expectOne({ method: 'POST', url: '/api/conversations' });
    expect(request.request.headers.get('X-Session-Id')).toBe(sessionId);
    request.flush(conversation, { status: 201, statusText: 'Created' });
  }

  it('deja la transcripción en el borrador y espera la confirmación de envío', async () => {
    let stop!: () => void;
    const wav = new Blob(['wav'], { type: 'audio/wav' });
    startVoice.mockResolvedValue({
      stop: () => stop(),
      wav: new Promise<Blob>((resolve) => (stop = () => resolve(wav))),
    });
    render();
    fixture.componentRef.setInput('voiceConfigured', true);
    fixture.detectChanges();
    open();
    const composer = type('Busco');
    const button = (label: string) =>
      Array.from(host.querySelectorAll('button')).find((entry) => entry.textContent?.trim() === label)!;
    button('Usar micrófono').click();
    await fixture.whenStable();
    button('Detener y transcribir').click();
    await fixture.whenStable();

    const transcription = http.expectOne('/api/voice/transcriptions');
    expect(transcription.request.headers.get('X-Session-Id')).toBe(sessionId);
    expect(transcription.request.body.get('audio').type).toBe('audio/wav');
    transcription.flush({ text: 'auriculares', durationMs: 1000 });
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(composer.value).toBe('Busco auriculares');
    });
    http.expectNone('/api/conversations');
    http.expectNone(messagesUrl);

    submit();
    createConversation();
    const sent = http.expectOne(messagesUrl);
    expect(sent.request.body).toEqual({ text: 'Busco auriculares', provider: 'ollama', inputMode: 'voice' });
    sent.flush(reply);
  });

  it('mantiene el borrador de texto si el usuario deniega el micrófono', async () => {
    startVoice.mockRejectedValue(new DOMException('Denied', 'NotAllowedError'));
    render();
    fixture.componentRef.setInput('voiceConfigured', true);
    fixture.detectChanges();
    open();
    const composer = type('Mi borrador');
    Array.from(host.querySelectorAll('button'))
      .find((entry) => entry.textContent?.trim() === 'Usar micrófono')!.click();
    await fixture.whenStable();
    expect(composer.value).toBe('Mi borrador');
    expect(host.querySelector('[role="alert"]')?.textContent).toContain('permiso del micrófono');
    http.expectNone('/api/voice/transcriptions');
  });

  it('envía un turno en la sesión, muestra la respuesta y carga la traza al abrirla', async () => {
    render();
    open();
    http.expectNone('/api/conversations');
    const input = type('  Busco auriculares  ');
    input.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', cancelable: true }));
    fixture.detectChanges();
    expect(input.value).toBe('');
    expect(host.querySelector('[role="log"]')?.textContent).toContain('Busco auriculares');
    createConversation();

    const request = http.expectOne({ method: 'POST', url: messagesUrl });
    expect(request.request.body).toEqual({
      text: 'Busco auriculares', inputMode: 'text', provider: 'ollama',
    });
    expect(request.request.headers.get('X-Session-Id')).toBe(sessionId);
    submit();
    http.expectNone(messagesUrl);
    expect(host.textContent).toContain('El asistente está respondiendo');
    request.flush(reply);
    fixture.detectChanges();

    expect(host.textContent).toContain('Encontré este modelo.');
    expect(host.textContent).toContain('¿Qué formato preferís?');
    expect(host.textContent).toContain('Vector Air');
    expect(host.textContent).toContain('USD');
    expect(host.textContent).toContain('En stock (4)');
    expect(host.querySelector('table')?.textContent).toContain('Sin dato');
    expect(host.querySelector('a[href="/products/MN-HDP-0040"]')).not.toBeNull();
    expect(input.value).toBe('');
    expect(sessionStorage.getItem(storageKey)).toBe(conversation.conversationId);

    http.expectNone(runUrl);
    const trace = host.querySelector('details')!;
    trace.open = true;
    trace.dispatchEvent(new Event('toggle'));
    TestBed.tick();
    http.expectOne({ method: 'GET', url: runUrl }).flush({
      provider: 'ollama',
      model: 'llama3.1',
      status: 'completed',
      stopReason: 'final_answer',
      steps: [{ stepNo: 1, kind: 'tool', toolName: 'search_products' }],
    });
    await fixture.whenStable();
    expect(trace.textContent).toContain('llama3.1');
    expect(trace.textContent).toContain('search_products');
  });

  it('usa el modelo elegido por turno y permite cambiarlo en la misma conversación', () => {
    render();
    open();
    const menu = host.querySelector('select')!;
    expect(menu.value).toBe('ollama');
    menu.value = 'gemini';
    menu.dispatchEvent(new Event('change'));
    type('Consulta con Gemini');
    submit();
    expect(menu.disabled).toBe(true);
    createConversation();
    const first = http.expectOne({ method: 'POST', url: messagesUrl });
    expect(first.request.body.provider).toBe('gemini');
    first.flush(reply);
    fixture.detectChanges();

    expect(menu.disabled).toBe(false);
    menu.value = 'ollama';
    menu.dispatchEvent(new Event('change'));
    type('Consulta local');
    submit();
    const second = http.expectOne({ method: 'POST', url: messagesUrl });
    expect(second.request.body.provider).toBe('ollama');
    second.flush({ ...reply, runId: 'local-run' });
  });

  it('recupera el historial de la pestaña y reutiliza la conversación', () => {
    sessionStorage.setItem(storageKey, conversation.conversationId);
    render();
    open();
    http
      .expectOne({ method: 'GET', url: messagesUrl })
      .flush([
        {
          messageId: 'previous',
          role: 'user',
          text: 'Consulta guardada',
          createdAt: conversation.createdAt,
        },
      ]);
    fixture.detectChanges();
    expect(host.textContent).toContain('Consulta guardada');

    host.querySelector<HTMLButtonElement>('[aria-label="Cerrar el chat"]')!.click();
    fixture.detectChanges();
    expect(host.querySelector('[role="dialog"]')).toBeNull();
    open();
    http.expectNone(messagesUrl);
    expect(host.textContent).toContain('Consulta guardada');
    type('Una pregunta más');
    submit();
    http.expectNone('/api/conversations');
    http.expectOne({ method: 'POST', url: messagesUrl }).flush(reply);
  });

  it('conserva el borrador y deshabilita el envío temporalmente ante un 429', () => {
    render();
    open();
    const input = type('  Busco un teclado  ');
    submit();
    createConversation();
    http
      .expectOne(messagesUrl)
      .flush(
        { status: 429, code: 'RATE_LIMITED' },
        { status: 429, statusText: 'Too Many Requests' },
      );
    fixture.detectChanges();

    expect(input.value).toBe('  Busco un teclado  ');
    expect(host.querySelector('[role="alert"]')?.textContent).toContain('Esperá un momento');
    expect(host.querySelector<HTMLButtonElement>('button[type="submit"]')?.disabled).toBe(true);
    submit();
    http.expectNone(messagesUrl);
  });

  it('reemplaza la conversación vencida y conserva el borrador ante un error de validación', () => {
    sessionStorage.setItem(storageKey, conversation.conversationId);
    render();
    open();
    http
      .expectOne({ method: 'GET', url: messagesUrl })
      .flush(
        { status: 404, code: 'CONVERSATION_NOT_FOUND' },
        { status: 404, statusText: 'Not Found' },
      );
    fixture.detectChanges();
    expect(sessionStorage.getItem(storageKey)).toBeNull();

    const input = type('Mi consulta');
    submit();
    createConversation();
    http
      .expectOne(messagesUrl)
      .flush(
        { status: 422, code: 'VALIDATION_ERROR', errors: { text: ['Revisá el mensaje.'] } },
        { status: 422, statusText: 'Unprocessable Content' },
      );
    fixture.detectChanges();
    expect(input.value).toBe('Mi consulta');
    expect(host.querySelector('[role="alert"]')?.textContent).toContain('Revisá el mensaje.');
  });

  it('sin un proveedor disponible, muestra el acceso al catálogo y evita envíos', () => {
    render('unavailable');
    open();

    expect(host.textContent).toContain('El asistente no está disponible');
    expect(host.querySelector('a[href="/"]')?.textContent).toContain('Ir al catálogo');
    expect(host.querySelector('textarea')?.disabled).toBe(true);
    submit();
    http.expectNone('/api/conversations');
  });

  it('refleja el carrito confirmado por la API y conserva la respuesta en modo degradado', () => {
    render();
    open();
    type('Agregá este producto al carrito');
    submit();
    createConversation();
    http.expectOne(messagesUrl).flush({
      ...reply,
      message: 'El carrito se actualizó.',
      degraded: true,
      cartChanged: true,
      cart: {
        lines: [{ product, quantity: 1, unitPrice: 85, lineTotal: 85 }],
        itemCount: 1,
        subtotal: 85,
        currency: 'USD',
      },
    });
    fixture.detectChanges();

    expect(TestBed.inject(CartStore).itemCount()).toBe(1);
    expect(host.textContent).toContain('El carrito se actualizó.');
    expect(host.querySelector('a[href="/"]')).not.toBeNull();
    http.expectNone('/api/cart');
  });

  it('recupera un turno guardado si se pierde la respuesta HTTP', () => {
    render();
    open();
    const text = 'Agregá ese al carrito';
    const input = type(text);
    submit();
    createConversation();
    http.expectOne({ method: 'POST', url: messagesUrl }).error(new ProgressEvent('error'));

    http.expectOne({ method: 'GET', url: messagesUrl }).flush([
      { messageId: 'user-id', role: 'user', text, createdAt: conversation.createdAt },
      {
        messageId: 'reply-id',
        role: 'assistant',
        createdAt: conversation.createdAt,
        reply: { ...reply, cartChanged: true, message: 'Producto agregado.' },
      },
    ]);
    http.expectOne({ method: 'GET', url: '/api/cart' }).flush({
      lines: [{ product, quantity: 1, unitPrice: 85, lineTotal: 85 }],
      itemCount: 1,
      subtotal: 85,
      currency: 'USD',
    });
    fixture.detectChanges();

    expect(input.value).toBe('');
    expect(host.textContent).toContain('Producto agregado.');
    expect(TestBed.inject(CartStore).itemCount()).toBe(1);
    http.expectNone((request) => request.method === 'POST');
  });
});
