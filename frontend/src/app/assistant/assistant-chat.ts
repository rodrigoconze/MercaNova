import { HttpErrorResponse } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  ElementRef,
  Injector,
  afterNextRender,
  afterRenderEffect,
  computed,
  inject,
  input,
  signal,
  viewChild,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import { finalize, firstValueFrom, fromEvent, map, of, switchMap, takeUntil, timer } from 'rxjs';
import { ChatMessage, ChatProvider } from '../core/api/assistant.models';
import { AssistantService } from '../core/api/assistant.service';
import { CartStore } from '../core/api/cart.service';
import { VoiceService } from '../core/api/voice.service';
import { toApiError } from '../core/errors';
import { SessionService, newUuid } from '../core/session';
import { AssistantResponse } from './assistant-response';
import { AssistantCheckout } from './assistant-checkout';
import { VoiceRecorder, VoiceRecording } from './voice-recorder';

export type AssistantAvailability = 'checking' | 'ready' | 'unavailable';
type HistoryState = 'idle' | 'loading' | 'ready' | 'failed';
type VoiceState = 'idle' | 'permission' | 'recording' | 'preparing' | 'transcribing';
const UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const VOICE_ACTION: Record<VoiceState, string> = {
  idle: 'Usar micrófono',
  permission: 'Cancelar solicitud de micrófono',
  recording: 'Detener y transcribir',
  preparing: 'Cancelar preparación de audio',
  transcribing: 'Cancelar transcripción',
};
const VOICE_STATUS: Record<VoiceState, string> = {
  idle: '',
  permission: 'Esperando permiso…',
  recording: 'Escuchando…',
  preparing: 'Preparando audio…',
  transcribing: 'Transcribiendo con Gemini…',
};

@Component({
  selector: 'app-assistant-chat',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, AssistantResponse, AssistantCheckout],
  templateUrl: './assistant-chat.html',
  styleUrl: './assistant-chat.css',
})
export class AssistantChat {
  private readonly api = inject(AssistantService);
  private readonly cart = inject(CartStore);
  private readonly voice = inject(VoiceService);
  private readonly recorder = inject(VoiceRecorder);
  private readonly destroyRef = inject(DestroyRef);
  private readonly injector = inject(Injector);
  private readonly storageKey = `mercanova.conversation.${inject(SessionService).id}`;
  private conversationId = this.savedConversation();
  private uncertainSend: { text: string; previousCount: number } | null = null;
  private voiceAbort: AbortController | null = null;
  private capture: VoiceRecording | null = null;
  private draftMode: 'text' | 'voice' = 'text';

  private readonly launcher = viewChild<ElementRef<HTMLButtonElement>>('launcher');
  private readonly closeButton = viewChild<ElementRef<HTMLButtonElement>>('closeButton');
  private readonly composer = viewChild<ElementRef<HTMLTextAreaElement>>('composer');
  private readonly transcript = viewChild<ElementRef<HTMLElement>>('transcript');

  readonly availability = input<AssistantAvailability>('ready');
  readonly providers = input<readonly ChatProvider[]>(['ollama', 'gemini']);
  readonly defaultProvider = input<ChatProvider>('ollama');
  readonly voiceConfigured = input(false);
  private readonly selectedProvider = signal<ChatProvider | null>(null);
  protected readonly provider = computed(() => {
    const available = this.providers();
    const selected = this.selectedProvider() ?? this.defaultProvider();
    return available.includes(selected) ? selected : (available[0] ?? null);
  });
  protected readonly maxLength = 1000;
  protected readonly open = signal(false);
  protected readonly draft = signal('');
  protected readonly pending = signal<string | null>(null);
  protected readonly messages = signal<ChatMessage[]>([]);
  protected readonly history = signal<HistoryState>('idle');
  protected readonly error = signal('');
  protected readonly coolingDown = signal(false);
  protected readonly voiceState = signal<VoiceState>('idle');
  protected readonly voiceAction = computed(() => VOICE_ACTION[this.voiceState()]);
  protected readonly voiceStatus = computed(() => VOICE_STATUS[this.voiceState()]);
  protected readonly voiceSupported = this.recorder.supported;
  protected readonly checkoutActive = signal(false);
  protected readonly checkoutBusy = signal(false);
  protected readonly canStartNewChat = computed(
    () => this.pending() === null && this.history() !== 'loading' && !this.checkoutBusy(),
  );
  protected readonly canWrite = computed(
    () => this.availability() === 'ready' && this.history() === 'ready' && this.provider() !== null,
  );
  protected readonly canUseCartActions = computed(
    () => this.canWrite() && this.pending() === null && this.voiceState() === 'idle' &&
      !this.coolingDown() && this.draft().trim().length === 0,
  );
  protected readonly canSend = computed(
    () =>
      this.canWrite() &&
      this.pending() === null &&
      this.voiceState() === 'idle' &&
      !this.coolingDown() &&
      this.draft().trim().length > 0 &&
      this.draft().length <= this.maxLength,
  );

  constructor() {
    this.destroyRef.onDestroy(() => this.voiceAbort?.abort());
    afterRenderEffect({
      mixedReadWrite: () => {
        this.messages();
        const pending = this.pending();
        const transcript = this.transcript()?.nativeElement;
        if (!transcript) {
          return;
        }

        const latestReply = pending
          ? null
          : transcript.querySelector<HTMLElement>('app-assistant-response:last-child > article');
        const padding = Number.parseFloat(getComputedStyle(transcript).paddingTop) || 0;
        if (latestReply && latestReply.offsetHeight > transcript.clientHeight - padding * 2) {
          transcript.scrollTop +=
            latestReply.getBoundingClientRect().top -
            transcript.getBoundingClientRect().top -
            padding;
        } else {
          transcript.scrollTop = transcript.scrollHeight;
        }
      },
    });
  }

  protected show(): void {
    this.open.set(true);
    if (this.history() === 'idle') {
      this.loadHistory();
    }
    this.focusComposer();
  }

  protected close(restoreFocus = true): void {
    if (this.checkoutBusy()) {
      return;
    }
    this.checkoutActive.set(false);
    this.cancelVoice();
    this.open.set(false);
    if (restoreFocus) {
      afterNextRender(() => this.launcher()?.nativeElement.focus(), { injector: this.injector });
    }
  }

  protected startNewChat(): void {
    if (!this.canStartNewChat()) {
      return;
    }

    this.cancelVoice();
    this.checkoutActive.set(false);
    this.resetConversation();
    this.updateDraft('');
    this.error.set('');
    this.history.set('ready');
    this.focusComposer();
  }

  protected startCheckout(): void {
    if (this.canUseCartActions()) {
      this.checkoutActive.set(true);
    }
  }

  protected finishCheckout(): void {
    this.checkoutActive.set(false);
    this.focusComposer();
  }

  protected loadHistory(): void {
    if (!this.conversationId) {
      this.history.set('ready');
      return;
    }

    this.history.set('loading');
    this.error.set('');
    this.api
      .messages(this.conversationId)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (messages) => {
          this.messages.set(messages);
          this.history.set('ready');
          this.reconcileSend(messages);
          if (this.open() && this.closeButton()?.nativeElement === document.activeElement) {
            this.focusComposer();
          }
        },
        error: (error: unknown) => {
          const result = toApiError(error);
          if (result.code === 'CONVERSATION_NOT_FOUND') {
            this.resetConversation();
            this.history.set('ready');
          } else {
            this.history.set('failed');
          }
          this.error.set(result.message);
        },
      });
  }

  protected handleEnter(event: Event): void {
    if (event instanceof KeyboardEvent && !event.shiftKey && !event.isComposing) {
      this.send(event);
    }
  }

  protected selectProvider(value: string): void {
    if ((value === 'gemini' || value === 'ollama') && this.providers().includes(value)) {
      this.selectedProvider.set(value);
    }
  }

  protected updateDraft(value: string): void {
    this.draft.set(value);
    if (!value.trim()) {
      this.draftMode = 'text';
    }
  }

  protected handleVoiceAction(): void {
    switch (this.voiceState()) {
      case 'idle':
        void this.recordVoice();
        break;
      case 'recording':
        this.voiceState.set('preparing');
        this.capture?.stop();
        break;
      default:
        this.cancelVoice();
    }
  }

  private async recordVoice(): Promise<void> {
    if (!this.canWrite() || !this.voiceConfigured() || !this.voiceSupported ||
        this.pending() !== null || this.voiceState() !== 'idle') {
      return;
    }

    const controller = new AbortController();
    const { signal } = controller;
    this.voiceAbort = controller;
    this.error.set('');
    this.voiceState.set('permission');
    try {
      const capture = await this.recorder.start(signal, () => this.voiceState.set('preparing'));
      signal.throwIfAborted();
      this.capture = capture;
      this.voiceState.set('recording');
      const audio = await capture.wav;
      signal.throwIfAborted();
      this.voiceState.set('transcribing');
      const result = await firstValueFrom(this.voice.transcribe(audio).pipe(takeUntil(fromEvent(signal, 'abort'))));
      signal.throwIfAborted();
      const previous = this.draft().trimEnd();
      this.draft.set(previous ? `${previous} ${result.text}` : result.text);
      this.draftMode = 'voice';
      this.focusComposer();
    } catch (error) {
      if (!signal.aborted) {
        this.error.set(error instanceof HttpErrorResponse
          ? toApiError(error).message
          : error instanceof DOMException && error.name === 'NotAllowedError'
            ? 'El permiso del micrófono fue denegado. Revisá los permisos del navegador o escribí tu consulta.'
            : 'No se pudo grabar el audio. Revisá el micrófono o escribí tu consulta.');
      }
    } finally {
      if (this.voiceAbort === controller) {
        this.voiceAbort = null;
        this.capture = null;
        this.voiceState.set('idle');
      }
    }
  }

  private cancelVoice(): void {
    this.voiceAbort?.abort();
    this.voiceAbort = null;
    this.capture = null;
    this.voiceState.set('idle');
  }

  protected addFromCard(productId: string): void {
    if (!this.canUseCartActions()) {
      return;
    }

    this.updateDraft(`Agregá ${productId} al carrito`);
    this.send();
  }

  protected send(event?: Event): void {
    event?.preventDefault();
    const provider = this.provider();
    if (!provider || !this.canSend()) {
      return;
    }

    const draft = this.draft();
    const text = draft.trim();
    const mode = this.draftMode;
    this.pending.set(text);
    this.updateDraft('');
    this.error.set('');
    const conversation = this.conversationId
      ? of(this.conversationId)
      : this.api.createConversation().pipe(
          map(({ conversationId }) => {
            this.saveConversation(conversationId);
            return conversationId;
          }),
        );

    conversation
      .pipe(
        switchMap((id) => this.api.sendMessage(id, text, provider, mode)),
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.pending.set(null)),
      )
      .subscribe({
        next: (reply) => {
          const createdAt = new Date().toISOString();
          this.messages.update((previous) => [
            ...previous,
            { messageId: newUuid(), role: 'user', text, inputMode: mode, createdAt },
            { messageId: reply.runId, role: 'assistant', reply, createdAt },
          ]);
          if (reply.cartChanged && reply.cart) {
            this.cart.applyAssistantCart(reply.cart);
          } else if (reply.cartChanged) {
            this.cart
              .load()
              .pipe(takeUntilDestroyed(this.destroyRef))
              .subscribe({ error: () => undefined });
          }
        },
        error: (error: unknown) => {
          this.draft.set(draft);
          this.draftMode = mode;
          this.handleSendError(error, text);
        },
      });
  }

  private handleSendError(error: unknown, text: string): void {
    const result = toApiError(error);
    if (this.conversationId && (result.status === 0 || result.status >= 500)) {
      // El servidor puede haber guardado el turno. Consultar el historial evita reenviar la operación.
      this.uncertainSend = { text, previousCount: this.messages().length };
      this.loadHistory();
      return;
    }

    this.error.set(
      result.code === 'VALIDATION_ERROR'
        ? (result.fieldErrors['text']?.[0] ?? result.fieldErrors['provider']?.[0] ?? result.message)
        : result.message,
    );
    if (result.code === 'CONVERSATION_NOT_FOUND') {
      this.resetConversation();
    }
    if (result.status === 429 && error instanceof HttpErrorResponse) {
      const seconds = Number(error.headers.get('Retry-After'));
      this.coolingDown.set(true);
      timer((Number.isFinite(seconds) && seconds > 0 ? seconds : 5) * 1000)
        .pipe(takeUntilDestroyed(this.destroyRef))
        .subscribe(() => this.coolingDown.set(false));
    }
  }

  private reconcileSend(messages: ChatMessage[]): void {
    if (!this.uncertainSend) {
      return;
    }
    const { text, previousCount } = this.uncertainSend;
    this.uncertainSend = null;
    const sent = messages.findIndex(
      (message, index) =>
        index >= previousCount && message.role === 'user' && message.text === text,
    );
    const reply = sent >= 0 ? messages[sent + 1]?.reply : undefined;
    if (!reply) {
      this.error.set('No pudimos confirmar el envío. Tu mensaje sigue en el borrador.');
      return;
    }

    this.updateDraft('');
    if (reply.cartChanged) {
      this.cart
        .load()
        .pipe(takeUntilDestroyed(this.destroyRef))
        .subscribe({ error: () => undefined });
    }
  }

  protected focusComposer(): void {
    afterNextRender(
      () => (this.canWrite() ? this.composer() : this.closeButton())?.nativeElement.focus(),
      { injector: this.injector },
    );
  }

  private savedConversation(): string | null {
    try {
      const id = sessionStorage.getItem(this.storageKey);
      return id && UUID.test(id) ? id : null;
    } catch {
      return null;
    }
  }

  private saveConversation(id: string | null): void {
    this.conversationId = id;
    try {
      if (id) {
        sessionStorage.setItem(this.storageKey, id);
      } else {
        sessionStorage.removeItem(this.storageKey);
      }
    } catch {
      // La conversación puede continuar en memoria si el almacenamiento no está disponible.
    }
  }

  private resetConversation(): void {
    this.saveConversation(null);
    this.uncertainSend = null;
    this.messages.set([]);
  }
}
